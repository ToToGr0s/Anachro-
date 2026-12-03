using System;
using System.Collections.Generic;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Anachronism.Npc
{
    // Walking groups: forms them, keeps their formation and sends each member to its spot when the group arrives.
    // A group only forms if an interest zone has a spot for each member: otherwise the NPCs keep strolling alone.
    internal sealed class NpcGroupCoordinator
    {
        private const int GroupSearchInterval = 4;

        private readonly NpcGroupSettings _settings;
        private readonly NpcZoneBook _zones;
        private readonly NpcNavMeshSampler _sampler;
        // An NPC that lost its spot to a group member needs a new destination: the manager gives it one.
        private readonly Action<NpcAgent> _onEvicted;
        private readonly List<NpcGroup> _groups = new();
        private readonly List<int> _seekers = new();
        private readonly List<Vector3> _positions = new();
        private int _groupSearchFrame;

        public NpcGroupCoordinator(NpcGroupSettings settings, NpcZoneBook zones, NpcNavMeshSampler sampler, Action<NpcAgent> onEvicted)
        {
            _settings = settings;
            _zones = zones;
            _sampler = sampler;
            _onEvicted = onEvicted;
        }

        public void Update(IReadOnlyList<NpcAgent> npcs, float dt, double now)
        {
            UpdateFormations(dt);
            if (++_groupSearchFrame >= GroupSearchInterval)
            {
                _groupSearchFrame = 0;
                FindNewGroups(npcs, now);
            }
        }

        public void Dissolve(NpcGroup group)
        {
            _groups.Remove(group);
            for (int i = group.Count - 1; i >= 0; i--)
            {
                if (group.Members[i] != null)
                    group.Members[i].ContinueAlone();
            }
        }

        public void Clear() => _groups.Clear();

        private void UpdateFormations(float dt)
        {
            float catchUpSqr = _settings.CatchUpDistance * _settings.CatchUpDistance;
            float maxLagSqr = _settings.MaxLagDistance * _settings.MaxLagDistance;
            for (int g = _groups.Count - 1; g >= 0; g--)
            {
                NpcGroup group = _groups[g];
                // Leader off the NavMesh: it will not lead the group anymore, everyone leaves alone.
                if (!group.IsValid || !group.Leader.IsOnNavMesh)
                {
                    Dissolve(group);
                    continue;
                }

                if (group.Leader.IsLeaderAtGroupPoint)
                {
                    Arrive(group);
                    continue;
                }

                for (int i = group.Count - 1; i >= 1; i--)
                {
                    NpcAgent follower = group.Members[i];
                    if (!follower.IsOnNavMesh)
                        continue;

                    Vector3 slot = GetSlotPosition(group, i);
                    Vector3 offset = slot - follower.Body.position;
                    offset.y = 0f;

                    // Blocked by an object while still moving a little: the stuck check in NpcAgent misses it.
                    follower.LagTime = offset.sqrMagnitude > maxLagSqr ? follower.LagTime + dt : 0f;
                    if (follower.LagTime >= _settings.MaxLagTime)
                        follower.DropOutOfGroup();
                    else
                        follower.FollowSlot(slot, offset.sqrMagnitude > catchUpSqr);
                }
            }
        }

        // Only the NPCs that can group up right now are tested against the others: O(seekers x NPCs), not O(NPCs²).
        // Positions are read once per search (transform.position is a native call).
        private void FindNewGroups(IReadOnlyList<NpcAgent> npcs, double now)
        {
            float awarenessSqr = _settings.AwarenessRadius * _settings.AwarenessRadius;
            float zoneOverlap = _settings.DestinationZoneRadius * 2f;
            float zoneOverlapSqr = zoneOverlap * zoneOverlap;

            _positions.Clear();
            _seekers.Clear();
            for (int i = 0; i < npcs.Count; i++)
            {
                NpcAgent npc = npcs[i];
                _positions.Add(npc != null ? npc.Body.position : default);
                if (npc != null && CanGroupUp(npc))
                    _seekers.Add(i);
            }

            foreach (int s in _seekers)
            {
                NpcAgent seeker = npcs[s];
                // Already grouped up as the other NPC of an earlier pair.
                if (!CanGroupUp(seeker))
                    continue;

                for (int o = 0; o < npcs.Count; o++)
                {
                    NpcAgent other = npcs[o];
                    if (o == s || other == null || (_positions[s] - _positions[o]).sqrMagnitude > awarenessSqr)
                        continue;

                    if (other.IsInGroup)
                        TryJoinGroup(seeker, other.Group, zoneOverlapSqr, now);
                    else if (CanGroupUp(other) && (seeker.Destination - other.Destination).sqrMagnitude <= zoneOverlapSqr)
                        TryCreateGroup(seeker, other, now);
                    else
                        continue;

                    // Grouped up or refused: done with this seeker.
                    if (!CanGroupUp(seeker))
                        break;
                }
            }
        }

        // Already heading to a zone spot: a failed group attempt would release that spot while it still walks there.
        private bool CanGroupUp(NpcAgent npc) => npc.CanFormGroup && !_zones.HasClaim(npc);

        // Only the last claim may evict a lone NPC from the table: once it succeeds the group forms,
        // so nobody is sent away for a group that does not.
        private void TryCreateGroup(NpcAgent first, NpcAgent second, double now)
        {
            if (Random.value >= _settings.JoinChance)
            {
                Refuse(first, second);
                return;
            }

            NpcAgent leader = Random.value < 0.5f ? first : second;
            NpcAgent follower = leader == first ? second : first;
            NpcInterestZone zone = _zones.PickZone(2, true, true);
            NpcAgent evicted = null;
            bool claimed = zone != null && _zones.TryClaim(leader, zone, now)
                           && _zones.TryClaimForGroup(follower, zone, leader, now, out evicted);
            if (evicted != null)
                _onEvicted(evicted);
            if (!claimed)
            {
                _zones.Release(leader);
                _zones.Release(follower);
                Refuse(first, second);
                return;
            }

            _zones.TryGetClaim(leader, out _, out Vector3 leaderSpot);
            var group = new NpcGroup(leader, leaderSpot, zone);
            group.Add(follower);
            leader.JoinGroup(group);
            follower.JoinGroup(group);
            _groups.Add(group);
        }

        private void TryJoinGroup(NpcAgent npc, NpcGroup group, float zoneOverlapSqr, double now)
        {
            if (group == null || !group.IsValid || group.Count >= _settings.MaxGroupSize
                || (npc.Destination - group.CommonPoint).sqrMagnitude > zoneOverlapSqr)
                return;

            NpcAgent evicted = null;
            bool claimed = Random.value < _settings.JoinChance
                           && _zones.TryClaimForGroup(npc, group.Zone, null, now, out evicted);
            if (evicted != null)
                _onEvicted(evicted);
            if (!claimed)
            {
                Refuse(npc, null);
                return;
            }

            group.Add(npc);
            npc.JoinGroup(group);
        }

        private void Refuse(NpcAgent first, NpcAgent second)
        {
            first.DelayNextGroupAttempt(_settings.RetryDelay);
            if (second != null)
                second.DelayNextGroupAttempt(_settings.RetryDelay);
        }

        private Vector3 GetSlotPosition(NpcGroup group, int slotIndex)
        {
            Transform leader = group.Leader.Body;
            int rank = (slotIndex + 1) / 2;
            float side = slotIndex % 2 == 1 ? 1f : -1f;
            Vector3 right = leader.right;
            right.y = 0f;

            Vector3 slot = leader.position + right.normalized * (side * rank * _settings.FormationSpacing);
            return _sampler.SnapOrDefault(slot, leader.position);
        }

        // Each member walks to its own spot on the zone border and stands there, facing the center.
        private void Arrive(NpcGroup group)
        {
            _groups.Remove(group);
            NpcInterestZone zone = group.Zone;
            for (int i = group.Count - 1; i >= 0; i--)
            {
                NpcAgent member = group.Members[i];
                if (_zones.TryGetClaim(member, out NpcInterestZone claimedZone, out Vector3 spot) && claimedZone == zone)
                    member.GoToSpot(spot, zone.Center);
                else
                    member.ContinueAlone();
            }
        }
    }
}
