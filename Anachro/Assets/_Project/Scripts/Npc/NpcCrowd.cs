using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Anachronism.Npc
{
    // The NPCs of the map and their number: spawned when the map loads, resized at the start of each round.
    // Removed is raised for every NPC that leaves the list (despawned or destroyed with the map), so the other
    // parts can forget it.
    internal sealed class NpcCrowd
    {
        private readonly List<NpcAgent> _npcs = new();
        // NPCs spawned holding an item (NetworkNpc.SetSpawnItem).
        private readonly HashSet<NpcAgent> _carriers = new();
        private readonly NpcSpawner _spawner;
        private readonly NpcCrowdSettings _settings;
        private readonly Object _logContext;

        public NpcCrowd(NpcSpawner spawner, NpcCrowdSettings settings, Object logContext)
        {
            _spawner = spawner;
            _settings = settings;
            _logContext = logContext;
        }

        public event Action<NpcAgent> Removed;

        public IReadOnlyList<NpcAgent> Npcs => _npcs;

        public void Fill(int players) => SpawnUpTo(TargetCount(players));

        // The map loads while the host is still alone: the crowd is resized once everyone is in the game, at the start
        // of each round. It then stays fixed for the round: a player who leaves does not remove NPCs.
        // Players may already see the map ("Replay"): NPCs appear and disappear away from them. NPCs to remove that
        // are near a player stay until a later round, so the crowd may be a bit larger than the target for a round.
        // TODO (Olivier) : rework the spawn method (O03), today random NavMesh points away from the players.
        public void Adjust(int players)
        {
            for (int i = _npcs.Count - 1; i >= 0; i--)
            {
                if (_npcs[i] == null)
                    ForgetDestroyedAt(i);
            }

            if (_settings == null)
            {
                Debug.LogWarning("NpcCrowd: no NpcCrowdSettings assigned, crowd not adjusted.", _logContext);
                return;
            }

            int target = _settings.GetCount(players);
            _spawner.CollectPlayers();
            SpawnUpTo(target);

            // Carriers are the first NPCs of the list: removing from the end alone would keep them all.
            int carrierTarget = CarrierTarget(target);
            for (int i = _npcs.Count - 1; i >= 0 && _npcs.Count > target; i--)
            {
                NpcAgent npc = _npcs[i];
                bool isOverShare = _carriers.Contains(npc)
                    ? _carriers.Count > carrierTarget
                    : _npcs.Count - _carriers.Count > target - carrierTarget;
                if (isOverShare && _spawner.IsFarFromPlayers(npc.Body.position))
                    Despawn(npc);
            }
            _spawner.ForgetPlayers();

            if (Debug.isDebugBuild)
                Debug.Log($"[NpcCrowd] Crowd adjusted to {_npcs.Count} NPCs (target {target}).", _logContext);
        }

        public void Clear()
        {
            for (int i = _npcs.Count - 1; i >= 0; i--)
            {
                if (_npcs[i] != null)
                    Despawn(_npcs[i]);
                else
                    ForgetDestroyedAt(i);
            }
        }

        // Destroyed without a despawn (server stop, map unload): it only has to leave the list.
        public void ForgetDestroyedAt(int index)
        {
            NpcAgent npc = _npcs[index];
            _npcs.RemoveAt(index);
            _carriers.Remove(npc);
            Removed?.Invoke(npc);
        }

        // Exactly the set share of the crowd holds an item (rounded to the nearest): the first NPCs spawned get one
        // until the count is reached. Spawn points and skins are random, so these are random NPCs for the players.
        private void SpawnUpTo(int target)
        {
            int carrierTarget = CarrierTarget(target);
            while (_npcs.Count < target)
            {
                bool holdsItem = _carriers.Count < carrierTarget;
                NpcAgent npc = _spawner.Spawn(holdsItem, out bool hasItem);
                // Profile not usable: already reported by the spawner, no point trying again.
                if (npc == null)
                    return;
                _npcs.Add(npc);
                // Only NPCs that really got an item count (none offline, or if the era has no item to give).
                if (hasItem)
                    _carriers.Add(npc);
            }
        }

        private int CarrierTarget(int target) => Mathf.FloorToInt(target * _spawner.CarrierRatio + 0.5f);

        private void Despawn(NpcAgent npc)
        {
            _npcs.Remove(npc);
            _carriers.Remove(npc);
            Removed?.Invoke(npc);
            _spawner.Remove(npc);
        }

        private int TargetCount(int players)
        {
            if (_settings != null)
                return _settings.GetCount(players);

            Debug.LogWarning("NpcCrowd: no NpcCrowdSettings assigned, no NPC spawned.", _logContext);
            return 0;
        }
    }
}
