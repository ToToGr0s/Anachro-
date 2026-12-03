using UnityEngine;

namespace Anachronism.Npc
{
    [CreateAssetMenu(menuName = "Anachronism/Npc Behaviour", fileName = "NpcBehaviour")]
    public class NpcBehaviour : ScriptableObject
    {
        [Header("Sprint")]
        [Tooltip("Chance de faire tout un trajet en sprint (0 = jamais, 1 = toujours).")]
        [SerializeField, Range(0f, 1f)] private float _sprintChance = 0.1f;
        [Tooltip("Chance par seconde de partir en sprint en plein trajet. 0.02 = environ un sprint toutes les 50 s de marche.")]
        [SerializeField] private float _sprintBurstChancePerSecond = 0.02f;
        [Tooltip("Durée d'un sprint ponctuel, tirée entre min (x) et max (y) secondes.")]
        [SerializeField] private Vector2 _sprintBurstDuration = new Vector2(1f, 3f);

        [Header("Imperfection")]
        [Tooltip("Écart latéral pendant la marche, pour ne pas avancer comme sur un rail (0 = parfaitement droit). Divisé par 2 en sprint.")]
        [SerializeField, Range(0f, 0.6f)] private float _wanderAmount = 0.25f;
        [Tooltip("Fréquence de ces écarts (plus haut : zigzague plus vite).")]
        [SerializeField] private float _wanderFrequency = 0.6f;
        [Tooltip("Petites variations du regard autour de la direction de marche (degrés).")]
        [SerializeField] private float _headingNoiseDegrees = 8f;

        [Header("Départ et arrivée")]
        [Tooltip("Temps de réaction avant de partir vers une nouvelle destination, tiré entre min (x) et max (y) secondes.")]
        [SerializeField] private Vector2 _reactionDelayRange = new Vector2(0.2f, 0.6f);
        [Tooltip("Chance de s'arrêter un moment à l'arrivée (0 = repart aussitôt, 1 = s'arrête toujours).")]
        [SerializeField, Range(0f, 1f)] private float _pauseChance = 0.5f;
        [Tooltip("Durée de l'arrêt à l'arrivée, tirée entre min (x) et max (y) secondes.")]
        [SerializeField] private Vector2 _pauseDurationRange = new Vector2(0.5f, 2f);

        [Header("Destinations")]
        [Tooltip("Distance à laquelle le PNJ choisit sa prochaine destination, tirée entre min (x) et max (y) mètres.")]
        [SerializeField] private Vector2 _walkDistanceRange = new Vector2(8f, 25f);

        [Header("Points intermédiaires")]
        [Tooltip("Longueur des tronçons qui découpent un trajet, tirée entre min (x) et max (y) mètres. Plus court : trajet plus sinueux.")]
        [SerializeField] private Vector2 _waypointSpacingRange = new Vector2(2.5f, 5f);
        [Tooltip("Angle max d'un tronçon par rapport au chemin le plus court (degrés). 0 = tout droit, 90 = très sinueux.")]
        [SerializeField, Range(0f, 90f)] private float _waypointMaxAngle = 55f;
        [Tooltip("Distance à un point intermédiaire à partir de laquelle le PNJ enchaîne sur le suivant (m).")]
        [SerializeField, Min(0.1f)] private float _waypointReachDistance = 1.2f;

        public float SprintChance => _sprintChance;
        public float SprintBurstChancePerSecond => _sprintBurstChancePerSecond;
        public Vector2 SprintBurstDuration => _sprintBurstDuration;
        public float WanderAmount => _wanderAmount;
        public float WanderFrequency => _wanderFrequency;
        public float HeadingNoiseDegrees => _headingNoiseDegrees;
        public Vector2 ReactionDelayRange => _reactionDelayRange;
        public float PauseChance => _pauseChance;
        public Vector2 PauseDurationRange => _pauseDurationRange;
        public Vector2 WalkDistanceRange => _walkDistanceRange;
        public Vector2 WaypointSpacingRange => _waypointSpacingRange;
        public float WaypointMaxAngle => _waypointMaxAngle;
        public float WaypointReachDistance => _waypointReachDistance;
    }
}
