using Anachronism.Core;
using UnityEngine;

namespace Anachronism.Npc
{
    [CreateAssetMenu(menuName = "Anachronism/Npc Group Settings", fileName = "NpcGroupSettings")]
    public class NpcGroupSettings : ScriptableObject
    {
        [Header("Group")]
        [Tooltip("Max number of NPCs in a group walking together (leader included). Keep it at or below the interest zones' spots, or a group never finds room.")]
        [SerializeField, Min(2)] private int _maxGroupSize = 4;

        [Header("Neighbour awareness")]
        [Tooltip("Distance (m) below which two walking NPCs can form a group.")]
        [SerializeField, Min(0f)] private float _awarenessRadius = 4f;
        [Tooltip("Radius (m) around each destination: two NPCs only group up if they were heading this close to each other.")]
        [SerializeField, Min(0f)] private float _destinationZoneRadius = 6f;
        [Tooltip("Chance to form or join a group when the conditions are met: walking together, or going to a table where NPCs already stand (0 % = never, 100 % = always).")]
        [SerializeField, Percent] private float _joinChance = 0.3f;
        [Tooltip("Wait (s) before trying to group up again after a refusal.")]
        [SerializeField, Min(0f)] private float _retryDelay = 5f;

        [Header("Formation")]
        [Tooltip("Spacing (m) between NPCs side by side in a walking group.")]
        [SerializeField, Min(0.5f)] private float _formationSpacing = 1.2f;
        [Tooltip("Distance (m) behind its slot beyond which a member sprints to catch up with the group.")]
        [SerializeField, Min(0f)] private float _catchUpDistance = 1.5f;
        [Tooltip("Distance (m) from its slot beyond which a member is lagging behind (blocked by an object, for example).")]
        [SerializeField, Min(0f)] private float _maxLagDistance = 6f;
        [Tooltip("How long (s) a member may lag behind before it leaves the group and goes its own way.")]
        [SerializeField, Min(0f)] private float _maxLagTime = 3f;

        [Header("At an interest zone")]
        [Tooltip("How long (s) an NPC alone at an interest zone waits for someone before leaving.")]
        [SerializeField, Min(0f)] private float _aloneWait = 5f;
        [Tooltip("How long a group of 2 or more NPCs stays at an interest zone, picked between min (x) and max (y) seconds. Restarts each time a new NPC joins; when it ends, the whole group leaves.")]
        [SerializeField] private Vector2 _groupDuration = new Vector2(8f, 12f);
        [Tooltip("How long (s) the NPCs at a zone wait for the ones still on their way. After that, the late ones lose their spot and go elsewhere.")]
        [SerializeField, Min(0f)] private float _maxWaitForLatecomers = 10f;

        // [Percent] only bounds the inspector slider: values set by script or in the asset file are clamped here.
        private void OnValidate()
        {
            _joinChance = Mathf.Clamp01(_joinChance);
        }

        public int MaxGroupSize => _maxGroupSize;
        public float AwarenessRadius => _awarenessRadius;
        public float DestinationZoneRadius => _destinationZoneRadius;
        public float JoinChance => _joinChance;
        public float RetryDelay => _retryDelay;
        public float FormationSpacing => _formationSpacing;
        public float CatchUpDistance => _catchUpDistance;
        public float MaxLagDistance => _maxLagDistance;
        public float MaxLagTime => _maxLagTime;
        public float AloneWait => _aloneWait;
        public Vector2 GroupDuration => _groupDuration;
        public float MaxWaitForLatecomers => _maxWaitForLatecomers;
    }
}
