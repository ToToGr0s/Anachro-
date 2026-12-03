using UnityEngine;
using UnityEngine.AI;
using Random = UnityEngine.Random;

namespace Anachronism.Npc
{
    // On the NPC's "Controller" child: drives the root NavMeshAgent and the skin of the "Model" child.
    // Trip states: Idle (waits for a destination) → Reacting (short delay before leaving) → Walking, then on arrival
    // Pausing (personality's pause) or Holding (at an interest zone spot until the manager releases it) → Idle.
    // NpcLocomotion shapes how it walks; NpcDestinationManager decides where.
    public class NpcAgent : MonoBehaviour
    {
        private enum State { Idle, Reacting, Walking, Pausing, Holding }

        private const float SlotRefreshDistance = 0.3f;

        private State _state = State.Idle;
        private float _timer;
        private bool _pausesOnArrival;
        private bool _holdsOnArrival;
        private bool _needsWaypointNow;
        private bool _skipNextReaction;
        private float _groupRetryTimer;
        private NpcSkin _skin;
        private NpcLocomotion _locomotion;

        public NavMeshAgent Agent { get; private set; }
        /// <summary>NPC root: the object the NavMeshAgent moves and the network syncs.</summary>
        public Transform Body => Agent.transform;
        public NpcProfile Profile { get; private set; }
        public NpcBehaviour Behaviour { get; private set; }
        public int VisualIndex { get; private set; }
        public float BaseSpeed { get; private set; }
        /// <summary>
        /// Agent on the NavMesh at the manager's last loop. Off the NavMesh, the agent cannot receive any order.
        /// Cached once per frame: isOnNavMesh is a native call, also read by the group search.
        /// </summary>
        public bool IsOnNavMesh { get; private set; } = true;
        public Vector3 Destination { get; private set; }
        public bool IsWalking => _state == State.Walking;
        public bool IsInGroup => Group != null;
        /// <summary>Standing at an interest zone spot until the manager releases it (zone timer).</summary>
        public bool IsHolding => _state == State.Holding;
        public bool NeedsDestination => _state == State.Idle;
        public bool NeedsNextWaypoint => _state == State.Walking && !IsOnLastLeg && !IsFollower
                                         && (_needsWaypointNow || HasReachedTarget());
        // Off the NavMesh: the group search goes through every NPC, even those the loop skipped.
        public bool CanFormGroup => IsWalking && Group == null && _groupRetryTimer <= 0f && IsOnNavMesh && Behaviour.AllowsWalkingGroups;
        public bool IsLeaderAtGroupPoint => Group != null && Group.Leader == this && IsWalking && IsOnLastLeg && HasReachedTarget();

        internal NpcGroup Group { get; private set; }
        // Time spent too far from its slot in the formation (see NpcGroupCoordinator.UpdateFormations).
        internal float LagTime { get; set; }

        // Current trip, also drawn by NpcAgentGizmos.
        internal bool IsTravelling => _state == State.Walking || _state == State.Reacting;
        internal Vector3 CurrentTarget { get; private set; }
        internal bool IsOnLastLeg { get; private set; }
        internal Vector3 FaceTarget { get; private set; }

        private bool IsFollower => Group != null && Group.Leader != this;

        private void Awake()
        {
            Agent = GetComponentInParent<NavMeshAgent>();
            _skin = Agent.GetComponentInChildren<NpcSkin>(true);
            _locomotion = new NpcLocomotion(Agent);
        }

        private void OnDestroy()
        {
            LeaveGroup();
        }

        // ---------- Setup ----------

        // Offline or server side: full AI + visual.
        public void Init(NpcProfile profile)
        {
            InitVisual(profile, profile.WalkSpeed);
            SetVisual(profile.RandomVisualIndex());
            Behaviour = profile.RandomBehaviour();
            _locomotion.Setup(profile, Behaviour);

            Agent.speed = profile.WalkSpeed;
            Agent.acceleration = profile.Acceleration;
            Agent.angularSpeed = profile.AngularSpeed;
            Agent.radius = profile.Radius;
            Agent.stoppingDistance = profile.StoppingDistance;
            Agent.avoidancePriority = profile.AvoidancePriority;
            Agent.obstacleAvoidanceType = UnityEngine.AI.ObstacleAvoidanceType.MedQualityObstacleAvoidance;
            Agent.updateRotation = false;
        }

        // Online client: no AI (the server moves the NPC), only the model and the Animator.
        // The base speed scales the Animator, it must be the one sent by the server.
        // The visual then comes with the synced index (SetVisual).
        public void InitVisual(NpcProfile profile, float baseSpeed)
        {
            Profile = profile;
            BaseSpeed = baseSpeed;
        }

        public void SetVisual(int index)
        {
            NpcVisual visual = Profile.GetVisual(index);
            if (visual == null)
                return;

            VisualIndex = index;
            _skin.Apply(visual, BaseSpeed, Profile.SprintSpeedMultiplier);
        }

        // Driven by horizontal speed only (network rule 5): a client measures it on the synced transform.
        public void UpdateAnimator(float horizontalSpeed, float dt)
        {
            _skin.SetSpeed(horizontalSpeed, dt);
        }

        internal bool RefreshNavMeshState() => IsOnNavMesh = Agent != null && Agent.isOnNavMesh;

        // ---------- Orders from the manager ----------

        public void BeginWalk(Vector3 destination, Vector3 firstWaypoint, bool isLastLeg) =>
            StartTrip(destination, firstWaypoint, isLastLeg, false, default);

        /// <summary>Walks to an interest zone spot, then stands there facing <paramref name="faceTarget"/> until <see cref="ReleaseHold"/>.</summary>
        public void BeginWalkToSpot(Vector3 spot, Vector3 firstWaypoint, bool isLastLeg, Vector3 faceTarget) =>
            StartTrip(spot, firstWaypoint, isLastLeg, true, faceTarget);

        public void SetWaypoint(Vector3 waypoint, bool isLastLeg)
        {
            CurrentTarget = waypoint;
            IsOnLastLeg = isLastLeg;
            _needsWaypointNow = false;
            ApplyTarget();
        }

        public void Wait(float seconds)
        {
            LeaveGroup();
            _timer = seconds;
            _locomotion.IsSprinting = false;
            _state = State.Pausing;
        }

        internal void ReleaseHold()
        {
            if (IsHolding)
                _state = State.Idle;
        }

        public void DelayNextGroupAttempt(float seconds) => _groupRetryTimer = seconds;

        // ---------- Groups ----------

        // The leader walks to the group's point and asks for its first waypoint at once; followers walk to their slot.
        internal void JoinGroup(NpcGroup group)
        {
            Group = group;
            LagTime = 0f;
            Destination = group.CommonPoint;
            IsOnLastLeg = false;
            _needsWaypointNow = group.Leader == this;
            if (_needsWaypointNow)
            {
                _pausesOnArrival = false;
                _locomotion.IsSprinting = false;
            }
        }

        internal void FollowSlot(Vector3 slot, bool isSprinting)
        {
            _locomotion.IsSprinting = isSprinting;
            if (Agent.hasPath && (slot - CurrentTarget).sqrMagnitude < SlotRefreshDistance * SlotRefreshDistance)
                return;

            CurrentTarget = slot;
            Agent.autoBraking = false;
            Agent.SetDestination(slot);
        }

        // Lagging member: leaves a group that keeps going without it.
        internal void DropOutOfGroup()
        {
            LeaveGroup();
            RestartAlone();
        }

        // The group is over (dissolved, or arrived without a spot for this member).
        internal void ContinueAlone()
        {
            Group = null;
            RestartAlone();
        }

        // Group arrived at its interest zone: each member walks to its own spot and stands there.
        internal void GoToSpot(Vector3 spot, Vector3 centre)
        {
            Group = null;
            Destination = spot;
            CurrentTarget = spot;
            IsOnLastLeg = true;
            _pausesOnArrival = true;
            _holdsOnArrival = true;
            FaceTarget = centre;
            _locomotion.IsSprinting = false;
            ApplyTarget();
            _state = State.Walking;
        }

        // ---------- Loop ----------

        public void Tick(float dt)
        {
            _locomotion.BeginTick(dt);
            if (_groupRetryTimer > 0f)
                _groupRetryTimer -= dt;

            switch (_state)
            {
                case State.Reacting:
                    _timer -= dt;
                    if (_timer <= 0f)
                    {
                        Agent.isStopped = false;
                        ApplyTarget();
                        _state = State.Walking;
                    }
                    break;

                case State.Walking:
                    _locomotion.UpdateWalking(dt, Group == null);
                    if (IsOnLastLeg && TryArrive())
                        break;
                    // Stuck: gives up the trip (and its group) and picks another one.
                    if (_locomotion.UpdateStuck(dt))
                    {
                        LeaveGroup();
                        RestartAlone();
                    }
                    break;

                case State.Pausing:
                    _timer -= dt;
                    if (_timer <= 0f)
                        _state = State.Idle;
                    break;
            }

            _locomotion.Rotate(dt, _state == State.Holding, FaceTarget);
            UpdateAnimator(_locomotion.Speed, dt);
        }

        private void StartTrip(Vector3 destination, Vector3 firstWaypoint, bool isLastLeg, bool holdsOnArrival, Vector3 faceTarget)
        {
            Destination = destination;
            CurrentTarget = firstWaypoint;
            IsOnLastLeg = isLastLeg;
            _holdsOnArrival = holdsOnArrival;
            _pausesOnArrival = holdsOnArrival || Random.value < Behaviour.PauseChance;
            FaceTarget = faceTarget;
            _locomotion.StartTrip();

            if (_skipNextReaction)
            {
                _skipNextReaction = false;
                ApplyTarget();
                _state = State.Walking;
                return;
            }

            _timer = Random.Range(Behaviour.ReactionDelayRange.x, Behaviour.ReactionDelayRange.y);
            Agent.isStopped = true;
            _state = State.Reacting;
        }

        // Last leg of a trip alone (a group arrives through the coordinator). True once the trip is over.
        private bool TryArrive()
        {
            if (Group != null)
                return false;

            if (!_pausesOnArrival)
            {
                if (!HasReachedTarget())
                    return false;
                RestartAlone();
                return true;
            }

            if (!HasStopped())
                return false;

            if (_holdsOnArrival)
            {
                _locomotion.IsSprinting = false;
                _state = State.Holding;
            }
            else
                Wait(Random.Range(Behaviour.PauseDurationRange.x, Behaviour.PauseDurationRange.y));
            return true;
        }

        // Leaves without the reaction delay: it was already walking.
        private void RestartAlone()
        {
            _skipNextReaction = true;
            _state = State.Idle;
        }

        private void LeaveGroup()
        {
            Group?.Remove(this);
            Group = null;
        }

        private void ApplyTarget()
        {
            Agent.autoBraking = IsOnLastLeg && _pausesOnArrival;
            Agent.SetDestination(CurrentTarget);
        }

        private bool HasReachedTarget() =>
            !Agent.pathPending && Agent.remainingDistance <= Behaviour.WaypointReachDistance;

        private bool HasStopped() =>
            !Agent.pathPending && Agent.remainingDistance <= Agent.stoppingDistance
            && (!Agent.hasPath || Agent.velocity.sqrMagnitude < 0.01f);

#if UNITY_EDITOR
        private void OnDrawGizmos() => NpcAgentGizmos.Draw(this);
#endif
    }
}
