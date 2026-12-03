using UnityEngine;

namespace Anachronism.Npc
{
    /// <summary>
    /// Point of interest placed on the map (table, stall, counter). NPCs, alone or in a group, stand on spots spread
    /// evenly along its border and face its center. The size is set here, not with the transform scale.
    /// </summary>
    public sealed class NpcInterestZone : MonoBehaviour
    {
        private const float MinSize = 0.1f;
        private static readonly Color ZoneColor = new Color(0.3f, 0.9f, 0.4f);

        [Header("Shape")]
        [Tooltip("Rectangle: Size gives width (x) and length (y). Circle: Radius gives the size.")]
        [SerializeField] private NpcInterestShape _shape = NpcInterestShape.Rectangle;
        [Tooltip("Rectangle only: width (x) and length (y) of the zone, in meters. Usually the table or stall footprint.")]
        [SerializeField] private Vector2 _size = new Vector2(2f, 4f);
        [Tooltip("Circle only: radius of the zone, in meters.")]
        [SerializeField, Min(MinSize)] private float _radius = 1.5f;
        [Tooltip("How far outside the border the NPCs stand (m), so they stand next to the table, not in it.")]
        [SerializeField, Min(0f)] private float _borderOffset = 0.6f;

        [Header("Spots")]
        [Tooltip("Max number of NPCs at this zone at the same time, spread evenly along the border. How long they stay is set in NpcGroupSettings.")]
        [SerializeField, Min(1)] private int _spots = 5;

        [Header("Attraction")]
        [Tooltip("Attraction of the zone when it is empty. Higher: picked more often than the other zones.")]
        [SerializeField, Min(0f)] private float _baseAttraction = 1f;
        [Tooltip("Attraction added for each NPC already at the zone (or heading to it): a busy table draws more people. A full zone draws no one.")]
        [SerializeField, Min(0f)] private float _attractionPerNpc = 1f;

        public Vector3 Center => transform.position;
        public int SpotCount => _spots;

        public float GetAttraction(int occupants) =>
            occupants >= _spots ? 0f : _baseAttraction + _attractionPerNpc * occupants;

        public Vector3 GetSpot(int index)
        {
            if (_shape == NpcInterestShape.Circle)
            {
                float angle = (index + 0.5f) / _spots * Mathf.PI * 2f;
                Vector3 local = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * (_radius + _borderOffset);
                return transform.position + transform.rotation * local;
            }

            float halfWidth = _size.x * 0.5f + _borderOffset;
            float halfLength = _size.y * 0.5f + _borderOffset;
            float distance = (index + 0.5f) / _spots * 4f * (halfWidth + halfLength);
            return transform.position + transform.rotation * PointOnRectangle(halfWidth, halfLength, distance);
        }

        // Walks the outline clockwise from the front-left corner.
        private static Vector3 PointOnRectangle(float halfWidth, float halfLength, float distance)
        {
            float width = halfWidth * 2f;
            float length = halfLength * 2f;
            if (distance < width)
                return new Vector3(-halfWidth + distance, 0f, halfLength);
            distance -= width;
            if (distance < length)
                return new Vector3(halfWidth, 0f, halfLength - distance);
            distance -= length;
            if (distance < width)
                return new Vector3(halfWidth - distance, 0f, -halfLength);
            distance -= width;
            return new Vector3(-halfWidth, 0f, -halfLength + Mathf.Min(distance, length));
        }

        private void OnValidate()
        {
            _size = Vector2.Max(_size, new Vector2(MinSize, MinSize));
        }

        private void OnDrawGizmos()
        {
            Gizmos.color = ZoneColor;
            Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
            if (_shape == NpcInterestShape.Circle)
            {
                const int segments = 32;
                for (int i = 0; i < segments; i++)
                {
                    float a = i * Mathf.PI * 2f / segments;
                    float b = (i + 1) * Mathf.PI * 2f / segments;
                    Gizmos.DrawLine(new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * _radius, new Vector3(Mathf.Cos(b), 0f, Mathf.Sin(b)) * _radius);
                }
            }
            else
                Gizmos.DrawWireCube(Vector3.zero, new Vector3(_size.x, 0f, _size.y));

            Gizmos.matrix = Matrix4x4.identity;
            for (int i = 0; i < _spots; i++)
                Gizmos.DrawSphere(GetSpot(i), 0.15f);
        }
    }
}
