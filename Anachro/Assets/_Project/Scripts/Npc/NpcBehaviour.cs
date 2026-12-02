using UnityEngine;

namespace Anachronism.Npc
{
    [CreateAssetMenu(menuName = "Anachronism/Npc Behaviour", fileName = "NpcBehaviour")]
    public class NpcBehaviour : ScriptableObject
    {
        [Header("Sprint")]
        [SerializeField, Range(0f, 1f)] private float _sprintChance = 0.1f;        // chance de faire tout un trajet en sprint
        [SerializeField] private float _sprintBurstChancePerSecond = 0.02f;         // chance de partir en sprint en plein trajet
        [SerializeField] private Vector2 _sprintBurstDuration = new Vector2(1f, 3f);

        [Header("Imperfection")]
        [SerializeField, Range(0f, 0.6f)] private float _wanderAmount = 0.25f;
        [SerializeField] private float _wanderFrequency = 0.6f;
        [SerializeField] private float _headingNoiseDegrees = 8f;

        [Header("Départ et arrivée")]
        [SerializeField] private Vector2 _reactionDelayRange = new Vector2(0.2f, 0.6f);
        [SerializeField, Range(0f, 1f)] private float _pauseChance = 0.5f;
        [SerializeField] private Vector2 _pauseDurationRange = new Vector2(0.5f, 2f);

        [Header("Destinations")]
        [SerializeField] private Vector2 _walkDistanceRange = new Vector2(8f, 25f);

        [Header("Points intermédiaires")]
        [SerializeField] private Vector2 _waypointSpacingRange = new Vector2(2.5f, 5f);
        [SerializeField, Range(0f, 90f)] private float _waypointMaxAngle = 55f;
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
