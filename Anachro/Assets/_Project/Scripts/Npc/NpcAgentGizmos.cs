#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

namespace Anachronism.Npc
{
    // Play mode debug drawing of an NPC: its trip (yellow: current waypoint, cyan: destination), whether it stands
    // at a zone, and its walking group (one color per group, sphere above the leader).
    internal static class NpcAgentGizmos
    {
        private const float Lift = 0.1f;
        private const float HeadHeight = 2.3f;

        public static void Draw(NpcAgent npc)
        {
            if (!Application.isPlaying || npc.Profile == null)
                return;

            DrawTrip(npc);
            DrawGroup(npc);
        }

        private static void DrawTrip(NpcAgent npc)
        {
            if (!npc.IsTravelling)
                return;

            Vector3 lift = Vector3.up * Lift;
            Vector3 target = npc.CurrentTarget + lift;
            Vector3 destination = npc.Destination + lift;

            Gizmos.color = Color.yellow;
            Gizmos.DrawLine(npc.Body.position + lift, target);
            Gizmos.DrawWireSphere(target, 0.25f);

            Gizmos.color = Color.cyan;
            Gizmos.DrawWireCube(destination, Vector3.one * 0.6f);
            if (!npc.IsOnLastLeg)
            {
                Handles.color = Color.cyan;
                Handles.DrawDottedLine(target, destination, 4f);
            }
        }

        private static void DrawGroup(NpcAgent npc)
        {
            Vector3 head = npc.Body.position + Vector3.up * HeadHeight;
            NpcGroup group = npc.Group;

            if (group == null)
            {
                if (npc.IsHolding)
                {
                    Gizmos.color = Color.white;
                    Gizmos.DrawLine(head, npc.FaceTarget + Vector3.up * HeadHeight);
                    Handles.Label(head + Vector3.up * 0.3f, "at zone");
                }
                return;
            }

            NpcAgent leader = group.Leader;
            if (leader == null)
                return;

            Color groupColor = Color.HSVToRGB(Mathf.Repeat(leader.GetEntityId().GetHashCode() * 0.618f, 1f), 0.85f, 1f);
            Gizmos.color = groupColor;
            Handles.color = groupColor;

            if (leader == npc)
            {
                Gizmos.DrawSphere(head, 0.3f);
                Handles.Label(head + Vector3.up * 0.4f, $"Group: {group.Count}{(group.Zone != null ? " → " + group.Zone.name : string.Empty)}");
                Vector3 point = group.CommonPoint + Vector3.up * Lift;
                Handles.DrawWireDisc(point, Vector3.up, 0.8f);
                Handles.DrawDottedLine(npc.Body.position + Vector3.up * Lift, point, 4f);
                return;
            }

            Gizmos.DrawSphere(head, 0.15f);
            Gizmos.DrawLine(head, leader.Body.position + Vector3.up * HeadHeight);
            Gizmos.DrawWireSphere(npc.CurrentTarget + Vector3.up * Lift, 0.3f);
        }
    }
}
#endif
