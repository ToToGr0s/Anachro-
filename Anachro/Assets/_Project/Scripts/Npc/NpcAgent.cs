using UnityEngine;
using UnityEngine.AI;
using Random = UnityEngine.Random;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace Anachronism.Npc
{
    // On the NPC's "Controller" child: drives the root NavMeshAgent and the skin of the "Model" child.
    public class NpcAgent : MonoBehaviour
    {
        private enum State { Idle, Reacting, Walking, Pausing }

        private const float StuckSpeedRatio = 0.2f;
        private const float SlotRefreshDistance = 0.3f;

        public NavMeshAgent Agent { get; private set; }
        /// <summary>NPC root: the object the NavMeshAgent moves and the network syncs.</summary>
        public Transform Body => Agent.transform;
        public NpcProfile Profile { get; private set; }
        public NpcBehaviour Behaviour { get; private set; }
        public int VisualIndex { get; private set; }
        public float BaseSpeed => _baseSpeed;
        /// <summary>
        /// Agent on the NavMesh at the manager's last loop. Off the NavMesh, the agent cannot receive any order.
        /// Cached once per frame: isOnNavMesh is a native call, also read by the group search (n²).
        /// </summary>
        public bool IsOnNavMesh { get; private set; }

        internal bool RefreshNavMeshState() => IsOnNavMesh = Agent != null && Agent.isOnNavMesh;
        public bool NeedsDestination => _state == State.Idle;
        public bool NeedsNextWaypoint => _state == State.Walking && !_isFinalWaypoint && !IsFollower
                                         && (_needsWaypointNow || (!Agent.pathPending && Agent.remainingDistance <= Behaviour.WaypointReachDistance));
        public Vector3 Destination => _destination;
        public bool IsWalking => _state == State.Walking;
        public bool IsInGroup => Group != null;
        /// <summary>Standing at an interest zone spot until the manager releases it (zone timer).</summary>
        public bool IsHolding => _state == State.Pausing && _isHolding;
        // Off the NavMesh: FindNewGroups goes through every NPC, even those the loop skipped.
        public bool CanFormGroup => IsWalking && Group == null && _groupRetryTimer <= 0f && IsOnNavMesh && Behaviour.AllowsWalkingGroups;
        public bool IsLeaderAtGroupPoint => Group != null && Group.Leader == this && IsWalking && _isFinalWaypoint
                                            && !Agent.pathPending && Agent.remainingDistance <= Behaviour.WaypointReachDistance;

        internal NpcGroup Group { get; private set; }
        private bool IsFollower => Group != null && Group.Leader != this;

        private bool _hasFaceTarget;
        private Vector3 _faceTarget;
        private bool _holdOnArrival;
        private bool _isHolding;
        private float _groupRetryTimer;
        private bool _needsWaypointNow;
        private float _stuckTimer;

        private State _state = State.Idle;
        private float _timer;
        private Vector3 _pendingTarget;
        private Vector3 _destination;
        private bool _isFinalWaypoint;
        private bool _willPauseAtDestination;
        private bool _skipNextReaction;

        private bool _isSprinting;
        private float _burstTimer;

        private float _seed;
        private float _noiseTime;

        private float _baseSpeed;
        private NpcSkin _skin;

        private void Awake()
        {
            Agent = GetComponentInParent<NavMeshAgent>();
            _skin = Agent.GetComponentInChildren<NpcSkin>(true);
            _seed = Random.value * 1000f;
        }

        // Offline or server side: full AI + visual.
        public void Init(NpcProfile profile)
        {
            InitVisual(profile, profile.WalkSpeed);
            SetVisual(profile.RandomVisualIndex());
            Behaviour = profile.RandomBehaviour();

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
            _baseSpeed = baseSpeed;
        }

        public void SetVisual(int index)
        {
            NpcVisual visual = Profile.GetVisual(index);
            if (visual == null)
                return;

            VisualIndex = index;
            _skin.Apply(visual, _baseSpeed, Profile.SprintSpeedMultiplier);
        }

        public void BeginWalk(Vector3 destination, Vector3 firstWaypoint, bool isFinalWaypoint) =>
            BeginWalk(destination, firstWaypoint, isFinalWaypoint, false, default, false);

        /// <param name="faceTarget">Point the NPC looks at while it stands there (center of an interest zone).</param>
        /// <param name="holdOnArrival">Stands on arrival until <see cref="ReleaseHold"/>, instead of the personality's pause.</param>
        public void BeginWalk(Vector3 destination, Vector3 firstWaypoint, bool isFinalWaypoint, bool hasFaceTarget, Vector3 faceTarget, bool holdOnArrival)
        {
            _destination = destination;
            _pendingTarget = firstWaypoint;
            _isFinalWaypoint = isFinalWaypoint;
            _holdOnArrival = holdOnArrival;
            _willPauseAtDestination = holdOnArrival || Random.value < Behaviour.PauseChance;

            // Sprint the whole trip?
            _isSprinting = Random.value < Behaviour.SprintChance;
            _stuckTimer = 0f;
            _burstTimer = -1f;
            _hasFaceTarget = hasFaceTarget;
            _faceTarget = faceTarget;

            if (_skipNextReaction)
            {
                _skipNextReaction = false;
                ApplyWaypoint();
                _state = State.Walking;
                return;
            }

            _timer = Random.Range(Behaviour.ReactionDelayRange.x, Behaviour.ReactionDelayRange.y);
            Agent.isStopped = true;
            _state = State.Reacting;
        }

        public void SetWaypoint(Vector3 waypoint, bool isFinalWaypoint)
        {
            _pendingTarget = waypoint;
            _isFinalWaypoint = isFinalWaypoint;
            _needsWaypointNow = false;
            ApplyWaypoint();
        }

        public void DelayNextGroupAttempt(float seconds) => _groupRetryTimer = seconds;

        internal void LeadGroup(NpcGroup group)
        {
            Group = group;
            _destination = group.CommonPoint;
            _willPauseAtDestination = false;
            _isSprinting = false;
            _isFinalWaypoint = false;
            _needsWaypointNow = true;
        }

        // Time spent too far from its slot in the formation (see NpcDestinationManager.UpdateFormations).
        internal float LagTime { get; set; }

        internal void FollowGroup(NpcGroup group)
        {
            Group = group;
            LagTime = 0f;
            _destination = group.CommonPoint;
            _isFinalWaypoint = false;
            _needsWaypointNow = false;
        }

        internal void FollowSlot(Vector3 slot, bool isSprinting)
        {
            _isSprinting = isSprinting;
            if (Agent.hasPath && (slot - _pendingTarget).sqrMagnitude < SlotRefreshDistance * SlotRefreshDistance)
                return;

            _pendingTarget = slot;
            Agent.autoBraking = false;
            Agent.SetDestination(slot);
        }

        // Lagging member: leaves a group that keeps going without it.
        internal void DropOutOfGroup()
        {
            LeaveGroup();
            _skipNextReaction = true;
            _state = State.Idle;
        }

        internal void ContinueAlone()
        {
            Group = null;
            _skipNextReaction = true;
            _state = State.Idle;
        }

        // Group arrived at its interest zone: each member walks to its own spot and stands there.
        internal void GoToSpot(Vector3 spot, Vector3 centre)
        {
            Group = null;
            _destination = spot;
            _pendingTarget = spot;
            _isFinalWaypoint = true;
            _willPauseAtDestination = true;
            _holdOnArrival = true;
            _isSprinting = false;
            _faceTarget = centre;
            _hasFaceTarget = true;
            ApplyWaypoint();
            _state = State.Walking;
        }

        internal void ReleaseHold()
        {
            if (!IsHolding)
                return;

            _isHolding = false;
            _hasFaceTarget = false;
            _state = State.Idle;
        }

        private void LeaveGroup()
        {
            Group?.Remove(this);
            Group = null;
        }

        private void OnDestroy()
        {
            LeaveGroup();
        }

        private void ApplyWaypoint()
        {
            Agent.autoBraking = _isFinalWaypoint && _willPauseAtDestination;
            Agent.SetDestination(_pendingTarget);
        }

        public void Wait(float seconds)
        {
            LeaveGroup();
            _timer = seconds;
            _isHolding = false;
            _isSprinting = false;
            _state = State.Pausing;
        }

        public void Tick(float dt)
        {
            _noiseTime += dt;
            if (_groupRetryTimer > 0f)
                _groupRetryTimer -= dt;

            switch (_state)
            {
                case State.Reacting:
                    _timer -= dt;
                    if (_timer <= 0f)
                    {
                        Agent.isStopped = false;
                        ApplyWaypoint();
                        _state = State.Walking;
                    }
                    break;

                case State.Walking:
                    UpdateSprint(dt);
                    UpdateSpeed(dt);
                    ApplyWander(dt);
                    UpdateStuck(dt);
                    if (_isFinalWaypoint)
                        UpdateArrival();
                    break;

                case State.Pausing:
                    if (_isHolding)
                        break;
                    _timer -= dt;
                    if (_timer <= 0f)
                    {
                        _hasFaceTarget = false;
                        _state = State.Idle;
                    }
                    break;
            }

            UpdateRotation(dt);

            Vector3 velocity = Agent.velocity; velocity.y = 0f;
            UpdateAnimator(velocity.magnitude, dt);
        }

        private void UpdateStuck(float dt)
        {
            float minSpeed = Profile.WalkSpeed * StuckSpeedRatio;
            if (_state != State.Walking || Agent.pathPending || Agent.velocity.sqrMagnitude > minSpeed * minSpeed)
            {
                _stuckTimer = 0f;
                return;
            }

            _stuckTimer += dt;
            if (_stuckTimer < Profile.StuckDuration)
                return;

            _stuckTimer = 0f;
            LeaveGroup();
            _skipNextReaction = true;
            _state = State.Idle;
        }

        private void UpdateArrival()
        {
            if (Group != null)
                return;

            if (_willPauseAtDestination)
            {
                if (HasArrived())
                {
                    Wait(Random.Range(Behaviour.PauseDurationRange.x, Behaviour.PauseDurationRange.y));
                    _isHolding = _holdOnArrival;
                    _holdOnArrival = false;
                }
                return;
            }

            if (!Agent.pathPending && Agent.remainingDistance <= Behaviour.WaypointReachDistance)
            {
                LeaveGroup();
                _skipNextReaction = true;
                _state = State.Idle;
            }
        }

        private void UpdateSprint(float dt)
        {
            if (Group != null)
                return;

            if (!_isSprinting)
            {
                // Short sprint mid-trip
                if (Random.value < Behaviour.SprintBurstChancePerSecond * dt)
                {
                    _isSprinting = true;
                    _burstTimer = Random.Range(Behaviour.SprintBurstDuration.x, Behaviour.SprintBurstDuration.y);
                }
            }
            else if (_burstTimer > 0f)
            {
                _burstTimer -= dt;
                if (_burstTimer <= 0f) _isSprinting = false;
            }
        }

        private float Noise(float offset, float frequency)
        {
            return Mathf.PerlinNoise(_seed + offset, _noiseTime * frequency) * 2f - 1f;
        }

        private void UpdateSpeed(float dt)
        {
            float targetSpeed = _isSprinting ? Profile.SprintSpeed : Profile.WalkSpeed;
            Agent.speed = Mathf.MoveTowards(Agent.speed, targetSpeed, Profile.SpeedChangeRate * dt);
        }

        private void ApplyWander(float dt)
        {
            Vector3 vel = Agent.velocity; vel.y = 0f;
            float speed = vel.magnitude;
            if (speed < 0.1f) return;

            // Running is straighter than walking
            float amount = Behaviour.WanderAmount * (_isSprinting ? 0.5f : 1f);

            Vector3 right = Vector3.Cross(Vector3.up, vel / speed);
            float lateral = Noise(0f, Behaviour.WanderFrequency) * amount * speed;
            Agent.Move(right * (lateral * dt));
        }

        private void UpdateRotation(float dt)
        {
            if (_state == State.Pausing && _hasFaceTarget)
            {
                Vector3 toTarget = _faceTarget - Body.position;
                toTarget.y = 0f;
                if (toTarget.sqrMagnitude > 0.01f)
                    Body.rotation = Quaternion.Slerp(Body.rotation, Quaternion.LookRotation(toTarget), Profile.TurnSmoothing * dt);
                return;
            }

            Vector3 v = Agent.velocity; v.y = 0f;
            if (v.sqrMagnitude < 0.05f) return;

            float yawOffset = Noise(100f, Behaviour.WanderFrequency) * Behaviour.HeadingNoiseDegrees;
            Quaternion target = Quaternion.Euler(0f, yawOffset, 0f) * Quaternion.LookRotation(v);
            Body.rotation = Quaternion.Slerp(Body.rotation, target, Profile.TurnSmoothing * dt);
        }

        // Driven by horizontal speed only (network rule 5): a client measures it on the synced transform.
        public void UpdateAnimator(float horizontalSpeed, float dt)
        {
            _skin.SetSpeed(horizontalSpeed, dt);
        }

        private bool HasArrived()
        {
            if (Agent.pathPending) return false;
            return Agent.remainingDistance <= Agent.stoppingDistance
                   && (!Agent.hasPath || Agent.velocity.sqrMagnitude < 0.01f);
        }

#if UNITY_EDITOR
        private const float GizmoLift = 0.1f;
        private const float GroupGizmoHeight = 2.3f;

        private void OnDrawGizmos()
        {
            if (!Application.isPlaying || Profile == null)
                return;

            DrawTripGizmos();
            DrawGroupGizmos();
        }

        private void DrawTripGizmos()
        {
            if (_state != State.Walking && _state != State.Reacting)
                return;

            Vector3 lift = Vector3.up * GizmoLift;

            Gizmos.color = Color.yellow;
            Gizmos.DrawLine(Body.position + lift, _pendingTarget + lift);
            Gizmos.DrawWireSphere(_pendingTarget + lift, 0.25f);

            Gizmos.color = Color.cyan;
            Gizmos.DrawWireCube(_destination + lift, Vector3.one * 0.6f);
            if (!_isFinalWaypoint)
            {
                Handles.color = Color.cyan;
                Handles.DrawDottedLine(_pendingTarget + lift, _destination + lift, 4f);
            }
        }

        private void DrawGroupGizmos()
        {
            Vector3 head = Body.position + Vector3.up * GroupGizmoHeight;

            if (Group == null)
            {
                if (_state == State.Pausing && _hasFaceTarget)
                {
                    Gizmos.color = Color.white;
                    Gizmos.DrawLine(head, _faceTarget + Vector3.up * GroupGizmoHeight);
                    Handles.Label(head + Vector3.up * 0.3f, "at zone");
                }
                return;
            }

            NpcAgent leader = Group.Leader;
            if (leader == null)
                return;

            Color groupColor = Color.HSVToRGB(Mathf.Repeat(leader.GetEntityId().GetHashCode() * 0.618f, 1f), 0.85f, 1f);
            Gizmos.color = groupColor;
            Handles.color = groupColor;

            if (leader == this)
            {
                Gizmos.DrawSphere(head, 0.3f);
                Handles.Label(head + Vector3.up * 0.4f, $"Group: {Group.Count}{(Group.Zone != null ? " → " + Group.Zone.name : string.Empty)}");
                Vector3 point = Group.CommonPoint + Vector3.up * GizmoLift;
                Handles.DrawWireDisc(point, Vector3.up, 0.8f);
                Handles.DrawDottedLine(Body.position + Vector3.up * GizmoLift, point, 4f);
                return;
            }

            Gizmos.DrawSphere(head, 0.15f);
            Gizmos.DrawLine(head, leader.Body.position + Vector3.up * GroupGizmoHeight);
            Gizmos.DrawWireSphere(_pendingTarget + Vector3.up * GizmoLift, 0.3f);
        }
#endif
    }
}
