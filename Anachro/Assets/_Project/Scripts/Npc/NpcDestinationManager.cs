using System;
using System.Collections.Generic;
using Anachronism.Network;
using FishNet;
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
        private NpcInterestZone[] _zones = Array.Empty<NpcInterestZone>();
        // Spot held by each NPC heading to or standing at an interest zone: two NPCs never share a spot.
        private readonly Dictionary<NpcAgent, SpotClaim> _spotClaims = new();
        private MatchManager _match;
        // Per interest zone, created once in CollectZones: claimed spots, who stands there and when they all leave.
        private readonly Dictionary<NpcInterestZone, ZoneStay> _zoneStays = new();

        private sealed class ZoneStay
        {
            private readonly bool[] _taken;
            private readonly List<NpcAgent> _standing = new();
            private float _endTime;

            public ZoneStay(int spotCount)
            {
                _taken = new bool[spotCount];
            }

            public int Claimed { get; private set; }

            public bool IsTaken(int index) => index >= _taken.Length || _taken[index];

            public void Take(int index)
            {
                _taken[index] = true;
                Claimed++;
            }

            public void Free(int index)
            {
                _taken[index] = false;
                Claimed--;
            }

            public int StandingCount => _standing.Count;

            public void AddStanding(NpcAgent npc) => _standing.Add(npc);

            public void RemoveStanding(NpcAgent npc) => _standing.Remove(npc);

            // Time.time and not TimeManager ticks: stays only run on the host, clients never read them.
            public void RestartTimer(float duration) => _endTime = Time.time + duration;

            public bool IsOver(float now) => _standing.Count > 0 && now >= _endTime;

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
                _zoneStays[zone] = new ZoneStay(zone.SpotCount);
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

        // The map loads while the host is still alone: the crowd is resized once everyone is in the game.
        // TODO (Olivier) : on "Replay" the players are already on the map, so new NPCs pop in front of them. Spawn them out of sight once the spawn method is reworked.
        private void AdjustCount()
        {
            for (int i = _npcs.Count - 1; i >= 0; i--)
            {
                if (_npcs[i] == null)
                    ForgetDestroyed(i);
            }

            int target = TargetCount();
            while (_npcs.Count < target)
            {
                if (SpawnOne(_profile) == null)
                    return;
            }

            for (int i = _npcs.Count - 1; i >= target; i--)
                Despawn(_npcs[i]);

            Debug.Log($"[NpcDestinationManager] Crowd adjusted to {_npcs.Count} NPCs.", this);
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

            Vector3 position = RandomPointOnNavMesh();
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

            stay.AddStanding(npc);
            // Claimed includes NPCs still walking to their spot: the first of a group to arrive waits for the others.
            stay.RestartTimer(stay.Claimed == 1
                ? _groupSettings.AloneWait
                : UnityEngine.Random.Range(_groupSettings.GroupDuration.x, _groupSettings.GroupDuration.y));
        }

        private void UpdateZoneStays()
        {
            float now = Time.time;
            foreach (ZoneStay stay in _zoneStays.Values)
            {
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
            FindNewGroups();
        }

        private void UpdateFormations()
        {
            float catchUpSqr = _groupSettings.CatchUpDistance * _groupSettings.CatchUpDistance;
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

                for (int i = 1; i < group.Count; i++)
                {
                    NpcAgent follower = group.Members[i];
                    if (!follower.IsOnNavMesh)
                        continue;

                    Vector3 slot = GetSlotPosition(group, i);
                    Vector3 offset = slot - follower.Body.position;
                    offset.y = 0f;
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

        // A group only forms if an interest zone has a spot for each member: otherwise the NPCs keep strolling alone.
        private void TryCreateGroup(NpcAgent first, NpcAgent second)
        {
            if (!RollJoin(first, second))
                return;

            NpcInterestZone zone = PickZone(2);
            NpcAgent leader = UnityEngine.Random.value < 0.5f ? first : second;
            NpcAgent follower = leader == first ? second : first;
            if (zone == null || !TryClaimSpot(leader, zone) || !TryClaimSpot(follower, zone))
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
            if (!TryClaimSpot(npc, group.Zone))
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

        private bool TryVisitZone(NpcAgent npc)
        {
            NpcInterestZone zone = PickZone(1);
            if (zone == null || !TryClaimSpot(npc, zone))
                return false;

            Vector3 spot = _spotClaims[npc].Position;
            bool isFinal = GetNextWaypoint(npc, spot, out Vector3 waypoint);
            npc.BeginWalk(spot, waypoint, isFinal, true, zone.Center, true);
            return true;
        }

        // Weighted by attraction, which grows with the NPCs already there; only zones with enough free spots.
        private NpcInterestZone PickZone(int neededSpots)
        {
            float total = 0f;
            foreach (NpcInterestZone zone in _zones)
                total += ZoneWeight(zone, neededSpots);
            if (total <= 0f)
                return null;

            float pick = UnityEngine.Random.value * total;
            foreach (NpcInterestZone zone in _zones)
            {
                pick -= ZoneWeight(zone, neededSpots);
                if (pick < 0f)
                    return zone;
            }
            return null;
        }

        private float ZoneWeight(NpcInterestZone zone, int neededSpots)
        {
            if (zone == null)
                return 0f;

            int occupants = CountOccupants(zone);
            return zone.SpotCount - occupants >= neededSpots ? zone.GetAttraction(occupants) : 0f;
        }

        private bool TryClaimSpot(NpcAgent npc, NpcInterestZone zone)
        {
            int count = zone.SpotCount;
            int start = UnityEngine.Random.Range(0, count);
            for (int i = 0; i < count; i++)
            {
                int index = (start + i) % count;
                if (IsSpotTaken(zone, index))
                    continue;
                if (!NavMesh.SamplePosition(zone.GetSpot(index), out NavMeshHit hit, WaypointSampleRadius, NavMesh.AllAreas))
                    continue;
                if (!npc.Agent.CalculatePath(hit.position, _path) || _path.status != NavMeshPathStatus.PathComplete)
                    continue;

                ReleaseSpot(npc);
                _spotClaims[npc] = new SpotClaim(zone, index, hit.position);
                _zoneStays[zone].Take(index);
                return true;
            }
            return false;
        }

        private int CountOccupants(NpcInterestZone zone)
        {
            return _zoneStays.TryGetValue(zone, out ZoneStay stay) ? stay.Claimed : 0;
        }

        private bool IsSpotTaken(NpcInterestZone zone, int index)
        {
            return !_zoneStays.TryGetValue(zone, out ZoneStay stay) || stay.IsTaken(index);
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
