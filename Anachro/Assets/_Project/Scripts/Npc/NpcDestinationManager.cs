using System;
using System.Collections.Generic;
using Anachronism.Network;
using FishNet;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Object;
using UnityEngine;
using UnityEngine.AI;

namespace Anachronism.Npc
{
    // Spawns the NPCs and picks their destinations: a stroll around them, or a spot at an interest zone (NpcInterestZone),
    // alone or as a group.
    // Online, only the host spawns the NPCs and runs their AI; clients receive them over the network (NetworkNpc).
    public class NpcDestinationManager : MonoBehaviour
    {
        [Header("Spawn")]
        [Tooltip("NPC type spawned on this map (visuals and personalities).")]
        [SerializeField] private NpcProfile _profile;
        [Tooltip("How many NPCs depending on the number of players. Adjusted when the scouting phase starts.")]
        [SerializeField] private NpcCrowdSettings _crowdSettings;
        [Tooltip("Parent of the NPCs in the offline test scene. Online, NPCs have no parent.")]
        [SerializeField] private Transform _npcParent;

        [Header("Destinations")]
        [Tooltip("Tries to find a reachable stroll destination or waypoint before giving up for this trip.")]
        [SerializeField] private int _maxAttempts = 15;

        [Header("Groups")]
        [Tooltip("Group settings (walking groups and time spent at an interest zone). Empty: NPCs never group up and do not stop at interest zones.")]
        [SerializeField] private NpcGroupSettings _groupSettings;

        private const float WaypointSampleRadius = 2f;
        private const float DestinationSampleRadius = 4f;
        private const float MaxDetourRatio = 1.3f;
        private const int SpawnPointAttempts = 20;
        private const float MinProgressRatio = 0.5f;
        private const int MaxPathCorners = 64;

        private readonly List<NpcAgent> _npcs = new();
        private readonly List<NpcGroup> _groups = new();
        private NavMeshPath _path;
        private NavMeshPath _checkPath;
        private readonly Vector3[] _corners = new Vector3[MaxPathCorners];
        private readonly Vector3[] _checkCorners = new Vector3[MaxPathCorners];
        private NavMeshTriangulation _triangulation;
        private float[] _cumulativeAreas;
        private float _totalArea;
        private NetworkManager _networkManager; // null offline (test scene started without Boot)
        // Online game started on the host: when the server stops, the loop stops with it.
        private bool _isOnlineSession;
        // NPCs already reported off the NavMesh: one warning each, not one per frame.
        private readonly HashSet<NpcAgent> _offNavMeshWarned = new();
        private int _groupSearchFrame;
        private const int GroupSearchInterval = 4;
        private NpcInterestZone[] _zones = Array.Empty<NpcInterestZone>();
        // Spot held by each NPC heading to or standing at an interest zone: two NPCs never share a spot.
        private readonly Dictionary<NpcAgent, SpotClaim> _spotClaims = new();
        // Filled only while the crowd is adjusted, so the added NPCs spawn away from the players.
        private readonly List<Vector3> _playerPositions = new();
        private readonly List<NpcAgent> _latecomers = new();
        private MatchManager _match;
        // Per interest zone, created once in CollectZones: claimed spots, who stands there and when they all leave.
        private readonly Dictionary<NpcInterestZone, ZoneStay> _zoneStays = new();

        // States of a zone, read from Claimed (spots reserved) and the standing NPCs:
        // - empty: nobody standing (some may be on their way);
        // - waiting for latecomers: standing < Claimed, until the latecomer deadline (HasLatecomersOverdue drops them);
        // - stay: everyone arrived, until the end time (alone wait or group duration);
        // - leaving: IsOver, ReleaseAll sends everyone away together and the zone is empty again.
        private sealed class ZoneStay
        {
            private readonly bool[] _taken;
            private readonly bool[] _onNavMesh;
            private readonly Vector3[] _spots;
            private readonly List<NpcAgent> _standing = new();
            private double _endTime;
            private double _latecomerDeadline;

            // Zones do not move: each spot is projected on the NavMesh once. The spot count is frozen here,
            // so changing it in the inspector during Play has no effect until the map reloads.
            public ZoneStay(NpcInterestZone zone, float sampleRadius)
            {
                int count = zone.SpotCount;
                _taken = new bool[count];
                _onNavMesh = new bool[count];
                _spots = new Vector3[count];
                for (int i = 0; i < count; i++)
                {
                    _onNavMesh[i] = NavMesh.SamplePosition(zone.GetSpot(i), out NavMeshHit hit, sampleRadius, NavMesh.AllAreas);
                    _spots[i] = hit.position;
                    if (_onNavMesh[i])
                        ValidSpotCount++;
                }
            }

            public int SpotCount => _taken.Length;

            // Spots on the NavMesh: the only ones an NPC can stand on.
            public int ValidSpotCount { get; }

            public int Claimed { get; private set; }

            public bool TryGetSpot(int index, out Vector3 position)
            {
                position = _spots[index];
                return _onNavMesh[index];
            }

            public bool IsTaken(int index) => index >= _taken.Length || _taken[index];

            // A new claim gives its NPC the full wait to walk here, even if the ones standing already waited long.
            public void Take(int index, double latecomerDeadline)
            {
                _taken[index] = true;
                Claimed++;
                _latecomerDeadline = latecomerDeadline;
            }

            public void Free(int index)
            {
                _taken[index] = false;
                Claimed--;
            }

            public int StandingCount => _standing.Count;

            public bool IsStanding(NpcAgent npc) => _standing.Contains(npc);

            // The ones already there wait for the late ones until this deadline, pushed back by each claim and arrival.
            public void AddStanding(NpcAgent npc, double latecomerDeadline)
            {
                _standing.Add(npc);
                _latecomerDeadline = latecomerDeadline;
            }

            public void RemoveStanding(NpcAgent npc) => _standing.Remove(npc);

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
                Array.Clear(_taken, 0, _taken.Length);
                _standing.Clear();
                Claimed = 0;
            }
        }

        private readonly struct SpotClaim
        {
            public SpotClaim(NpcInterestZone zone, int index, Vector3 position)
            {
                Zone = zone;
                Index = index;
                Position = position;
            }

            public NpcInterestZone Zone { get; }
            public int Index { get; }
            public Vector3 Position { get; }
        }

        private bool IsOnline => _networkManager != null && _networkManager.IsServerStarted;

        private void Start()
        {
            // Instances first: InstanceFinder logs a message when it finds none (test scene).
            _networkManager = NetworkManager.Instances.Count > 0 ? InstanceFinder.NetworkManager : null;
            if (_networkManager != null && _networkManager.IsClientStarted && !_networkManager.IsServerStarted)
            {
                enabled = false;
                return;
            }

            _isOnlineSession = IsOnline;
            _path = new NavMeshPath();
            _checkPath = new NavMeshPath();
            BuildTriangleData();
            CollectZones();
            SpawnAll();

            if (_groupSettings == null)
                Debug.LogWarning("NpcDestinationManager: no NpcGroupSettings assigned, NPCs will not group up.", this);
        }

        public void BuildTriangleData()
        {
            _triangulation = NavMesh.CalculateTriangulation();
            int count = _triangulation.indices.Length / 3;
            _cumulativeAreas = new float[count];
            _totalArea = 0f;

            for (int i = 0; i < count; i++)
            {
                Vector3 a = _triangulation.vertices[_triangulation.indices[i * 3]];
                Vector3 b = _triangulation.vertices[_triangulation.indices[i * 3 + 1]];
                Vector3 c = _triangulation.vertices[_triangulation.indices[i * 3 + 2]];
                _totalArea += Vector3.Cross(b - a, c - a).magnitude * 0.5f;
                _cumulativeAreas[i] = _totalArea;
            }
        }

        private void OnDestroy()
        {
            if (_match != null)
                _match.PhaseChanged -= OnPhaseChanged;
        }

        // The manager lives in the MapGameplay prefab and the zones in the map scene: it cannot reference them.
        private void CollectZones()
        {
            var zones = new List<NpcInterestZone>();
            foreach (NpcInterestZone zone in FindObjectsByType<NpcInterestZone>(FindObjectsInactive.Exclude))
            {
                if (zone.gameObject.scene == gameObject.scene)
                    zones.Add(zone);
            }

            _zones = zones.ToArray();
            if (_zones.Length == 0 && _groupSettings != null)
                Debug.LogWarning($"NpcDestinationManager: no NpcInterestZone in {gameObject.scene.name}, NPCs will neither group up nor visit zones.", this);
            _zoneStays.Clear();
            foreach (NpcInterestZone zone in _zones)
                _zoneStays[zone] = new ZoneStay(zone, WaypointSampleRadius);
        }

        // ---------- Spawn ----------

        private void SpawnAll()
        {
            if (_totalArea <= 0f)
            {
                Debug.LogWarning("NpcDestinationManager: no NavMesh in the scene, no NPC spawned.", this);
                return;
            }

            int target = TargetCount();
            for (int i = 0; i < target; i++)
                SpawnOne(_profile);
        }

        // The map loads while the host is still alone: the crowd is resized once everyone is in the game, at the start
        // of each round. It then stays fixed for the round: a player who leaves does not remove NPCs.
        // Players may already see the map ("Replay"): NPCs appear and disappear away from them. NPCs to remove that
        // are near a player stay until a later round, so the crowd may be a bit larger than the target for a round.
        // TODO (Olivier) : rework the spawn method (O03), today random NavMesh points away from the players.
        private void AdjustCount()
        {
            for (int i = _npcs.Count - 1; i >= 0; i--)
            {
                if (_npcs[i] == null)
                    ForgetDestroyed(i);
            }

            if (_zones.Length == 0)
                CollectZones();

            CollectPlayerPositions();
            int target = TargetCount();
            while (_npcs.Count < target)
            {
                if (SpawnOne(_profile) == null)
                    break;
            }

            for (int i = _npcs.Count - 1; i >= 0 && _npcs.Count > target; i--)
            {
                if (IsFarFromPlayers(_npcs[i].Body.position))
                    Despawn(_npcs[i]);
            }

            _playerPositions.Clear();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            Debug.Log($"[NpcDestinationManager] Crowd adjusted to {_npcs.Count} NPCs.", this);
#endif
        }

        private void CollectPlayerPositions()
        {
            _playerPositions.Clear();
            if (!IsOnline)
                return;

            foreach (NetworkConnection connection in _networkManager.ServerManager.Clients.Values)
            {
                if (connection.IsActive && connection.FirstObject != null)
                    _playerPositions.Add(connection.FirstObject.transform.position);
            }
        }

        private bool IsFarFromPlayers(Vector3 position)
        {
            if (_playerPositions.Count == 0)
                return true;

            float minSqr = _crowdSettings.MinDistanceFromPlayers * _crowdSettings.MinDistanceFromPlayers;
            foreach (Vector3 player in _playerPositions)
            {
                if ((player - position).sqrMagnitude < minSqr)
                    return false;
            }
            return true;
        }

        // Outside AdjustCount the list is empty: any point. Otherwise the first point far enough from every player,
        // or the farthest one found if the map is too small for that distance.
        private Vector3 PickSpawnPoint()
        {
            Vector3 best = RandomPointOnNavMesh();
            if (_playerPositions.Count == 0)
                return best;

            float bestDistance = DistanceToNearestPlayer(best);
            for (int i = 0; i < SpawnPointAttempts && bestDistance < _crowdSettings.MinDistanceFromPlayers; i++)
            {
                Vector3 candidate = RandomPointOnNavMesh();
                float distance = DistanceToNearestPlayer(candidate);
                if (distance > bestDistance)
                {
                    best = candidate;
                    bestDistance = distance;
                }
            }
            return best;
        }

        private float DistanceToNearestPlayer(Vector3 position)
        {
            float nearest = float.MaxValue;
            foreach (Vector3 player in _playerPositions)
                nearest = Mathf.Min(nearest, Vector3.Distance(player, position));
            return nearest;
        }

        private int TargetCount()
        {
            if (_crowdSettings == null)
            {
                Debug.LogWarning("NpcDestinationManager: no NpcCrowdSettings assigned, no NPC spawned.", this);
                return 0;
            }

            int players = _match != null && _match.IsServerInitialized ? _match.CountActivePlayers() : 1;
            return _crowdSettings.GetCount(players);
        }

        // MatchManager is a network object: it may spawn after this manager starts.
        private void TrySubscribeToMatch()
        {
            if (_match != null || MatchManager.Instance == null)
                return;

            _match = MatchManager.Instance;
            _match.PhaseChanged += OnPhaseChanged;
            // Subscribed after the switch to Scouting: that event was missed.
            if (_match.Phase == GamePhase.Scouting)
                OnPhaseChanged(GamePhase.Scouting);
        }

        private void OnPhaseChanged(GamePhase phase)
        {
            if (phase == GamePhase.Scouting && CanCommandNpcs())
                AdjustCount();
        }

        public NpcAgent SpawnOne(NpcProfile profile)
        {
            if (profile == null || profile.Prefab == null) return null;
            if (profile.PlayerMovement == null)
            {
                Debug.LogError($"NpcDestinationManager: {profile.name} has no PlayerControllerSettings, NPC not spawned.", profile);
                return null;
            }
            if (profile.BehaviourCount == 0 || profile.VisualCount == 0)
            {
                Debug.LogError($"NpcDestinationManager: {profile.name} has no personality or no visual, NPC not spawned.", profile);
                return null;
            }
            if (profile.HasEmptyBehaviourSlot)
            {
                Debug.LogError($"NpcDestinationManager: {profile.name} has an empty slot in its personalities, NPC not spawned.", profile);
                return null;
            }

            Vector3 position = PickSpawnPoint();
            Quaternion rotation = Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f);
            // Online, no parent: FishNet does not sync a parent that is not a network object.
            // The profile points to the NpcAgent of the "Controller" child: the whole prefab (its root) is instantiated.
            GameObject prefabRoot = profile.Prefab.transform.root.gameObject;
            NpcAgent npc = IsOnline
                ? Instantiate(prefabRoot, position, rotation).GetComponentInChildren<NpcAgent>()
                : InstantiateOffline(prefabRoot, position, rotation);
            // Disabled in the prefab: a client must never move an NPC itself.
            npc.Agent.enabled = true;
            npc.Agent.Warp(position);
            npc.Init(profile);

            if (IsOnline)
            {
                NetworkNpc networkNpc = npc.Body.GetComponentInChildren<NetworkNpc>();
                if (networkNpc != null)
                    networkNpc.SetSpawnProfile(profile);
                _networkManager.ServerManager.Spawn(npc.Body.gameObject, null, gameObject.scene);
            }

            _npcs.Add(npc);
            return npc;
        }

        // Offline (test scene started without Boot): FishNet logs an error then disables any NetworkObject
        // that is not spawned. The NPC is instantiated under an inactive parent (no Awake runs) and its network
        // components are removed before it is activated.
        private NpcAgent InstantiateOffline(GameObject prefabRoot, Vector3 position, Quaternion rotation)
        {
            GameObject holder = new GameObject("NpcOfflineSpawn");
            holder.SetActive(false);

            GameObject instance = Instantiate(prefabRoot, position, rotation, holder.transform);
            foreach (NetworkBehaviour networkBehaviour in instance.GetComponentsInChildren<NetworkBehaviour>(true))
                DestroyImmediate(networkBehaviour);
            if (instance.TryGetComponent(out NetworkObject networkObject))
                DestroyImmediate(networkObject);

            instance.transform.SetParent(_npcParent, true);
            Destroy(holder);
            return instance.GetComponentInChildren<NpcAgent>();
        }

        /// <summary>Host settings: removes every NPC and spawns new ones (positions, skins).</summary>
        public void RespawnAll()
        {
            if (!CanCommandNpcs())
                return;

            for (int i = _npcs.Count - 1; i >= 0; i--)
            {
                if (_npcs[i] != null)
                    Despawn(_npcs[i]);
            }

            _npcs.Clear();
            _spotClaims.Clear();
            foreach (ZoneStay stay in _zoneStays.Values)
                stay.Reset();
            _groups.Clear();
            SpawnAll();
        }

        /// <summary>Host settings: each NPC gets a new random skin, without changing behaviour.</summary>
        public void RerollSkins()
        {
            if (!IsOnline)
                return;

            foreach (NpcAgent npc in _npcs)
            {
                NetworkNpc networkNpc = npc != null ? npc.Body.GetComponentInChildren<NetworkNpc>() : null;
                if (networkNpc != null)
                    networkNpc.RerollSkin();
            }
        }

        /// <summary>Random point on the NavMesh, picked like the NPCs (also used to spawn players).</summary>
        public bool TryGetRandomPoint(out Vector3 point)
        {
            if (_totalArea <= 0f)
            {
                point = default;
                return false;
            }

            point = RandomPointOnNavMesh();
            return true;
        }

        // Disabled on a pure client (Start): only the host and the offline test scene drive the NPCs.
        private bool CanCommandNpcs() => enabled && _totalArea > 0f;

        public void Despawn(NpcAgent npc)
        {
            if (npc.Group != null)
                Dissolve(npc.Group);
            _npcs.Remove(npc);
            LeaveZone(npc);
            ReleaseSpot(npc);
            _offNavMeshWarned.Remove(npc);
            if (IsOnline)
                _networkManager.ServerManager.Despawn(npc.Body.gameObject);
            else
                Destroy(npc.Body.gameObject);
        }

        // ---------- Loop ----------

        private void Update()
        {
            // End of game: the host stops, then the map and its NavMesh unload while the NPCs still exist.
            // No more orders to give: without this stop, SetDestination and remainingDistance logged an error
            // per NPC per frame.
            if (_isOnlineSession && !_networkManager.IsServerStarted)
            {
                enabled = false;
                return;
            }

            TrySubscribeToMatch();
            float dt = Time.deltaTime;

            for (int i = 0; i < _npcs.Count; i++)
            {
                NpcAgent npc = _npcs[i];
                // Destroyed without going through Despawn (server stop, map unload).
                if (npc == null)
                {
                    ForgetDestroyed(i--);
                    continue;
                }

                // NPC off the NavMesh mid-game: it cannot receive any order (Tick gives some too), it waits
                // to get back on it. Reported once so it does not freeze without explanation.
                if (!npc.RefreshNavMeshState())
                {
                    if (_offNavMeshWarned.Add(npc))
                        Debug.LogWarning($"[NpcDestinationManager] {npc.Body.name} off the NavMesh: idle until it gets back on it.", npc.Body);
                    continue;
                }

                _offNavMeshWarned.Remove(npc);
                bool wasHolding = npc.IsHolding;
                npc.Tick(dt);
                if (!wasHolding && npc.IsHolding)
                    OnArrivedAtZone(npc);

                if (npc.NeedsDestination)
                    AssignNewDestination(npc);
                else if (npc.NeedsNextWaypoint)
                    AssignNextWaypoint(npc);
            }

            UpdateGroups();
            UpdateZoneStays();
        }

        // Alone at a zone: short wait. From 2 NPCs: group duration, restarted by every newcomer. When it ends, all leave.
        private void OnArrivedAtZone(NpcAgent npc)
        {
            if (_groupSettings == null || !_spotClaims.TryGetValue(npc, out SpotClaim claim)
                || !_zoneStays.TryGetValue(claim.Zone, out ZoneStay stay))
            {
                // Its spot was released on the way: nobody would ever end its stay.
                npc.ReleaseHold();
                return;
            }

            double now = Now();
            stay.AddStanding(npc, LatecomerDeadline(now));
            // Claimed includes NPCs still walking to their spot: the first of a group to arrive waits for the others.
            stay.RestartTimer(now, stay.Claimed == 1 ? _groupSettings.AloneWait : RandomGroupDuration());
        }

        private double LatecomerDeadline(double now) =>
            now + (_groupSettings != null ? _groupSettings.MaxWaitForLatecomers : 0f);

        private float RandomGroupDuration() =>
            UnityEngine.Random.Range(_groupSettings.GroupDuration.x, _groupSettings.GroupDuration.y);

        // Waited too long for the late ones: they lose their spot. The ones already there waited long enough:
        // their timer is not restarted, they leave once it ends. A late member of a walking group keeps following
        // it and goes its own way when the group arrives.
        private void DropLatecomers(NpcInterestZone zone, ZoneStay stay)
        {
            _latecomers.Clear();
            foreach (KeyValuePair<NpcAgent, SpotClaim> pair in _spotClaims)
            {
                if (pair.Value.Zone == zone && !stay.IsStanding(pair.Key))
                    _latecomers.Add(pair.Key);
            }

            foreach (NpcAgent npc in _latecomers)
            {
                if (npc == null || npc.IsInGroup)
                    ReleaseSpot(npc);
                else
                    AssignNewDestination(npc);
            }
            _latecomers.Clear();
        }

        // Game time in seconds: server ticks online (network rule 6), Unity time offline (test scene without Boot, no TimeManager running).
        private double Now() => IsOnline ? _networkManager.TimeManager.TicksToTime(_networkManager.TimeManager.Tick) : Time.timeAsDouble;

        private void UpdateZoneStays()
        {
            double now = Now();
            foreach (KeyValuePair<NpcInterestZone, ZoneStay> pair in _zoneStays)
            {
                ZoneStay stay = pair.Value;
                if (stay.HasLatecomersOverdue(now))
                    DropLatecomers(pair.Key, stay);
                if (stay.IsOver(now))
                    stay.ReleaseAll();
            }
        }

        // Destroyed without going through Despawn (server stop, map unload): only its bookkeeping is left to clear.
        private void ForgetDestroyed(int index)
        {
            NpcAgent npc = _npcs[index];
            _offNavMeshWarned.Remove(npc);
            LeaveZone(npc);
            ReleaseSpot(npc);
            _npcs.RemoveAt(index);
        }

        // An NPC removed while standing at a zone (despawn, map unload) no longer counts for that zone.
        private void LeaveZone(NpcAgent npc)
        {
            foreach (ZoneStay stay in _zoneStays.Values)
                stay.RemoveStanding(npc);
        }

        private void UpdateGroups()
        {
            if (_groupSettings == null)
                return;

            UpdateFormations();

            if (++_groupSearchFrame >= GroupSearchInterval)
            {
                _groupSearchFrame = 0;
                FindNewGroups();
            }
        }

        private void UpdateFormations()
        {
            float catchUpSqr = _groupSettings.CatchUpDistance * _groupSettings.CatchUpDistance;
            float maxLagSqr = _groupSettings.MaxLagDistance * _groupSettings.MaxLagDistance;
            float dt = Time.deltaTime;
            for (int g = _groups.Count - 1; g >= 0; g--)
            {
                NpcGroup group = _groups[g];
                if (!group.IsValid)
                {
                    Dissolve(group);
                    continue;
                }

                // Leader off the NavMesh: it will not lead the group anymore, everyone leaves alone.
                if (!group.Leader.IsOnNavMesh)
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
                    if (follower.LagTime >= _groupSettings.MaxLagTime)
                    {
                        follower.DropOutOfGroup();
                        continue;
                    }

                    follower.FollowSlot(slot, offset.sqrMagnitude > catchUpSqr);
                }
            }
        }

        private void FindNewGroups()
        {
            float awarenessSqr = _groupSettings.AwarenessRadius * _groupSettings.AwarenessRadius;
            float zoneOverlap = _groupSettings.DestinationZoneRadius * 2f;
            float zoneOverlapSqr = zoneOverlap * zoneOverlap;

            for (int i = 0; i < _npcs.Count; i++)
            {
                NpcAgent first = _npcs[i];
                if (!CanGroupUp(first) && !first.IsInGroup)
                    continue;

                for (int j = i + 1; j < _npcs.Count; j++)
                {
                    NpcAgent second = _npcs[j];
                    if (!CanGroupUp(first) && !CanGroupUp(second))
                        continue;
                    if ((first.Body.position - second.Body.position).sqrMagnitude > awarenessSqr)
                        continue;

                    if (CanGroupUp(first) && CanGroupUp(second))
                    {
                        if ((first.Destination - second.Destination).sqrMagnitude <= zoneOverlapSqr)
                            TryCreateGroup(first, second);
                    }
                    else if (CanGroupUp(first) && second.IsInGroup)
                        TryJoinGroup(first, second.Group, zoneOverlapSqr);
                    else if (CanGroupUp(second) && first.IsInGroup)
                        TryJoinGroup(second, first.Group, zoneOverlapSqr);
                }
            }
        }

        // Already heading to a zone spot: a failed group attempt would release that spot while it still walks there.
        private bool CanGroupUp(NpcAgent npc) => npc.CanFormGroup && !_spotClaims.ContainsKey(npc);

        // A group only forms if an interest zone has a spot for each member (a single NPC there may give up its own):
        // otherwise the NPCs keep strolling alone.
        private void TryCreateGroup(NpcAgent first, NpcAgent second)
        {
            if (!RollJoin(first, second))
                return;

            NpcInterestZone zone = PickZone(2, true, true);
            NpcAgent leader = UnityEngine.Random.value < 0.5f ? first : second;
            NpcAgent follower = leader == first ? second : first;
            if (zone == null || !TryClaimSpot(leader, zone) || !TryClaimSpotForGroup(follower, zone, leader))
            {
                ReleaseSpot(leader);
                ReleaseSpot(follower);
                DelayGroupAttempt(first, second);
                return;
            }

            NpcGroup group = new NpcGroup(leader, _spotClaims[leader].Position, zone);
            group.Add(follower);
            leader.LeadGroup(group);
            follower.FollowGroup(group);
            _groups.Add(group);
        }

        private void TryJoinGroup(NpcAgent npc, NpcGroup group, float zoneOverlapSqr)
        {
            if (group == null || !group.IsValid || group.Count >= _groupSettings.MaxGroupSize)
                return;
            if ((npc.Destination - group.CommonPoint).sqrMagnitude > zoneOverlapSqr)
                return;
            if (!RollJoin(npc, null))
                return;
            if (!TryClaimSpotForGroup(npc, group.Zone, null))
            {
                DelayGroupAttempt(npc, null);
                return;
            }

            group.Add(npc);
            npc.FollowGroup(group);
        }

        private bool RollJoin(NpcAgent first, NpcAgent second)
        {
            if (UnityEngine.Random.value < _groupSettings.JoinChance)
                return true;

            DelayGroupAttempt(first, second);
            return false;
        }

        private void DelayGroupAttempt(NpcAgent first, NpcAgent second)
        {
            first.DelayNextGroupAttempt(_groupSettings.RetryDelay);
            if (second != null)
                second.DelayNextGroupAttempt(_groupSettings.RetryDelay);
        }

        private Vector3 GetSlotPosition(NpcGroup group, int slotIndex)
        {
            Transform leader = group.Leader.Body;
            int rank = (slotIndex + 1) / 2;
            float side = slotIndex % 2 == 1 ? 1f : -1f;
            Vector3 right = leader.right;
            right.y = 0f;

            Vector3 slot = leader.position + right.normalized * (side * rank * _groupSettings.FormationSpacing);
            return NavMesh.SamplePosition(slot, out NavMeshHit hit, WaypointSampleRadius, NavMesh.AllAreas) ? hit.position : leader.position;
        }

        // Each member walks to its own spot on the zone border and stands there, facing the center.
        private void Arrive(NpcGroup group)
        {
            _groups.Remove(group);
            NpcInterestZone zone = group.Zone;

            for (int i = group.Count - 1; i >= 0; i--)
            {
                NpcAgent member = group.Members[i];
                if (_spotClaims.TryGetValue(member, out SpotClaim claim) && claim.Zone == zone)
                    member.GoToSpot(claim.Position, zone.Center);
                else
                    member.ContinueAlone();
            }
        }

        private void Dissolve(NpcGroup group)
        {
            _groups.Remove(group);
            for (int i = group.Count - 1; i >= 0; i--)
            {
                if (group.Members[i] != null)
                    group.Members[i].ContinueAlone();
            }
        }

        private void AssignNewDestination(NpcAgent npc)
        {
            ReleaseSpot(npc);

            if (_groupSettings != null && UnityEngine.Random.value < npc.Behaviour.Curiosity && TryVisitZone(npc))
                return;

            if (!TryGetDestination(npc, out Vector3 destination))
            {
                npc.Wait(1f);   // retry in 1 s
                return;
            }

            bool isFinal = GetNextWaypoint(npc, destination, out Vector3 waypoint);
            npc.BeginWalk(destination, waypoint, isFinal);
        }

        // ---------- Interest zones ----------

        // Standing at a table with others is a group, like walking together: same rules (personality allows it, Join Chance).
        private bool TryVisitZone(NpcAgent npc)
        {
            bool mayJoinOthers = npc.Behaviour.AllowsWalkingGroups && UnityEngine.Random.value < _groupSettings.JoinChance;
            NpcInterestZone zone = PickZone(1, mayJoinOthers, false);
            if (zone == null || !TryClaimSpot(npc, zone))
                return false;

            Vector3 spot = _spotClaims[npc].Position;
            bool isFinal = GetNextWaypoint(npc, spot, out Vector3 waypoint);
            npc.BeginWalk(spot, waypoint, isFinal, true, zone.Center, true);
            return true;
        }

        // Weighted by attraction, which grows with the NPCs already there; only zones with enough free spots
        // (and only empty ones when the NPC may not join others).
        private NpcInterestZone PickZone(int neededSpots, bool allowOccupied, bool canReplaceLone)
        {
            float total = 0f;
            foreach (NpcInterestZone zone in _zones)
                total += ZoneWeight(zone, neededSpots, allowOccupied, canReplaceLone);
            if (total <= 0f)
                return null;

            float pick = UnityEngine.Random.value * total;
            foreach (NpcInterestZone zone in _zones)
            {
                pick -= ZoneWeight(zone, neededSpots, allowOccupied, canReplaceLone);
                if (pick < 0f)
                    return zone;
            }
            return null;
        }

        private float ZoneWeight(NpcInterestZone zone, int neededSpots, bool allowOccupied, bool canReplaceLone)
        {
            if (zone == null || !_zoneStays.TryGetValue(zone, out ZoneStay stay))
                return 0f;
            if (!allowOccupied && stay.Claimed > 0)
                return 0f;

            // A single NPC there would leave to make room (TryReplaceLoneNpc), so it does not take a spot.
            int taken = canReplaceLone && stay.Claimed == 1 ? 0 : stay.Claimed;
            return ZoneCapacity(stay) - taken >= neededSpots ? zone.GetAttraction(stay.Claimed) : 0f;
        }

        // Everyone at a table forms one group: never more than its spots, nor than the max group size.
        private int ZoneCapacity(ZoneStay stay) =>
            _groupSettings == null ? stay.ValidSpotCount : Mathf.Min(stay.ValidSpotCount, _groupSettings.MaxGroupSize);

        // A group needs a spot for a member: if the table is full and holds a single NPC that is not part of
        // a group, that NPC leaves and the member takes its place. A table already holding a group is left alone.
        private bool TryClaimSpotForGroup(NpcAgent npc, NpcInterestZone zone, NpcAgent partner)
        {
            if (TryClaimSpot(npc, zone))
                return true;

            NpcAgent lone = null;
            Vector3 loneSpot = default;
            foreach (KeyValuePair<NpcAgent, SpotClaim> pair in _spotClaims)
            {
                NpcAgent other = pair.Key;
                if (pair.Value.Zone != zone || other == npc || other == partner || other == null)
                    continue;
                if (lone != null || other.IsInGroup)
                    return false;
                lone = other;
                loneSpot = pair.Value.Position;
            }
            // Only chase it away if the member can reach the spot it frees.
            if (lone == null || !npc.Agent.CalculatePath(loneSpot, _path) || _path.status != NavMeshPathStatus.PathComplete)
                return false;

            // Its spot is freed and taken before it picks a new destination, so it cannot pick that table again.
            LeaveZone(lone);
            ReleaseSpot(lone);
            bool claimed = TryClaimSpot(npc, zone);
            if (lone.IsHolding)
                lone.ReleaseHold();
            else
                AssignNewDestination(lone);
            return claimed;
        }

        private bool TryClaimSpot(NpcAgent npc, NpcInterestZone zone)
        {
            if (!_zoneStays.TryGetValue(zone, out ZoneStay stay) || stay.Claimed >= ZoneCapacity(stay))
                return false;

            int count = stay.SpotCount;
            int start = UnityEngine.Random.Range(0, count);
            for (int i = 0; i < count; i++)
            {
                int index = (start + i) % count;
                if (stay.IsTaken(index) || !stay.TryGetSpot(index, out Vector3 spot))
                    continue;
                if (!npc.Agent.CalculatePath(spot, _path) || _path.status != NavMeshPathStatus.PathComplete)
                    continue;

                ReleaseSpot(npc);
                _spotClaims[npc] = new SpotClaim(zone, index, spot);
                stay.Take(index, LatecomerDeadline(Now()));
                return true;
            }
            return false;
        }

        private void ReleaseSpot(NpcAgent npc)
        {
            if (_spotClaims.Remove(npc, out SpotClaim claim) && _zoneStays.TryGetValue(claim.Zone, out ZoneStay stay))
                stay.Free(claim.Index);
        }

        private void AssignNextWaypoint(NpcAgent npc)
        {
            bool isFinal = GetNextWaypoint(npc, npc.Destination, out Vector3 waypoint);
            npc.SetWaypoint(waypoint, isFinal);
        }

        private bool GetNextWaypoint(NpcAgent npc, Vector3 destination, out Vector3 waypoint)
        {
            waypoint = destination;
            if (!npc.Agent.CalculatePath(destination, _path) || _path.status != NavMeshPathStatus.PathComplete)
                return true;

            int cornerCount = _path.GetCornersNonAlloc(_corners);
            float remaining = PathLength(_corners, cornerCount);
            NpcBehaviour behaviour = npc.Behaviour;
            if (remaining <= behaviour.WaypointSpacingRange.y)
                return true;

            Vector3 origin = npc.Body.position;
            Vector3 onPath = destination;
            for (int i = 0; i < _maxAttempts; i++)
            {
                float spacing = UnityEngine.Random.Range(behaviour.WaypointSpacingRange.x, behaviour.WaypointSpacingRange.y);
                onPath = PointAlongPath(_corners, cornerCount, spacing);
                float angle = UnityEngine.Random.Range(-behaviour.WaypointMaxAngle, behaviour.WaypointMaxAngle);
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
            if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit, WaypointSampleRadius, NavMesh.AllAreas))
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

        private bool TryGetDestination(NpcAgent npc, out Vector3 result)
        {
            Vector2 range = npc.Behaviour.WalkDistanceRange;
            Vector3 origin = npc.Body.position;
            Vector3 farthest = default;
            float farthestDistance = 0f;

            for (int i = 0; i < _maxAttempts; i++)
            {
                Vector2 direction = UnityEngine.Random.insideUnitCircle.normalized;
                if (direction == Vector2.zero) continue;

                float distance = UnityEngine.Random.Range(range.x, range.y);
                Vector3 candidate = origin + new Vector3(direction.x, 0f, direction.y) * distance;

                if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit, DestinationSampleRadius, NavMesh.AllAreas)) continue;
                if (!npc.Agent.CalculatePath(hit.position, _path) || _path.status != NavMeshPathStatus.PathComplete) continue;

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

        private Vector3 RandomPointOnNavMesh()
        {
            float r = UnityEngine.Random.value * _totalArea;
            int lo = 0, hi = _cumulativeAreas.Length - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (_cumulativeAreas[mid] < r) lo = mid + 1; else hi = mid;
            }

            Vector3 a = _triangulation.vertices[_triangulation.indices[lo * 3]];
            Vector3 b = _triangulation.vertices[_triangulation.indices[lo * 3 + 1]];
            Vector3 c = _triangulation.vertices[_triangulation.indices[lo * 3 + 2]];

            float u = UnityEngine.Random.value, v = UnityEngine.Random.value;
            if (u + v > 1f) { u = 1f - u; v = 1f - v; }
            return a + u * (b - a) + v * (c - a);
        }
    }
}
