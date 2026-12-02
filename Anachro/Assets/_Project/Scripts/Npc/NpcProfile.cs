using Anachronism.Gameplay;
using UnityEngine;

namespace Anachronism.Npc
{
    [CreateAssetMenu(menuName = "Anachronism/Npc Profile", fileName = "NpcProfile")]
    public class NpcProfile : ScriptableObject
    {
        [Header("Prefab racine (NavMeshAgent + NpcAgent)")]
        [SerializeField] private NpcAgent _prefab;

        [Header("Visuel")]
        [SerializeField] private GameObject _modelPrefab;
        [SerializeField] private RuntimeAnimatorController _animatorController;   // optionnel : remplace celui du modèle
        [SerializeField] private float _modelScale = 1f;
        [Tooltip("Monte (+) ou descend (−) le modèle, en mètres, si ses pieds ne touchent pas le sol. Réglable en Play : le modèle bouge en direct et la valeur reste après l'arrêt.")]
        [SerializeField] private float _modelHeightOffset = 0f;
        [SerializeField] private string _speedParameter = "Speed";                // float de l'Animator
        [SerializeField] private float _animPlaybackSpeed = 1f;

        [Header("Vitesse (marche et sprint du joueur)")]
        [SerializeField] private PlayerControllerSettings _playerMovement;
        [SerializeField] private float _acceleration = 28f;
        [SerializeField] private float _speedChangeRate = 12f;

        [Header("Comportement par défaut")]
        [SerializeField] private NpcBehaviour _behaviour;

        [Header("Orientation")]
        [SerializeField] private float _angularSpeed = 360f;
        [SerializeField] private float _turnSmoothing = 10f;

        [Header("Corps / évitement")]
        [SerializeField] private float _radius = 0.4f;
        [SerializeField] private int _avoidancePriority = 50;
        [SerializeField] private float _stoppingDistance = 0.8f;

        [Header("Blocage")]
        [SerializeField, Min(0.1f)] private float _stuckDuration = 1.5f;

        public NpcAgent Prefab => _prefab;
        public GameObject ModelPrefab => _modelPrefab;
        public RuntimeAnimatorController AnimatorController => _animatorController;
        public float ModelScale => _modelScale;
        public float ModelHeightOffset => _modelHeightOffset;
        public string SpeedParameter => _speedParameter;
        public float AnimPlaybackSpeed => _animPlaybackSpeed;
        public PlayerControllerSettings PlayerMovement => _playerMovement;
        public float WalkSpeed => _playerMovement != null ? _playerMovement.WalkSpeed : 0f;
        public float SprintSpeed => _playerMovement != null ? _playerMovement.WalkSpeed * _playerMovement.SprintMultiplier : 0f;
        public float SprintSpeedMultiplier => _playerMovement != null ? _playerMovement.SprintMultiplier : 1f;
        public float Acceleration => _acceleration;
        public float SpeedChangeRate => _speedChangeRate;
        public NpcBehaviour Behaviour => _behaviour;
        public float AngularSpeed => _angularSpeed;
        public float TurnSmoothing => _turnSmoothing;
        public float Radius => _radius;
        public int AvoidancePriority => _avoidancePriority;
        public float StoppingDistance => _stoppingDistance;
        public float StuckDuration => _stuckDuration;
    }
}
