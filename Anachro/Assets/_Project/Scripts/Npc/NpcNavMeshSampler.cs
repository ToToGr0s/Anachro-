using UnityEngine;
using UnityEngine.AI;

namespace Anachronism.Npc
{
    // Every NavMesh query of the NPCs: random points, stroll destinations, winding waypoints, reachability.
    // NavMesh paths are the costly part of the NPC loop: buffers are reused, nothing is allocated per call.
    internal sealed class NpcNavMeshSampler
    {
        private const float SampleRadius = 2f;
        private const float DestinationSampleRadius = 4f;
        private const float MaxDetourRatio = 1.3f;
        private const float MinProgressRatio = 0.5f;
        private const int MaxPathCorners = 64;
        // Waypoints are asked for often: fewer tries than for a destination, the fallback is a point on the path.
        private const int WaypointAttempts = 4;

        private readonly int _destinationAttempts;
        private readonly NavMeshPath _path = new();
        private readonly NavMeshPath _checkPath = new();
        private readonly Vector3[] _corners = new Vector3[MaxPathCorners];
        private readonly Vector3[] _checkCorners = new Vector3[MaxPathCorners];
        private NavMeshTriangulation _triangulation;
        private float[] _cumulativeAreas;
        private float _totalArea;

        public NpcNavMeshSampler(int destinationAttempts)
        {
            _destinationAttempts = destinationAttempts;
            _triangulation = NavMesh.CalculateTriangulation();
            int count = _triangulation.indices.Length / 3;
            _cumulativeAreas = new float[count];

            for (int i = 0; i < count; i++)
            {
                Vector3 a = _triangulation.vertices[_triangulation.indices[i * 3]];
                Vector3 b = _triangulation.vertices[_triangulation.indices[i * 3 + 1]];
                Vector3 c = _triangulation.vertices[_triangulation.indices[i * 3 + 2]];
                _totalArea += Vector3.Cross(b - a, c - a).magnitude * 0.5f;
                _cumulativeAreas[i] = _totalArea;
            }
        }

        public bool HasNavMesh => _totalArea > 0f;

        // Uniform over the surface: a triangle is picked by area, then a point inside it.
        public Vector3 RandomPoint()
        {
            float r = Random.value * _totalArea;
            int lo = 0, hi = _cumulativeAreas.Length - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (_cumulativeAreas[mid] < r) lo = mid + 1; else hi = mid;
            }

            Vector3 a = _triangulation.vertices[_triangulation.indices[lo * 3]];
            Vector3 b = _triangulation.vertices[_triangulation.indices[lo * 3 + 1]];
            Vector3 c = _triangulation.vertices[_triangulation.indices[lo * 3 + 2]];

            float u = Random.value, v = Random.value;
            if (u + v > 1f) { u = 1f - u; v = 1f - v; }
            return a + u * (b - a) + v * (c - a);
        }

        public bool CanReach(NpcAgent npc, Vector3 target) =>
            npc.Agent.CalculatePath(target, _path) && _path.status == NavMeshPathStatus.PathComplete;

        public bool TrySnap(Vector3 point, out Vector3 snapped)
        {
            bool found = NavMesh.SamplePosition(point, out NavMeshHit hit, SampleRadius, NavMesh.AllAreas);
            snapped = hit.position;
            return found;
        }

        public Vector3 SnapOrDefault(Vector3 point, Vector3 fallback) => TrySnap(point, out Vector3 snapped) ? snapped : fallback;

        public bool TryGetDestination(NpcAgent npc, out Vector3 result)
        {
            Vector2 range = npc.Behaviour.WalkDistanceRange;
            Vector3 origin = npc.Body.position;
            Vector3 farthest = default;
            float farthestDistance = 0f;

            for (int i = 0; i < _destinationAttempts; i++)
            {
                float angle = Random.value * 2f * Mathf.PI;
                float distance = Random.Range(range.x, range.y);
                Vector3 candidate = origin + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * distance;

                if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit, DestinationSampleRadius, NavMesh.AllAreas)) continue;
                if (!CanReach(npc, hit.position)) continue;

                float reached = Vector3.Distance(origin, hit.position);
                if (reached >= range.x)
                {
                    result = hit.position;
                    return true;
                }

                if (reached > farthestDistance)
                {
                    farthestDistance = reached;
                    farthest = hit.position;
                }
            }

            result = farthest;
            return farthestDistance >= npc.Behaviour.WaypointSpacingRange.x;
        }

        // Returns true when the waypoint is the destination itself (last leg of the trip).
        public bool GetNextWaypoint(NpcAgent npc, Vector3 destination, out Vector3 waypoint)
        {
            waypoint = destination;
            if (!CanReach(npc, destination))
                return true;

            int cornerCount = _path.GetCornersNonAlloc(_corners);
            float remaining = PathLength(_corners, cornerCount);
            NpcBehaviour behaviour = npc.Behaviour;
            if (remaining <= behaviour.WaypointSpacingRange.y)
                return true;

            Vector3 origin = npc.Body.position;
            Vector3 onPath = destination;
            for (int i = 0; i < WaypointAttempts; i++)
            {
                float spacing = Random.Range(behaviour.WaypointSpacingRange.x, behaviour.WaypointSpacingRange.y);
                onPath = PointAlongPath(_corners, cornerCount, spacing);
                float angle = Random.Range(-behaviour.WaypointMaxAngle, behaviour.WaypointMaxAngle);
                Vector3 candidate = origin + Quaternion.Euler(0f, angle, 0f) * (onPath - origin);

                if (TryGetProgressingWaypoint(origin, candidate, destination, remaining - spacing * MinProgressRatio, out waypoint))
                    return false;
            }

            waypoint = onPath;
            return false;
        }

        private bool TryGetProgressingWaypoint(Vector3 origin, Vector3 candidate, Vector3 destination, float maxRemaining, out Vector3 waypoint)
        {
            waypoint = default;
            if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit, SampleRadius, NavMesh.AllAreas))
                return false;

            float directDistance = Vector3.Distance(origin, hit.position);
            if (!TryGetPathLength(origin, hit.position, out float lengthToWaypoint) || lengthToWaypoint > directDistance * MaxDetourRatio + 0.5f)
                return false;
            if (!TryGetPathLength(hit.position, destination, out float lengthAfter) || lengthAfter > maxRemaining)
                return false;

            waypoint = hit.position;
            return true;
        }

        private bool TryGetPathLength(Vector3 from, Vector3 to, out float length)
        {
            length = 0f;
            if (!NavMesh.CalculatePath(from, to, NavMesh.AllAreas, _checkPath) || _checkPath.status != NavMeshPathStatus.PathComplete)
                return false;

            length = PathLength(_checkCorners, _checkPath.GetCornersNonAlloc(_checkCorners));
            return true;
        }

        private static float PathLength(Vector3[] corners, int count)
        {
            float length = 0f;
            for (int i = 1; i < count; i++)
                length += Vector3.Distance(corners[i - 1], corners[i]);
            return length;
        }

        private static Vector3 PointAlongPath(Vector3[] corners, int count, float distance)
        {
            for (int i = 1; i < count; i++)
            {
                float segment = Vector3.Distance(corners[i - 1], corners[i]);
                if (distance <= segment)
                    return Vector3.Lerp(corners[i - 1], corners[i], segment > 0f ? distance / segment : 0f);
                distance -= segment;
            }

            return corners[count - 1];
        }
    }
}
