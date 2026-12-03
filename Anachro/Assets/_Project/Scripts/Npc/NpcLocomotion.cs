using UnityEngine;
using UnityEngine.AI;

namespace Anachronism.Npc
{
    // How an NPC walks, so it does not move like a robot: sprints, speed changes, sideways drift, heading noise,
    // turning, stuck check. NpcAgent decides where it goes.
    internal sealed class NpcLocomotion
    {
        private const float StuckSpeedRatio = 0.2f;
        private const float MinWanderSpeed = 0.1f;
        private const float MinTurnSpeedSqr = 0.05f;
        private const float HeadingNoiseOffset = 100f;

        private readonly NavMeshAgent _agent;
        private readonly Transform _body;
        private readonly float _seed = Random.value * 1000f;
        private NpcProfile _profile;
        private NpcBehaviour _behaviour;
        private float _noiseTime;
        private float _burstTimer;
        private float _stuckTimer;
        // Read once per tick: agent.velocity is a native call.
        private Vector3 _velocity;

        public NpcLocomotion(NavMeshAgent agent)
        {
            _agent = agent;
            _body = agent.transform;
        }

        public bool IsSprinting { get; set; }
        public float Speed => _velocity.magnitude;

        public void Setup(NpcProfile profile, NpcBehaviour behaviour)
        {
            _profile = profile;
            _behaviour = behaviour;
        }

        // A new trip: maybe sprinted from start to end, depending on the personality.
        public void StartTrip()
        {
            IsSprinting = Random.value < _behaviour.SprintChance;
            _burstTimer = -1f;
            _stuckTimer = 0f;
        }

        public void BeginTick(float dt)
        {
            _noiseTime += dt;
            _velocity = _agent.velocity;
            _velocity.y = 0f;
        }

        // canBurst: false in a group, where the formation decides when to sprint.
        public void UpdateWalking(float dt, bool canBurst)
        {
            if (canBurst)
                UpdateSprintBurst(dt);

            float targetSpeed = IsSprinting ? _profile.SprintSpeed : _profile.WalkSpeed;
            _agent.speed = Mathf.MoveTowards(_agent.speed, targetSpeed, _profile.SpeedChangeRate * dt);
            ApplyWander(dt);
        }

        // Almost still for StuckDuration while walking: true once, then the timer starts over.
        public bool UpdateStuck(float dt)
        {
            float minSpeed = _profile.WalkSpeed * StuckSpeedRatio;
            if (_agent.pathPending || _velocity.sqrMagnitude > minSpeed * minSpeed)
                _stuckTimer = 0f;
            else
                _stuckTimer += dt;

            if (_stuckTimer < _profile.StuckDuration)
                return false;

            _stuckTimer = 0f;
            return true;
        }

        // Standing at a zone: faces its center. Otherwise faces the walking direction, with a little noise.
        public void Rotate(float dt, bool faces, Vector3 faceTarget)
        {
            Vector3 direction;
            float yawOffset = 0f;
            if (faces)
            {
                direction = faceTarget - _body.position;
                direction.y = 0f;
                if (direction.sqrMagnitude <= 0.01f)
                    return;
            }
            else
            {
                direction = _velocity;
                if (direction.sqrMagnitude < MinTurnSpeedSqr)
                    return;
                yawOffset = Noise(HeadingNoiseOffset) * _behaviour.HeadingNoiseDegrees;
            }

            Quaternion target = Quaternion.Euler(0f, yawOffset, 0f) * Quaternion.LookRotation(direction);
            _body.rotation = Quaternion.Slerp(_body.rotation, target, _profile.TurnSmoothing * dt);
        }

        private void UpdateSprintBurst(float dt)
        {
            if (!IsSprinting)
            {
                if (Random.value < _behaviour.SprintBurstChancePerSecond * dt)
                {
                    IsSprinting = true;
                    _burstTimer = Random.Range(_behaviour.SprintBurstDuration.x, _behaviour.SprintBurstDuration.y);
                }
            }
            // A burst ends on its own; a sprint for the whole trip (no timer) does not.
            else if (_burstTimer > 0f)
            {
                _burstTimer -= dt;
                if (_burstTimer <= 0f)
                    IsSprinting = false;
            }
        }

        // Running is straighter than walking.
        private void ApplyWander(float dt)
        {
            float speed = _velocity.magnitude;
            if (speed < MinWanderSpeed)
                return;

            float amount = _behaviour.WanderAmount * (IsSprinting ? 0.5f : 1f);
            Vector3 right = Vector3.Cross(Vector3.up, _velocity / speed);
            _agent.Move(right * (Noise(0f) * amount * speed * dt));
        }

        private float Noise(float offset) =>
            Mathf.PerlinNoise(_seed + offset, _noiseTime * _behaviour.WanderFrequency) * 2f - 1f;
    }
}
