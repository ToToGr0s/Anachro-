using System;
using System.Collections.Generic;
using UnityEngine;

namespace Anachronism.Npc
{
    // One interest zone during the game: who claimed each spot, who stands there and when they all leave.
    // States, read from Claimed and the standing NPCs:
    // - empty: nobody standing (some may be on their way);
    // - waiting for latecomers: standing < Claimed, until the latecomer deadline (HasLatecomersOverdue drops them);
    // - stay: everyone arrived, until the end time (alone wait or group duration);
    // - leaving: IsOver, ReleaseAll sends everyone away together and the zone is empty again.
    internal sealed class NpcZoneStay
    {
        private readonly NpcAgent[] _claimants;
        private readonly bool[] _onNavMesh;
        private readonly Vector3[] _spots;
        private readonly List<NpcAgent> _standing = new();
        private double _endTime;
        private double _latecomerDeadline;

        // spots: positions already projected on the NavMesh; onNavMesh: false for a spot no NPC can reach.
        public NpcZoneStay(NpcInterestZone zone, Vector3[] spots, bool[] onNavMesh)
        {
            Zone = zone;
            _spots = spots;
            _onNavMesh = onNavMesh;
            _claimants = new NpcAgent[spots.Length];
            foreach (bool valid in onNavMesh)
            {
                if (valid)
                    ValidSpotCount++;
            }
        }

        public NpcInterestZone Zone { get; }
        public int SpotCount => _claimants.Length;
        // Spots on the NavMesh: the only ones an NPC can stand on.
        public int ValidSpotCount { get; }
        public int Claimed { get; private set; }

        public Vector3 GetSpot(int index) => _spots[index];

        public NpcAgent GetClaimant(int index) => _claimants[index];

        public bool IsFree(int index) => _onNavMesh[index] && _claimants[index] == null;

        public int NearestFreeSpot(Vector3 from)
        {
            int nearest = -1;
            float nearestSqr = float.MaxValue;
            for (int i = 0; i < _spots.Length; i++)
            {
                float sqr = (_spots[i] - from).sqrMagnitude;
                if (IsFree(i) && sqr < nearestSqr)
                {
                    nearest = i;
                    nearestSqr = sqr;
                }
            }
            return nearest;
        }

        // A new claim gives its NPC the full wait to walk here, even if the ones standing already waited long.
        public void Take(int index, NpcAgent npc, double latecomerDeadline)
        {
            _claimants[index] = npc;
            Claimed++;
            _latecomerDeadline = latecomerDeadline;
        }

        public void Free(int index, NpcAgent npc)
        {
            _claimants[index] = null;
            Claimed--;
            _standing.Remove(npc);
        }

        public bool IsStanding(NpcAgent npc) => _standing.Contains(npc);

        // The ones already there wait for the late ones until this deadline, pushed back by each claim and arrival.
        public void AddStanding(NpcAgent npc, double latecomerDeadline)
        {
            _standing.Add(npc);
            _latecomerDeadline = latecomerDeadline;
        }

        public void RestartTimer(double now, float duration) => _endTime = now + duration;

        public bool HasLatecomersOverdue(double now) =>
            _standing.Count > 0 && Claimed > _standing.Count && now >= _latecomerDeadline;

        // Never while an NPC that claimed a spot is still on its way: the ones already there wait for it,
        // and its arrival restarts the timer. Late too long: see HasLatecomersOverdue.
        public bool IsOver(double now) => _standing.Count > 0 && _standing.Count >= Claimed && now >= _endTime;

        public void ReleaseAll()
        {
            foreach (NpcAgent npc in _standing)
            {
                if (npc != null)
                    npc.ReleaseHold();
            }
            _standing.Clear();
        }

        public void Reset()
        {
            Array.Clear(_claimants, 0, _claimants.Length);
            _standing.Clear();
            Claimed = 0;
        }
    }
}
