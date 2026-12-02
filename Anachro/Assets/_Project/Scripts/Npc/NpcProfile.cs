using System.Collections.Generic;
using Anachronism.Gameplay;
using UnityEngine;
using UnityEngine.Serialization;

namespace Anachronism.Npc
{
    [CreateAssetMenu(menuName = "Anachronism/Npc Profile", fileName = "NpcProfile")]
    public class NpcProfile : ScriptableObject
    {
        [Header("Prefab racine (NavMeshAgent + NpcAgent)")]
        [Tooltip("Prefab instancié pour chaque PNJ de ce type (racine avec NavMeshAgent, enfants Controller / Model / Network).")]
        [SerializeField] private NpcAgent _prefab;

        [Header("Visuels")]
        [Tooltip("Visuels possibles de ce type de PNJ. L'hôte en tire un au hasard par PNJ ; les joueurs se déguisent avec la même liste. Seul l'index est envoyé sur le réseau : l'ordre doit être le même chez tout le monde.")]
        [SerializeField] private NpcVisual[] _visuals = new NpcVisual[0];

        [Header("Comportements")]
        [Tooltip("Comportements possibles de ce type de PNJ. Le code (les zones) peut faire passer un PNJ de l'un à l'autre.")]
        [SerializeField] private NpcBehaviour[] _behaviours = new NpcBehaviour[0];
        [Tooltip("Comportement actif à l'apparition du PNJ. Doit faire partie de la liste ; vide : le premier de la liste.")]
        [FormerlySerializedAs("_behaviour")]
        [SerializeField] private NpcBehaviour _defaultBehaviour;

        [Header("Vitesse (marche et sprint du joueur)")]
        [Tooltip("Réglages de déplacement du joueur : le PNJ marche et sprinte exactement aux mêmes vitesses, sinon un fugitif serait repérable.")]
        [SerializeField] private PlayerControllerSettings _playerMovement;
        [Tooltip("Accélération du NavMeshAgent (m/s²). Plus haut : démarrages et arrêts plus secs.")]
        [SerializeField] private float _acceleration = 28f;
        [Tooltip("Vitesse à laquelle le PNJ passe de la marche au sprint et inversement (m/s par seconde).")]
        [SerializeField] private float _speedChangeRate = 12f;

        [Header("Orientation")]
        [Tooltip("Vitesse de rotation max du NavMeshAgent (degrés/s).")]
        [SerializeField] private float _angularSpeed = 360f;
        [Tooltip("Douceur du demi-tour du corps vers la direction de marche. Plus haut : se tourne plus vite.")]
        [SerializeField] private float _turnSmoothing = 10f;

        [Header("Corps / évitement")]
        [Tooltip("Rayon du PNJ pour l'évitement entre agents (m). Proche de celui du joueur.")]
        [SerializeField] private float _radius = 0.4f;
        [Tooltip("Priorité d'évitement du NavMeshAgent (0 = les autres s'écartent, 99 = s'écarte pour tout le monde).")]
        [SerializeField] private int _avoidancePriority = 50;
        [Tooltip("Distance à la destination à partir de laquelle le PNJ s'arrête (m).")]
        [SerializeField] private float _stoppingDistance = 0.8f;

        [Header("Blocage")]
        [Tooltip("Temps passé presque immobile en marchant avant d'abandonner le trajet et d'en choisir un autre (s).")]
        [SerializeField, Min(0.1f)] private float _stuckDuration = 1.5f;

        public NpcAgent Prefab => _prefab;
        public int VisualCount => _visuals.Length;
        public IReadOnlyList<NpcBehaviour> Behaviours => _behaviours;
        public NpcBehaviour DefaultBehaviour => _defaultBehaviour != null ? _defaultBehaviour : _behaviours.Length > 0 ? _behaviours[0] : null;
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

        public bool HasBehaviour(NpcBehaviour behaviour) => System.Array.IndexOf(_behaviours, behaviour) >= 0;

        private void OnValidate()
        {
            if (_defaultBehaviour != null && !HasBehaviour(_defaultBehaviour))
                Debug.LogWarning($"{name} : le comportement par défaut {_defaultBehaviour.name} n'est pas dans la liste des comportements.", this);
        }
    }
}
