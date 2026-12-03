using Anachronism.Core;
using UnityEngine;

namespace Anachronism.Npc
{
    [CreateAssetMenu(menuName = "Anachronism/Npc Behaviour", fileName = "NpcBehaviour")]
    public class NpcBehaviour : ScriptableObject
    {
        [Header("Personality")]
        [Tooltip("Chance, on each new trip alone, to head to an interest zone (table, stall) instead of strolling. The more NPCs already there, the more likely that zone is picked.")]
        [SerializeField, Percent] private float _curiosity = 0.3f;
        [Tooltip("Can form a group: walking with nearby NPCs, or going to a table where NPCs already stand. Off: only goes to empty tables. A walking group heads to an interest zone with enough free spots, otherwise it breaks up.")]
        [SerializeField] private bool _allowsWalkingGroups = true;

        [Header("Sprint")]
        [Tooltip("Chance to sprint for a whole trip (0 % = never, 100 % = always).")]
        [SerializeField, Percent] private float _sprintChance = 0.1f;
        [Tooltip("Chance per second to start sprinting mid-trip. 2 %/s = roughly one sprint every 50 s of walking.")]
        [SerializeField, Percent(10f, "%/s")] private float _sprintBurstChancePerSecond = 0.02f;
        [Tooltip("Duration of a mid-trip sprint, picked between min (x) and max (y) seconds.")]
        [SerializeField] private Vector2 _sprintBurstDuration = new Vector2(1f, 3f);

        [Header("Imperfection")]
        [Tooltip("Sideways drift while walking, so the NPC does not move like it is on rails (0 = perfectly straight). Halved while sprinting.")]
        [SerializeField, Range(0f, 0.6f)] private float _wanderAmount = 0.25f;
        [Tooltip("Frequency of that drift (higher: zigzags faster).")]
        [SerializeField] private float _wanderFrequency = 0.6f;
        [Tooltip("Small variations of the facing around the walking direction (degrees).")]
        [SerializeField] private float _headingNoiseDegrees = 8f;

        [Header("Departure and arrival")]
        [Tooltip("Reaction time before heading to a new destination, picked between min (x) and max (y) seconds.")]
        [SerializeField] private Vector2 _reactionDelayRange = new Vector2(0.2f, 0.6f);
        [Tooltip("When strolling: chance to stop for a while on arrival (0 % = leaves right away, 100 % = always stops). At an interest zone, the times set in NpcGroupSettings apply.")]
        [SerializeField, Percent] private float _pauseChance = 0.5f;
        [Tooltip("Duration of the stop on arrival, picked between min (x) and max (y) seconds.")]
        [SerializeField] private Vector2 _pauseDurationRange = new Vector2(0.5f, 2f);

        [Header("Destinations")]
        [Tooltip("When strolling: distance of the next destination, picked between min (x) and max (y) meters.")]
        [SerializeField] private Vector2 _walkDistanceRange = new Vector2(8f, 25f);

        [Header("Waypoints")]
        [Tooltip("Length of the legs a trip is split into, picked between min (x) and max (y) meters. Shorter: more winding trip.")]
        [SerializeField] private Vector2 _waypointSpacingRange = new Vector2(2.5f, 5f);
        [Tooltip("Max angle of a leg from the shortest path (degrees). 0 = straight, 90 = very winding.")]
        [SerializeField, Range(0f, 90f)] private float _waypointMaxAngle = 55f;
        [Tooltip("Distance to a waypoint at which the NPC moves on to the next one (m).")]
        [SerializeField, Min(0.1f)] private float _waypointReachDistance = 1.2f;

        // [Percent] only bounds the inspector slider: values set by script or in the asset file are clamped here.
        private void OnValidate()
        {
            _curiosity = Mathf.Clamp01(_curiosity);
            _sprintChance = Mathf.Clamp01(_sprintChance);
            _sprintBurstChancePerSecond = Mathf.Clamp01(_sprintBurstChancePerSecond);
            _pauseChance = Mathf.Clamp01(_pauseChance);
        }

        public float Curiosity => _curiosity;
        public bool AllowsWalkingGroups => _allowsWalkingGroups;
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
