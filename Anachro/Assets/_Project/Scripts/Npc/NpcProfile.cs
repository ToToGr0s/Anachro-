using Anachronism.Gameplay;
using UnityEngine;

namespace Anachronism.Npc
{
    [CreateAssetMenu(menuName = "Anachronism/Npc Profile", fileName = "NpcProfile")]
    public class NpcProfile : ScriptableObject
    {
        [Header("Root prefab (NavMeshAgent + NpcAgent)")]
        [Tooltip("Prefab instantiated for each NPC of this type (root with NavMeshAgent, children Controller / Model / Network).")]
        [SerializeField] private NpcAgent _prefab;

        [Header("Visuals")]
        [Tooltip("Possible visuals for this NPC type. The host picks one at random per NPC; players disguise themselves from the same list. Only the index is sent over the network: the order must be the same for everyone.")]
        [SerializeField] private NpcVisual[] _visuals = new NpcVisual[0];

        [Header("Personalities")]
        [Tooltip("Possible personalities for this NPC type (stroller, hurried, slow, hesitant…). Each NPC gets one at random when it spawns and keeps it.")]
        [SerializeField] private NpcBehaviour[] _behaviours = new NpcBehaviour[0];

        [Header("Speed (player walk and sprint)")]
        [Tooltip("Player movement settings: the NPC walks and sprints at exactly the same speeds, otherwise a fugitive would stand out.")]
        [SerializeField] private PlayerControllerSettings _playerMovement;
        [Tooltip("NavMeshAgent acceleration (m/s²). Higher: sharper starts and stops.")]
        [SerializeField] private float _acceleration = 28f;
        [Tooltip("How fast the NPC switches between walking and sprinting (m/s per second).")]
        [SerializeField] private float _speedChangeRate = 12f;

        [Header("Orientation")]
        [Tooltip("NavMeshAgent max turning speed (degrees/s).")]
        [SerializeField] private float _angularSpeed = 360f;
        [Tooltip("Smoothing of the body turning toward the walking direction. Higher: turns faster.")]
        [SerializeField] private float _turnSmoothing = 10f;

        [Header("Body / avoidance")]
        [Tooltip("NPC radius for avoidance between agents (m). Close to the player's.")]
        [SerializeField] private float _radius = 0.4f;
        [Tooltip("NavMeshAgent avoidance priority (0 = others step aside, 99 = steps aside for everyone).")]
        [SerializeField] private int _avoidancePriority = 50;
        [Tooltip("Distance to the destination at which the NPC stops (m).")]
        [SerializeField] private float _stoppingDistance = 0.8f;

        [Header("Stuck")]
        [Tooltip("Time spent almost still while walking before giving up the trip and choosing another one (s).")]
        [SerializeField, Min(0.1f)] private float _stuckDuration = 1.5f;

        public NpcAgent Prefab => _prefab;
        public int VisualCount => _visuals.Length;
        public int BehaviourCount => _behaviours.Length;
        public PlayerControllerSettings PlayerMovement => _playerMovement;
        public float WalkSpeed => _playerMovement != null ? _playerMovement.WalkSpeed : 0f;
        public float SprintSpeed => _playerMovement != null ? _playerMovement.WalkSpeed * _playerMovement.SprintMultiplier : 0f;
        public float SprintSpeedMultiplier => _playerMovement != null ? _playerMovement.SprintMultiplier : 1f;
        public float Acceleration => _acceleration;
        public float SpeedChangeRate => _speedChangeRate;
        public float AngularSpeed => _angularSpeed;
        public float TurnSmoothing => _turnSmoothing;
        public float Radius => _radius;
        public int AvoidancePriority => _avoidancePriority;
        public float StoppingDistance => _stoppingDistance;
        public float StuckDuration => _stuckDuration;

        public NpcVisual GetVisual(int index) =>
            index >= 0 && index < _visuals.Length ? _visuals[index] : null;

        public int RandomVisualIndex() => _visuals.Length == 0 ? 0 : Random.Range(0, _visuals.Length);

        public bool HasEmptyBehaviourSlot => System.Array.IndexOf(_behaviours, null) >= 0;

        public NpcBehaviour RandomBehaviour() => _behaviours.Length == 0 ? null : _behaviours[Random.Range(0, _behaviours.Length)];
    }
}
