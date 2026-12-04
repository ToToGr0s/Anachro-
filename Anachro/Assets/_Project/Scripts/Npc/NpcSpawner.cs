using System.Collections.Generic;
using Anachronism.Network;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Object;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Anachronism.Npc
{
    // Creates and removes one NPC, online (network object spawned by the host) or offline (test scene without Boot),
    // and picks where it appears: away from the players while they are known (NpcCrowd.Adjust).
    internal sealed class NpcSpawner
    {
        private const int SpawnPointAttempts = 20;

        private readonly NpcProfile _profile;
        private readonly NpcCrowdSettings _crowdSettings;
        private readonly Transform _offlineParent;
        private readonly NpcNavMeshSampler _sampler;
        private readonly Scene _scene;
        private readonly NetworkManager _network;
        private readonly List<Vector3> _playerPositions = new();
        // Checked once: an incomplete profile is logged once, not on every spawn.
        private readonly bool _canSpawn;

        // network: null offline (test scene started without Boot).
        public NpcSpawner(NpcProfile profile, NpcCrowdSettings crowdSettings, Transform offlineParent, NpcNavMeshSampler sampler,
            Scene scene, NetworkManager network)
        {
            _profile = profile;
            _crowdSettings = crowdSettings;
            _offlineParent = offlineParent;
            _sampler = sampler;
            _scene = scene;
            _network = network;
            _canSpawn = IsProfileValid();
            HeldItem heldItem = _canSpawn ? _profile.Prefab.transform.root.GetComponentInChildren<HeldItem>(true) : null;
            CarrierRatio = heldItem != null ? heldItem.CarrierRatio : 0f;
        }

        // Share of the NPCs holding an item, read once on the prefab (GameplayTuning through its HeldItem).
        public float CarrierRatio { get; }

        private bool IsOnline => _network != null && _network.IsServerStarted;

        // Online only: offline there is no player object to avoid.
        public void CollectPlayers()
        {
            _playerPositions.Clear();
            if (!IsOnline)
                return;

            foreach (NetworkConnection connection in _network.ServerManager.Clients.Values)
            {
                if (connection.IsActive && connection.FirstObject != null)
                    _playerPositions.Add(connection.FirstObject.transform.position);
            }
        }

        public void ForgetPlayers() => _playerPositions.Clear();

        public bool IsFarFromPlayers(Vector3 position) => SqrDistanceToNearestPlayer(position) >= MinSqrDistance;

        private float MinSqrDistance => _crowdSettings.MinDistanceFromPlayers * _crowdSettings.MinDistanceFromPlayers;

        // hasItem: the NPC really got an item (online only, and the era must have items to give).
        public NpcAgent Spawn(bool holdsItem, out bool hasItem)
        {
            hasItem = false;
            if (!_canSpawn)
                return null;

            Vector3 position = PickSpawnPoint();
            Quaternion rotation = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);
            // Online, no parent: FishNet does not sync a parent that is not a network object.
            // The profile points to the NpcAgent of the "Controller" child: the whole prefab (its root) is instantiated.
            GameObject prefabRoot = _profile.Prefab.transform.root.gameObject;
            NpcAgent npc = IsOnline
                ? Object.Instantiate(prefabRoot, position, rotation).GetComponentInChildren<NpcAgent>()
                : InstantiateOffline(prefabRoot, position, rotation);
            // Disabled in the prefab: a client must never move an NPC itself.
            npc.Agent.enabled = true;
            npc.Agent.Warp(position);
            npc.Init(_profile);

            if (IsOnline)
            {
                NetworkNpc networkNpc = npc.Body.GetComponentInChildren<NetworkNpc>();
                if (networkNpc != null)
                {
                    networkNpc.SetSpawnProfile(_profile);
                    networkNpc.SetSpawnItem(holdsItem);
                }
                _network.ServerManager.Spawn(npc.Body.gameObject, null, _scene);
                // Spawn runs OnStartServer right away: the item is already given or refused.
                hasItem = networkNpc != null && networkNpc.HasItem;
            }
            return npc;
        }

        public void Remove(NpcAgent npc)
        {
            if (IsOnline)
                _network.ServerManager.Despawn(npc.Body.gameObject);
            else
                Object.Destroy(npc.Body.gameObject);
        }

        private bool IsProfileValid()
        {
            if (_profile == null || _profile.Prefab == null)
                return false;
            if (_profile.PlayerMovement == null)
            {
                Debug.LogError($"NpcSpawner: {_profile.name} has no PlayerControllerSettings, NPC not spawned.", _profile);
                return false;
            }
            if (_profile.BehaviourCount == 0 || _profile.VisualCount == 0)
            {
                Debug.LogError($"NpcSpawner: {_profile.name} has no personality or no visual, NPC not spawned.", _profile);
                return false;
            }
            if (_profile.HasEmptyBehaviourSlot)
            {
                Debug.LogError($"NpcSpawner: {_profile.name} has an empty slot in its personalities, NPC not spawned.", _profile);
                return false;
            }
            return true;
        }

        // No player known: any point. Otherwise the first point far enough from every player,
        // or the farthest one found if the map is too small for that distance.
        private Vector3 PickSpawnPoint()
        {
            Vector3 best = _sampler.RandomPoint();
            if (_playerPositions.Count == 0)
                return best;

            float minSqrDistance = MinSqrDistance;
            float bestDistance = SqrDistanceToNearestPlayer(best);
            for (int i = 0; i < SpawnPointAttempts && bestDistance < minSqrDistance; i++)
            {
                Vector3 candidate = _sampler.RandomPoint();
                float distance = SqrDistanceToNearestPlayer(candidate);
                if (distance > bestDistance)
                {
                    best = candidate;
                    bestDistance = distance;
                }
            }
            return best;
        }

        private float SqrDistanceToNearestPlayer(Vector3 position)
        {
            float nearest = float.MaxValue;
            foreach (Vector3 player in _playerPositions)
                nearest = Mathf.Min(nearest, (player - position).sqrMagnitude);
            return nearest;
        }

        // FishNet logs an error then disables any NetworkObject that is not spawned. The NPC is instantiated under
        // an inactive parent (no Awake runs) and its network components are removed before it is activated.
        private NpcAgent InstantiateOffline(GameObject prefabRoot, Vector3 position, Quaternion rotation)
        {
            GameObject holder = new GameObject("NpcOfflineSpawn");
            holder.SetActive(false);

            GameObject instance = Object.Instantiate(prefabRoot, position, rotation, holder.transform);
            foreach (NetworkBehaviour networkBehaviour in instance.GetComponentsInChildren<NetworkBehaviour>(true))
                Object.DestroyImmediate(networkBehaviour);
            if (instance.TryGetComponent(out NetworkObject networkObject))
                Object.DestroyImmediate(networkObject);

            instance.transform.SetParent(_offlineParent, true);
            Object.Destroy(holder);
            return instance.GetComponentInChildren<NpcAgent>();
        }
    }
}
