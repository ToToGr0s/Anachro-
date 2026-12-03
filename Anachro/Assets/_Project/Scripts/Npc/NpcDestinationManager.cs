using System.Collections.Generic;
using Anachronism.Network;
using FishNet;
using FishNet.Managing;
using UnityEngine;

namespace Anachronism.Npc
{
    // Runs the NPCs on the host: each frame it ticks them and tells them where to go next, a stroll or a spot at an
    // interest zone. It keeps the settings and the public API, and delegates the rest:
    // NpcCrowd (which NPCs exist), NpcNavMeshSampler (paths), NpcZoneBook (zones and spots), NpcGroupCoordinator (groups).
    // Online, only the host runs this loop; clients receive the NPCs over the network (NetworkNpc).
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
        [Tooltip("Tries to find a reachable stroll destination before waiting 1 s and trying again.")]
        [SerializeField] private int _maxAttempts = 15;

        [Header("Groups")]
        [Tooltip("Group settings (walking groups and time spent at an interest zone). Empty: NPCs never group up and do not stop at interest zones.")]
        [SerializeField] private NpcGroupSettings _groupSettings;

        // NavMesh paths are the costly part of the loop: NPCs that need a destination or a waypoint queue up,
        // and only this many are served per frame, so many NPCs leaving together do not cause a spike.
        private const int PathRequestsPerFrame = 4;
        private const float RetryDelay = 1f;

        private readonly Queue<NpcAgent> _pathQueue = new();
        private readonly HashSet<NpcAgent> _pathQueued = new();
        private readonly List<NpcAgent> _sentAway = new();
        private NpcNavMeshSampler _sampler;
        private NpcZoneBook _zones;
        private NpcCrowd _crowd;
        private NpcGroupCoordinator _groups; // null without group settings
        private NetworkManager _networkManager; // null offline (test scene started without Boot)
        // Online game started on the host: when the server stops, the loop stops with it.
        private bool _isOnlineSession;
        private MatchManager _match;
        // Game time read once per frame (Now): every zone timer of the frame uses the same value.
        private double _frameTime;

        private bool IsOnline => _networkManager != null && _networkManager.IsServerStarted;

        // Disabled on a pure client (Start): only the host and the offline test scene drive the NPCs.
        private bool CanCommandNpcs => enabled && _sampler != null && _sampler.HasNavMesh;

        private int PlayerCount => _match != null && _match.IsServerInitialized ? _match.CountActivePlayers() : 1;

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
            _sampler = new NpcNavMeshSampler(_maxAttempts);
            _zones = new NpcZoneBook(_groupSettings, _sampler);
            var spawner = new NpcSpawner(_profile, _crowdSettings, _npcParent, _sampler, gameObject.scene, _networkManager);
            _crowd = new NpcCrowd(spawner, _crowdSettings, this);
            _crowd.Removed += OnNpcRemoved;
            if (_groupSettings != null)
                _groups = new NpcGroupCoordinator(_groupSettings, _zones, _sampler, SendAway);
            else
                Debug.LogWarning("NpcDestinationManager: no NpcGroupSettings assigned, NPCs will not group up.", this);

            CollectZones();
            if (_sampler.HasNavMesh)
                _crowd.Fill(PlayerCount);
            else
                Debug.LogWarning("NpcDestinationManager: no NavMesh in the scene, no NPC spawned.", this);
        }

        private void OnDestroy()
        {
            if (_match != null)
                _match.PhaseChanged -= OnPhaseChanged;
            if (_crowd != null)
                _crowd.Removed -= OnNpcRemoved;
        }

        private void CollectZones()
        {
            _zones.Collect(gameObject.scene);
            if (!_zones.HasZones && _groupSettings != null)
                Debug.LogWarning($"NpcDestinationManager: no NpcInterestZone in {gameObject.scene.name}, NPCs will neither group up nor visit zones.", this);
        }

        // Game time in seconds: server ticks online (network rule 6), Unity time offline (test scene without Boot, no TimeManager running).
        private double Now() => IsOnline ? _networkManager.TimeManager.TicksToTime(_networkManager.TimeManager.Tick) : Time.timeAsDouble;

        // ---------- Rounds ----------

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
            if (phase != GamePhase.Scouting || !CanCommandNpcs)
                return;

            // Zones not found when the map loaded: the map scene may finish loading after this manager.
            if (!_zones.HasZones)
                CollectZones();
            _crowd.Adjust(PlayerCount);
        }

        private void OnNpcRemoved(NpcAgent npc)
        {
            if (_groups != null && npc.Group != null)
                _groups.Dissolve(npc.Group);
            _zones.Release(npc);
            _pathQueued.Remove(npc);
        }

        // ---------- Host tools ----------

        /// <summary>Host settings: removes every NPC and spawns new ones (positions, skins).</summary>
        public void RespawnAll()
        {
            if (!CanCommandNpcs)
                return;

            _crowd.Clear();
            _zones.Reset();
            _groups?.Clear();
            _pathQueue.Clear();
            _pathQueued.Clear();
            _crowd.Fill(PlayerCount);
        }

        /// <summary>Host settings: each NPC gets a new random skin, without changing behaviour.</summary>
        public void RerollSkins()
        {
            if (!IsOnline)
                return;

            foreach (NpcAgent npc in _crowd.Npcs)
            {
                NetworkNpc networkNpc = npc != null ? npc.Body.GetComponentInChildren<NetworkNpc>() : null;
                if (networkNpc != null)
                    networkNpc.RerollSkin();
            }
        }

        /// <summary>Removes an NPC from the crowd and despawns it (shot by a hunter, for example).</summary>
        public void Despawn(NpcAgent npc)
        {
            for (int i = _crowd.Npcs.Count - 1; i >= 0; i--)
            {
                if (_crowd.Npcs[i] == npc)
                {
                    _crowd.ForgetDestroyedAt(i);
                    break;
                }
            }

            if (IsOnline)
                _networkManager.ServerManager.Despawn(npc.Body.gameObject);
            else
                Destroy(npc.Body.gameObject);
        }

        /// <summary>Random point on the NavMesh, picked like the NPCs (also used to spawn players).</summary>
        public bool TryGetRandomPoint(out Vector3 point)
        {
            bool hasNavMesh = _sampler != null && _sampler.HasNavMesh;
            point = hasNavMesh ? _sampler.RandomPoint() : default;
            return hasNavMesh;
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
            _frameTime = Now();
            TickNpcs(dt);
            ServePathRequests();
            _groups?.Update(_crowd.Npcs, dt, _frameTime);
            UpdateZones();
        }

        private void TickNpcs(float dt)
        {
            IReadOnlyList<NpcAgent> npcs = _crowd.Npcs;
            for (int i = 0; i < npcs.Count; i++)
            {
                NpcAgent npc = npcs[i];
                // Destroyed without going through a despawn (server stop, map unload).
                if (npc == null)
                {
                    _crowd.ForgetDestroyedAt(i--);
                    continue;
                }

                // NPC off the NavMesh mid-game: it cannot receive any order (Tick gives some too), it waits
                // to get back on it. Reported once so it does not freeze without explanation.
                bool wasOnNavMesh = npc.IsOnNavMesh;
                if (!npc.RefreshNavMeshState())
                {
                    if (wasOnNavMesh)
                        Debug.LogWarning($"[NpcDestinationManager] {npc.Body.name} off the NavMesh: idle until it gets back on it.", npc.Body);
                    continue;
                }

                bool wasHolding = npc.IsHolding;
                npc.Tick(dt);
                // Arrived at a zone whose spot was released on the way: nobody would ever end its stay.
                if (!wasHolding && npc.IsHolding && !_zones.TryStand(npc, _frameTime))
                    npc.ReleaseHold();

                if ((npc.NeedsDestination || npc.NeedsNextWaypoint) && _pathQueued.Add(npc))
                    _pathQueue.Enqueue(npc);
            }
        }

        private void ServePathRequests()
        {
            int served = 0;
            while (served < PathRequestsPerFrame && _pathQueue.Count > 0)
            {
                NpcAgent npc = _pathQueue.Dequeue();
                // Removed while queued, or off the NavMesh: asked again once it can move.
                if (!_pathQueued.Remove(npc) || npc == null || !npc.IsOnNavMesh)
                    continue;

                if (npc.NeedsDestination)
                    AssignNewDestination(npc);
                else if (npc.NeedsNextWaypoint)
                    AssignNextWaypoint(npc);
                else
                    continue;
                served++;
            }
        }

        private void UpdateZones()
        {
            _zones.Update(_frameTime, _sentAway);
            foreach (NpcAgent npc in _sentAway)
                SendAway(npc);
            _sentAway.Clear();
        }

        // ---------- Destinations ----------

        // An NPC that lost its spot (latecomer, or replaced by a group member) goes elsewhere.
        private void SendAway(NpcAgent npc)
        {
            if (npc.IsHolding)
                npc.ReleaseHold();
            else
                AssignNewDestination(npc);
        }

        private void AssignNewDestination(NpcAgent npc)
        {
            _zones.Release(npc);

            if (_groupSettings != null && Random.value < npc.Behaviour.Curiosity && TryVisitZone(npc))
                return;

            if (!_sampler.TryGetDestination(npc, out Vector3 destination))
            {
                npc.Wait(RetryDelay);
                return;
            }

            bool isLastLeg = _sampler.GetNextWaypoint(npc, destination, out Vector3 waypoint);
            npc.BeginWalk(destination, waypoint, isLastLeg);
        }

        private void AssignNextWaypoint(NpcAgent npc)
        {
            bool isLastLeg = _sampler.GetNextWaypoint(npc, npc.Destination, out Vector3 waypoint);
            npc.SetWaypoint(waypoint, isLastLeg);
        }

        // Standing at a table with others is a group, like walking together: same rules (personality allows it, Join Chance).
        private bool TryVisitZone(NpcAgent npc)
        {
            bool mayJoinOthers = npc.Behaviour.AllowsWalkingGroups && Random.value < _groupSettings.JoinChance;
            NpcInterestZone zone = _zones.PickZone(1, mayJoinOthers, false);
            if (zone == null || !_zones.TryClaim(npc, zone, _frameTime))
                return false;

            _zones.TryGetClaim(npc, out _, out Vector3 spot);
            bool isLastLeg = _sampler.GetNextWaypoint(npc, spot, out Vector3 waypoint);
            npc.BeginWalkToSpot(spot, waypoint, isLastLeg, zone.Center);
            return true;
        }
    }
}
