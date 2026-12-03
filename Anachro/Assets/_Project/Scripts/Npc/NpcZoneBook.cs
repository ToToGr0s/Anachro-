using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

namespace Anachronism.Npc
{
    // Interest zones of the map and the spot held by each NPC heading to or standing at one: two NPCs never share a spot.
    internal sealed class NpcZoneBook
    {
        private readonly NpcGroupSettings _settings;
        private readonly NpcNavMeshSampler _sampler;
        private readonly Dictionary<NpcAgent, (NpcZoneStay Stay, int Index)> _claims = new();
        private readonly Dictionary<NpcInterestZone, NpcZoneStay> _byZone = new();
        private NpcZoneStay[] _stays = Array.Empty<NpcZoneStay>();
        private float[] _weights = Array.Empty<float>();

        // Settings may be null: NPCs then never stop at a zone.
        public NpcZoneBook(NpcGroupSettings settings, NpcNavMeshSampler sampler)
        {
            _settings = settings;
            _sampler = sampler;
        }

        public bool HasZones => _stays.Length > 0;

        // The manager lives in the MapGameplay prefab and the zones in the map scene: it cannot reference them.
        public void Collect(Scene scene)
        {
            var stays = new List<NpcZoneStay>();
            foreach (NpcInterestZone zone in Object.FindObjectsByType<NpcInterestZone>(FindObjectsInactive.Exclude))
            {
                if (zone.gameObject.scene == scene)
                    stays.Add(CreateStay(zone));
            }

            _stays = stays.ToArray();
            _weights = new float[_stays.Length];
            _byZone.Clear();
            foreach (NpcZoneStay stay in _stays)
                _byZone[stay.Zone] = stay;
        }

        // Zones do not move: each spot is projected on the NavMesh once. The spot count is frozen here,
        // so changing it in the inspector during Play has no effect until the map reloads.
        private NpcZoneStay CreateStay(NpcInterestZone zone)
        {
            int count = zone.SpotCount;
            var spots = new Vector3[count];
            var onNavMesh = new bool[count];
            for (int i = 0; i < count; i++)
                onNavMesh[i] = _sampler.TrySnap(zone.GetSpot(i), out spots[i]);
            return new NpcZoneStay(zone, spots, onNavMesh);
        }

        public bool HasClaim(NpcAgent npc) => _claims.ContainsKey(npc);

        public bool TryGetClaim(NpcAgent npc, out NpcInterestZone zone, out Vector3 spot)
        {
            bool found = _claims.TryGetValue(npc, out var claim);
            zone = found ? claim.Stay.Zone : null;
            spot = found ? claim.Stay.GetSpot(claim.Index) : default;
            return found;
        }

        // Weighted by attraction, which grows with the NPCs already there; only zones with enough free spots
        // (and only empty ones when the NPC may not join others).
        public NpcInterestZone PickZone(int neededSpots, bool allowOccupied, bool canReplaceLone)
        {
            float total = 0f;
            for (int i = 0; i < _stays.Length; i++)
            {
                _weights[i] = ZoneWeight(_stays[i], neededSpots, allowOccupied, canReplaceLone);
                total += _weights[i];
            }
            if (total <= 0f)
                return null;

            float pick = Random.value * total;
            for (int i = 0; i < _stays.Length; i++)
            {
                pick -= _weights[i];
                if (pick < 0f)
                    return _stays[i].Zone;
            }
            return null;
        }

        private float ZoneWeight(NpcZoneStay stay, int neededSpots, bool allowOccupied, bool canReplaceLone)
        {
            if (stay.Zone == null || (!allowOccupied && stay.Claimed > 0))
                return 0f;

            // A single NPC there would leave to make room (TryClaimForGroup), so it does not take a spot.
            int taken = canReplaceLone && stay.Claimed == 1 ? 0 : stay.Claimed;
            return Capacity(stay) - taken >= neededSpots ? stay.Zone.GetAttraction(stay.Claimed) : 0f;
        }

        // Everyone at a table forms one group: never more than its spots, nor than the max group size.
        private int Capacity(NpcZoneStay stay) =>
            _settings == null ? stay.ValidSpotCount : Mathf.Min(stay.ValidSpotCount, _settings.MaxGroupSize);

        // The nearest free spot first: one path check is usually enough.
        public bool TryClaim(NpcAgent npc, NpcInterestZone zone, double now)
        {
            if (!_byZone.TryGetValue(zone, out NpcZoneStay stay) || stay.Claimed >= Capacity(stay))
                return false;

            int nearest = stay.NearestFreeSpot(npc.Body.position);
            if (nearest < 0)
                return false;
            if (TryTake(npc, stay, nearest, now))
                return true;

            for (int i = 0; i < stay.SpotCount; i++)
            {
                if (i != nearest && stay.IsFree(i) && TryTake(npc, stay, i, now))
                    return true;
            }
            return false;
        }

        private bool TryTake(NpcAgent npc, NpcZoneStay stay, int index, double now)
        {
            if (!_sampler.CanReach(npc, stay.GetSpot(index)))
                return false;

            Release(npc);
            _claims[npc] = (stay, index);
            stay.Take(index, npc, LatecomerDeadline(now));
            return true;
        }

        // A group needs a spot for a member: if the table is full and holds a single NPC that is not part of
        // a group, that NPC (evicted) loses its spot and the member takes it. A table already holding a group is left alone.
        public bool TryClaimForGroup(NpcAgent npc, NpcInterestZone zone, NpcAgent partner, double now, out NpcAgent evicted)
        {
            evicted = null;
            if (TryClaim(npc, zone, now))
                return true;
            if (!_byZone.TryGetValue(zone, out NpcZoneStay stay))
                return false;

            NpcAgent lone = null;
            int loneIndex = -1;
            for (int i = 0; i < stay.SpotCount; i++)
            {
                NpcAgent other = stay.GetClaimant(i);
                if (other == null || other == npc || other == partner)
                    continue;
                if (lone != null || other.IsInGroup)
                    return false;
                lone = other;
                loneIndex = i;
            }
            // Only evict it if the member can reach the spot it frees.
            if (lone == null || !_sampler.CanReach(npc, stay.GetSpot(loneIndex)))
                return false;

            Release(lone);
            evicted = lone;
            return TryClaim(npc, zone, now);
        }

        public void Release(NpcAgent npc)
        {
            if (_claims.Remove(npc, out var claim))
                claim.Stay.Free(claim.Index, npc);
        }

        // Alone at a zone: short wait. From 2 NPCs: group duration, restarted by every newcomer.
        public bool TryStand(NpcAgent npc, double now)
        {
            if (_settings == null || !_claims.TryGetValue(npc, out var claim))
                return false;

            NpcZoneStay stay = claim.Stay;
            stay.AddStanding(npc, LatecomerDeadline(now));
            // Claimed includes NPCs still walking to their spot: the first of a group to arrive waits for the others.
            stay.RestartTimer(now, stay.Claimed == 1 ? _settings.AloneWait : RandomGroupDuration());
            return true;
        }

        // Late NPCs lose their spot; those walking alone are added to sentAway for a new destination. A late member
        // of a walking group keeps following it and goes its own way when the group arrives. The ones already there
        // waited long enough: their timer is not restarted, they leave once it ends.
        public void Update(double now, List<NpcAgent> sentAway)
        {
            foreach (NpcZoneStay stay in _stays)
            {
                if (stay.HasLatecomersOverdue(now))
                {
                    for (int i = 0; i < stay.SpotCount; i++)
                    {
                        NpcAgent npc = stay.GetClaimant(i);
                        if (npc is null || stay.IsStanding(npc))
                            continue;

                        Release(npc);
                        if (npc != null && !npc.IsInGroup)
                            sentAway.Add(npc);
                    }
                }

                if (stay.IsOver(now))
                    stay.ReleaseAll();
            }
        }

        public void Reset()
        {
            _claims.Clear();
            foreach (NpcZoneStay stay in _stays)
                stay.Reset();
        }

        private double LatecomerDeadline(double now) => now + (_settings != null ? _settings.MaxWaitForLatecomers : 0f);

        private float RandomGroupDuration() => Random.Range(_settings.GroupDuration.x, _settings.GroupDuration.y);
    }
}
