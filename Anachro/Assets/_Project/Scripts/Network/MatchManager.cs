using System;
using System.Collections.Generic;
using Anachronism.World;
using FishNet.Connection;
using FishNet.Managing.Timing;
using FishNet.Object;
using FishNet.Object.Synchronizing;
using FishNet.Transporting;
using UnityEngine;

namespace Anachronism.Network
{
    /// <summary>
    /// Objet réseau de scène (dans la map). Seul l'hôte décide : phases, rôles, chrono, victoire.
    /// Les SyncVar ne contiennent rien de secret : chaque rôle n'est envoyé qu'à son joueur (TargetRpc).
    /// Le tir (T06, NetworkShooting) et la pose (T07, NetworkPlacement) passent par ici pour la barre et la capture.
    /// </summary>
    public sealed class MatchManager : NetworkBehaviour
    {
        // Singleton autorisé par la règle de code 2.
        public static MatchManager Instance { get; private set; }

        [SerializeField] private MatchPresetTable _presets;

        // ---------- État public synchronisé ----------
        private readonly SyncVar<GamePhase> _phase = new SyncVar<GamePhase>();
        private readonly SyncVar<uint> _phaseEndTick = new SyncVar<uint>();   // 0 = pas de chrono
        // Dégradation calculée par chacun à partir d'un point de départ et d'une vitesse : synchroniser la valeur
        // à chaque tick enverrait un float à tous les joueurs à chaque tick (règles réseau 4 et 6).
        private readonly SyncVar<float> _degradationBase = new SyncVar<float>();      // 0..1 au tick de référence
        private readonly SyncVar<uint> _degradationBaseTick = new SyncVar<uint>();
        private readonly SyncVar<float> _degradationPerSecond = new SyncVar<float>(); // 0 = ne monte pas
        private readonly SyncVar<Winner> _winner = new SyncVar<Winner>();
        // Pause de debug (F7) : tick où le temps de la partie s'est arrêté, 0 = pas en pause. Rien de secret.
        private readonly SyncVar<uint> _pausedTick = new SyncVar<uint>();
        // Réglages de la prochaine partie, affichés au lobby (T09). La durée de la chasse n'y est pas : elle reste cachée.
        private readonly SyncVar<byte> _nextVillainCount = new SyncVar<byte>();
        private readonly SyncVar<byte> _nextObjectsPerVillain = new SyncVar<byte>();
        private readonly SyncVar<float> _nextScoutingDuration = new SyncVar<float>();
        private readonly SyncVar<float> _nextLastChanceDuration = new SyncVar<float>();

        // ---------- État serveur uniquement ----------
        private readonly Dictionary<NetworkConnection, PlayerRole> _roles = new Dictionary<NetworkConnection, PlayerRole>();
        // Méchants capturés (T06) ou déconnectés : ils restent dans _roles pour compter les méchants de la partie.
        private readonly HashSet<NetworkConnection> _neutralizedVillains = new HashSet<NetworkConnection>();
        // Adresse de chaque joueur de la partie, lue au lancement : à la déconnexion, le transport ne la donne plus.
        private readonly Dictionary<NetworkConnection, string> _addresses = new Dictionary<NetworkConnection, string>();
        // Joueurs partis en pleine partie, par adresse : ils retrouvent leur rôle s'ils reviennent avant la fin.
        private readonly Dictionary<string, AwayPlayer> _awayPlayers = new Dictionary<string, AwayPlayer>();
        // Objets posés par les fugitifs → poseur (indice T06-7). Côté serveur seulement : qui a posé quoi est un secret
        // (règle réseau 3). Par l'objet lui-même : une entrée d'un objet disparu ne peut pas être prise pour une nouvelle
        // pose au même endroit.
        private readonly Dictionary<NetworkObject, NetworkConnection> _placements = new Dictionary<NetworkObject, NetworkConnection>();
        // ObjectSpawner (Olivier) crée l'objet posé pile au pivot donné sans renvoyer l'instance : retrouvé par sa position.
        private const float PlacementMatchSqrDistance = 0.0001f;
        private readonly List<NetworkObject> _staleKeys = new List<NetworkObject>();
        private MatchSettings _settings;
        // Réglages de la prochaine partie (T09) : préréglage selon le nombre de joueurs tant que l'hôte n'y a pas touché.
        private MatchSettings _nextSettings;
        // Partie lancée seul (test d'un rôle) : un camp vide n'y fait gagner personne.
        private bool _isSoloMatch;
        private bool _isNextSettingsCustomized;
        // Fin de la chasse, gardée côté serveur : en SyncVar, les clients connaîtraient le timer caché (T18-7).
        private uint _searchingEndTick;
        // Objets posés encore en jeu (HUD et condition d'ouverture du portail, C07).
        private readonly SyncVar<int> _objectsRemaining = new SyncVar<int>();
        // Portail ouvert (tous les anachronismes détruits) : un seul fugitif libre qui entre = victoire des fugitifs.
        private bool _portalOpened;

        private readonly struct AwayPlayer
        {
            public readonly NetworkConnection Connection;
            public readonly PlayerRole Role;
            // Faux pour un méchant déjà capturé avant de partir : revenir ne le libère pas.
            public readonly bool WasActive;

            public AwayPlayer(NetworkConnection connection, PlayerRole role, bool wasActive)
            {
                Connection = connection;
                Role = role;
                WasActive = wasActive;
            }
        }

        public GamePhase Phase => _phase.Value;
        /// <summary>Manche en cours (repérage, chasse, dernière chance) : hors lobby et écran de fin.</summary>
        /// <summary>Portée du vocal de proximité (T10), lue par l'hôte pour relayer et par les clients pour l'atténuation.</summary>
        public float VoiceRange => _presets != null ? _presets.VoiceRange : MatchPresetTable.DefaultVoiceRange;

        public bool IsPlayingPhase => _phase.Value == GamePhase.Scouting || _phase.Value == GamePhase.Searching || _phase.Value == GamePhase.LastChance;
        /// <summary>Anachronismes posés et pas encore détruits : zéro déclenche le portail (C07).</summary>
        public int ObjectsRemaining => _objectsRemaining.Value;
        public float Degradation => IsSpawned ? ComputeDegradation(GameTick) : 0f;
        public Winner Winner => _winner.Value;
        /// <summary>Pause de debug (F7) : chrono, minuterie de la chasse et barre arrêtés, les joueurs jouent toujours.</summary>
        public bool IsDebugPaused => _pausedTick.Value != 0;

        // Tick du temps de la partie : figé pendant la pause de debug. Les cadences des joueurs (tir, pose) gardent
        // le vrai tick : ils continuent de jouer.
        private uint GameTick => _pausedTick.Value != 0 ? _pausedTick.Value : TimeManager.Tick;

        /// <summary>Réglages publics de la prochaine partie (lobby, T09). Chez l'hôte, GetNextSettingsServer donne tout.</summary>
        public byte NextVillainCount => _nextVillainCount.Value;
        public byte NextObjectsPerVillain => _nextObjectsPerVillain.Value;
        public float NextScoutingDuration => _nextScoutingDuration.Value;
        public float NextLastChanceDuration => _nextLastChanceDuration.Value;
        /// <summary>Réglages modifiables : au lobby et sur l'écran de fin, jamais pendant une manche (T09-4).</summary>
        public bool CanChangeSettings => _phase.Value == GamePhase.Lobby || _phase.Value == GamePhase.End;

        /// <summary>Rôle du joueur local, reçu par TargetRpc et jamais diffusé aux autres.</summary>
        public PlayerRole LocalRole { get; private set; }

        /// <summary>Temps restant de la phase, en ticks réseau (valable côté client comme serveur).</summary>
        public float RemainingTime
        {
            get
            {
                // TimeManager n'existe qu'une fois l'objet réseau initialisé (map ouverte hors partie, chargement).
                if (!IsSpawned)
                    return 0f;

                uint endTick = _phaseEndTick.Value;
                uint nowTick = GameTick;
                return endTick == 0 || endTick <= nowTick ? 0f : (float)TimeManager.TicksToTime(endTick - nowTick);
            }
        }

        public event Action<GamePhase> PhaseChanged;
        public event Action<PlayerRole> LocalRoleAssigned;
        /// <summary>Côté serveur : un joueur parti en pleine partie est revenu et a retrouvé son rôle.</summary>
        public event Action<NetworkConnection> PlayerRejoined;
        /// <summary>Chasseur : un objet vient d'être détruit, son poseur se dévoile en silhouette pendant ce temps (T06-7).</summary>
        public event Action<NetworkObject, float> PoserRevealed;
        /// <summary>
        /// Client : l'hôte refuse ce joueur (partie en cours, T11) juste avant de le déconnecter. Statique : le MatchManager
        /// disparaît avec la map, l'écran d'accueil (LobbyMenu, persistant) affiche la raison au retour.
        /// </summary>
        public static event Action<string> JoinRefused;
        /// <summary>Côté serveur : un fugitif vient d'être capturé (C06). Levé avant la fin de partie que sa capture peut déclencher.</summary>
        public event Action<NetworkConnection> VillainCaptured;
        /// <summary>Côté serveur : tous les anachronismes détruits, le portail doit apparaître (C07).</summary>
        public event Action PortalOpened;
        /// <summary>Client : le joueur local capturé reçoit ses coéquipiers fugitifs libres pour la caméra spectateur (C06-3).</summary>
        public event Action<NetworkObject[]> FreeTeammatesReceived;

        private void Awake()
        {
            Instance = this;
            _phase.OnChange += OnPhaseChange;
        }

        private void OnDestroy()
        {
            _phase.OnChange -= OnPhaseChange;

            if (Instance == this)
                Instance = null;
        }

        public override void OnStartServer()
        {
            base.OnStartServer();
            _isNextSettingsCustomized = false;
            ApplyPresetForPlayers();
            TimeManager.OnTick += OnServerTick;
            ServerManager.OnRemoteConnectionState += OnRemoteConnectionState;
            SceneManager.OnClientLoadedStartScenes += OnClientLoadedStartScenes;
        }

        public override void OnStopServer()
        {
            base.OnStopServer();
            TimeManager.OnTick -= OnServerTick;
            ServerManager.OnRemoteConnectionState -= OnRemoteConnectionState;
            SceneManager.OnClientLoadedStartScenes -= OnClientLoadedStartScenes;
        }

        public override void OnStopClient()
        {
            base.OnStopClient();
            LocalRole = PlayerRole.None;
        }

        [Server]
        public PlayerRole GetRoleServer(NetworkConnection connection) =>
            connection != null && _roles.TryGetValue(connection, out PlayerRole role) ? role : PlayerRole.None;

        /// <summary>Fugitif de la partie encore en jeu (ni capturé, ni parti) : seul lui peut poser (T07).</summary>
        [Server]
        public bool IsActiveVillainServer(NetworkConnection connection) =>
            GetRoleServer(connection) == PlayerRole.Villain && !_neutralizedVillains.Contains(connection);

        /// <summary>Fugitifs de la partie, capturés compris : la part de barre d'une pose en dépend (GameplayTuning.GetDisruption).</summary>
        [Server]
        public int CountVillainsServer()
        {
            int count = 0;
            foreach (PlayerRole role in _roles.Values)
            {
                if (role == PlayerRole.Villain)
                    count++;
            }

            return count;
        }

        /// <summary>Pose validée et spawnée (T07) : la barre monte, le compteur d'objets aussi, et la première pose du repérage lance la chasse.</summary>
        [Server]
        public void RegisterPlacement(float degradation)
        {
            if (!IsPlayingPhase)
                return;

            _objectsRemaining.Value++;
            AddDegradation(degradation);
            // La pose a pu remplir la barre : la partie est alors finie, pas de chasse à lancer.
            if (_phase.Value == GamePhase.Scouting)
                EnterSearching();
        }

        /// <summary>Tir validé (T06) : positif pour une erreur du chasseur, négatif pour un anachronisme détruit.</summary>
        [Server]
        public void RegisterShot(float degradation)
        {
            if (_phase.Value != GamePhase.Searching && _phase.Value != GamePhase.LastChance)
                return;

            AddDegradation(degradation);
        }

        /// <summary>Anachronisme détruit par un chasseur (C07). Si c'était le dernier, le portail s'ouvre.</summary>
        [Server]
        public void RegisterAnachronismDestroyed()
        {
            if (_phase.Value != GamePhase.Searching && _phase.Value != GamePhase.LastChance)
                return;

            _objectsRemaining.Value = Mathf.Max(0, _objectsRemaining.Value - 1);
            if (!_portalOpened && _objectsRemaining.Value <= 0)
                OpenPortal();
        }

        /// <summary>Fugitif non capturé qui entre dans le portail (C07) : victoire immédiate des fugitifs.</summary>
        [Server]
        public void NotifyEnteredPortal(NetworkConnection connection)
        {
            if (!_portalOpened || !IsPlayingPhase)
                return;

            if (GetRoleServer(connection) != PlayerRole.Villain || _neutralizedVillains.Contains(connection))
                return;

            EndMatch(Winner.Villains);
        }

        /// <summary>Fugitif touché par un chasseur (T06). Ignoré s'il est déjà capturé ou parti.</summary>
        [Server]
        public void CaptureVillain(NetworkConnection villain)
        {
            if (CanCaptureVillainServer(villain))
                Capture(villain);
        }

        /// <summary>Vrai si CaptureVillain capturerait ce joueur maintenant. Règle unique : le tir s'en sert aussi
        /// (NetworkShooting ne fait pas clignoter un fugitif qui va être capturé).</summary>
        [Server]
        public bool CanCaptureVillainServer(NetworkConnection villain) =>
            (_phase.Value == GamePhase.Searching || _phase.Value == GamePhase.LastChance) && IsActiveVillainServer(villain);

        /// <summary>Fugitif capturé pendant cette partie (C06), qu'il soit encore là ou revenu : il ne rejoue plus.</summary>
        [Server]
        public bool IsCapturedVillainServer(NetworkConnection connection) =>
            GetRoleServer(connection) == PlayerRole.Villain && _neutralizedVillains.Contains(connection);

        /// <summary>Partie de test : un joueur seul, sans minimum de joueurs, qui choisit son rôle. Même règle pour l'UI et le lancement.</summary>
        public static bool IsSoloTest(int activePlayerCount) => activePlayerCount == 1;

        [Server]
        public int CountActivePlayers()
        {
            int count = 0;
            foreach (NetworkConnection connection in ServerManager.Clients.Values)
            {
                if (connection.IsActive)
                    count++;
            }

            return count;
        }

        // ================= Déroulé de la partie =================

        /// <summary>
        /// Démarre avec le préréglage correspondant au nombre de joueurs connectés.
        /// Seul, c'est une partie de test : le minimum de joueurs ne s'applique pas et soloRole est son rôle.
        /// </summary>
        [Server]
        public MatchStartResult StartMatch(PlayerRole soloRole = PlayerRole.Guardian)
        {
            if (_presets == null)
            {
                Debug.LogError("[MatchManager] Aucun MatchPresetTable assigné dans la map.");
                return MatchStartResult.InvalidSettings;
            }

            return StartMatch(_nextSettings, soloRole);
        }

        [Server]
        public MatchSettings GetNextSettingsServer() => _nextSettings;

        /// <summary>
        /// Réglages choisis par l'hôte au lobby (T09-3). Refusés pendant une manche (T09-4) ou s'ils sont invalides.
        /// Les valeurs publiques partent aux joueurs (SyncVar) et dans les métadonnées du lobby Steam (T09-1).
        /// </summary>
        [Server]
        public bool TrySetNextSettings(MatchSettings settings, out string error)
        {
            if (!CanChangeSettings)
            {
                error = "partie en cours";
                return false;
            }

            if (!settings.IsValid(out error))
                return false;

            _isNextSettingsCustomized = true;
            SetNextSettings(settings);
            return true;
        }

        // Tant que l'hôte n'a rien changé, le préréglage suit le nombre de joueurs (T09-2).
        [Server]
        private void ApplyPresetForPlayers()
        {
            if (_isNextSettingsCustomized || _presets == null || !CanChangeSettings)
                return;

            SetNextSettings(_presets.GetFor(GetActivePlayers().Count));
        }

        [Server]
        private void SetNextSettings(MatchSettings settings)
        {
            _nextSettings = settings;
            _nextVillainCount.Value = settings.VillainCount;
            _nextObjectsPerVillain.Value = settings.ObjectsPerVillain;
            _nextScoutingDuration.Value = settings.ScoutingDuration;
            _nextLastChanceDuration.Value = settings.LastChanceDuration;

            SteamLobby lobby = NetworkManager.GetComponent<SteamLobby>();
            if (lobby == null)
                return;

            lobby.SetLobbyData("map", gameObject.scene.name);
            lobby.SetLobbyData("villains", settings.VillainCount.ToString());
            lobby.SetLobbyData("objects", settings.ObjectsPerVillain.ToString());
            lobby.SetLobbyData("scouting", Mathf.RoundToInt(settings.ScoutingDuration).ToString());
            lobby.SetLobbyData("lastChance", Mathf.RoundToInt(settings.LastChanceDuration).ToString());
        }

        [Server]
        public MatchStartResult StartMatch(MatchSettings settings, PlayerRole soloRole = PlayerRole.Guardian)
        {
            if (_phase.Value != GamePhase.Lobby && _phase.Value != GamePhase.End)
                return MatchStartResult.WrongPhase;

            string error = "aucun MatchPresetTable";
            if (_presets == null || !settings.IsValid(out error))
            {
                Debug.LogError($"[MatchManager] Réglages invalides : {error}.");
                return MatchStartResult.InvalidSettings;
            }

            List<NetworkConnection> players = GetActivePlayers();
            bool isSolo = IsSoloTest(players.Count);
            _isSoloMatch = isSolo;
            if (players.Count < _presets.MinPlayers && !isSolo)
                return MatchStartResult.NotEnoughPlayers;

            foreach (NetworkConnection player in players)
            {
                if (!player.LoadedStartScenes(true))
                    return MatchStartResult.PlayersLoading;
            }

            Shuffle(players);
            _settings = settings;
            if (TryGetComponent(out LiveTuning liveTuning))
                liveTuning.ApplyMatchReloadsServer(settings);
            _roles.Clear();
            _neutralizedVillains.Clear();
            _addresses.Clear();
            _placements.Clear();
            _awayPlayers.Clear();

            // Seul : pas d'adversaire, la partie ne se gagne que par la dégradation. Sert à tester un rôle.
            // Sinon au moins un gentil : la partie serait gagnée d'avance par les méchants.
            int villainCount = isSolo
                ? (soloRole == PlayerRole.Villain ? 1 : 0)
                : Mathf.Clamp(settings.VillainCount, 1, players.Count - 1);
            for (int i = 0; i < players.Count; i++)
            {
                PlayerRole role = i < villainCount ? PlayerRole.Villain : PlayerRole.Guardian;
                _roles[players[i]] = role;
                _addresses[players[i]] = players[i].GetAddress();
                TargetAssignRole(players[i], role);
            }

            // Nouvelle partie : fin de la pause de debug (F7), PNJ compris, avant le passage au repérage.
            DebugPause.Resume();
            _degradationBase.Value = 0f;
            _degradationBaseTick.Value = GameTick;
            _degradationPerSecond.Value = 0f;
            _searchingEndTick = 0;
            _objectsRemaining.Value = 0;
            _portalOpened = false;
            _winner.Value = Winner.None;
            EnterScouting();

            return MatchStartResult.Started;
        }

        [TargetRpc]
        private void TargetAssignRole(NetworkConnection connection, PlayerRole role)
        {
            LocalRole = role;
            LocalRoleAssigned?.Invoke(role);
        }

        [Server]
        private void SetPhase(GamePhase phase, float duration)
        {
            _phase.Value = phase;

            // La barre ne monte seule qu'en dernière chance : de sa valeur actuelle à 100 % pendant la durée du chrono.
            float degradationRate = phase == GamePhase.LastChance
                ? LastChanceRate(ComputeDegradation(GameTick), _settings.LastChanceDuration, (float)TimeManager.TickDelta)
                : 0f;
            if (!Mathf.Approximately(degradationRate, _degradationPerSecond.Value))
                SetDegradationRate(degradationRate);

            _phaseEndTick.Value = duration > 0f
                ? GameTick + TimeManager.TimeToTicks(duration, TickRounding.RoundUp)
                : 0;

            // Réévalue les conditions d'observation (T05 : fugitifs et objets cachés aux chasseurs pendant le repérage).
            ServerManager.Objects.RebuildObservers();
        }

        private void OnServerTick()
        {
            GamePhase phase = _phase.Value;
            if (phase == GamePhase.Lobby || phase == GamePhase.End)
                return;

            if (_degradationPerSecond.Value > 0f && ComputeDegradation(GameTick) >= 1f)
            {
                EndMatch(Winner.Villains);
                return;
            }

            // Pendant la chasse, _phaseEndTick vaut 0 (chrono caché) : son échéance est testée à part.
            if (phase == GamePhase.Searching && GameTick >= _searchingEndTick)
            {
                if (!TryEndForEmptyCamp())
                    SetPhase(GamePhase.LastChance, _settings.LastChanceDuration);
                return;
            }

            if (_phaseEndTick.Value == 0 || GameTick < _phaseEndTick.Value)
                return;

            // Personne n'a posé avant la fin du chrono : la chasse commence quand même.
            // TODO (Théo) : placer automatiquement les objets que les fugitifs n'ont pas posés à temps (C09).
            if (phase == GamePhase.Scouting)
                EnterSearching();
            // Filet de sécurité : la barre est recalée sur le chrono, mais un arrondi de tick peut la laisser juste sous 100 %.
            else if (phase == GamePhase.LastChance)
                EndMatch(Winner.Villains);
        }

        /// <summary>Seule entrée dans le repérage. Il se termine à la première pose (RegisterPlacement) ou à la fin du chrono.</summary>
        [Server]
        private void EnterScouting()
        {
            SetPhase(GamePhase.Scouting, _settings.ScoutingDuration);
        }

        /// <summary>Seule entrée dans la chasse : son timer reste côté serveur, aucun chrono n'est envoyé aux clients.</summary>
        [Server]
        private void EnterSearching()
        {
            _searchingEndTick = GameTick + TimeManager.TimeToTicks(_settings.SearchingDuration, TickRounding.RoundUp);
            SetPhase(GamePhase.Searching, 0f);
        }

        /// <summary>Ajoute (ou retire si négatif) une part de barre : pose, destruction, tir sur un innocent. La montée continue repart de la nouvelle valeur.</summary>
        [Server]
        private void AddDegradation(float amount)
        {
            // En jeu seulement : hors manche, elle modifierait l'état de la partie suivante.
            // Le repérage est inclus pour les poses ; elles ne peuvent pas remplir la barre avant la chasse (20 % max et délai entre deux poses).
            if (_phase.Value != GamePhase.Scouting && _phase.Value != GamePhase.Searching && _phase.Value != GamePhase.LastChance)
                return;

            uint now = GameTick;
            _degradationBase.Value = Mathf.Clamp01(ComputeDegradation(now) + amount);
            _degradationBaseTick.Value = now;

            // La barre doit rester calée sur le chrono : après un ajout ou un retrait, elle repart pour finir pile à 0:00.
            if (_phase.Value == GamePhase.LastChance)
                SetDegradationRate(LastChanceRate(_degradationBase.Value, RemainingTime, (float)TimeManager.TickDelta));

            if (_degradationBase.Value >= 1f)
                EndMatch(Winner.Villains);
        }

        [Server]
        private void SetDegradationRate(float perSecond)
        {
            uint now = GameTick;
            _degradationBase.Value = ComputeDegradation(now);
            _degradationBaseTick.Value = now;
            _degradationPerSecond.Value = perSecond;
        }

        /// <summary>Vitesse pour aller de la valeur actuelle à 100 % pile à la fin du chrono. Même calcul à l'entrée en dernière chance et après chaque ajout.</summary>
        // minTime évite la division par zéro si l'ajout arrive pendant le dernier tick.
        private static float LastChanceRate(float degradation, float remainingTime, float minTime) =>
            (1f - degradation) / Mathf.Max(remainingTime, minTime);

        private float ComputeDegradation(uint tick)
        {
            float degradation = _degradationBase.Value;
            uint baseTick = _degradationBaseTick.Value;

            if (_degradationPerSecond.Value > 0f && tick > baseTick)
                degradation += (float)TimeManager.TicksToTime(tick - baseTick) * _degradationPerSecond.Value;

            return Mathf.Min(1f, degradation);
        }

        [Server]
        private void EndMatch(Winner winner)
        {
            if (_phase.Value == GamePhase.End)
                return;

            _winner.Value = winner;
            SetPhase(GamePhase.End, 0f);
        }

        [Server]
        private void OpenPortal()
        {
            _portalOpened = true;
            PortalOpened?.Invoke();
        }

        // ================= Triches de test (panel F5) =================
        // Refusées hors builds de dev (Debug.isDebugBuild : éditeur et « Development Build »), même appelées par un mod.

        /// <summary>Passe à la phase suivante : repérage → chasse → dernière chance → victoire des fugitifs.</summary>
        [Server]
        public void DebugSkipPhase()
        {
            if (!Debug.isDebugBuild)
                return;

            switch (_phase.Value)
            {
                case GamePhase.Scouting: EnterSearching(); break;
                case GamePhase.Searching: SetPhase(GamePhase.LastChance, _settings.LastChanceDuration); break;
                case GamePhase.LastChance: EndMatch(Winner.Villains); break;
            }
        }

        /// <summary>Ajoute (ou retire) une part de barre, comme une pose ou un tir.</summary>
        [Server]
        public void DebugAddDegradation(float amount)
        {
            if (Debug.isDebugBuild)
                AddDegradation(amount);
        }

        /// <summary>Capture tous les fugitifs encore en jeu : victoire des chasseurs.</summary>
        [Server]
        public void DebugCaptureAllVillains()
        {
            if (!Debug.isDebugBuild)
                return;

            var villains = new List<NetworkConnection>();
            foreach (KeyValuePair<NetworkConnection, PlayerRole> pair in _roles)
            {
                if (pair.Value == PlayerRole.Villain && !_neutralizedVillains.Contains(pair.Key))
                    villains.Add(pair.Key);
            }

            foreach (NetworkConnection villain in villains)
                Capture(villain);
        }

        [Server]
        public void DebugEndMatch(Winner winner)
        {
            if (Debug.isDebugBuild)
                EndMatch(winner);
        }

        /// <summary>Force l'ouverture du portail, même s'il reste des objets.</summary>
        [Server]
        public void DebugOpenPortal()
        {
            if (Debug.isDebugBuild && !_portalOpened && IsPlayingPhase)
                OpenPortal();
        }

        /// <summary>
        /// Met en pause (ou relance) le temps de la partie, pour tout le monde. À la reprise, toutes les échéances
        /// (chrono, minuterie cachée de la chasse, départ de la barre) sont décalées de la durée de la pause.
        /// </summary>
        [Server]
        public void DebugSetPaused(bool isPaused)
        {
            if (!Debug.isDebugBuild || isPaused == IsDebugPaused)
                return;

            uint now = TimeManager.Tick;
            if (isPaused)
            {
                // 0 veut dire « pas en pause ».
                _pausedTick.Value = Math.Max(1u, now);
                return;
            }

            uint pausedFor = now > _pausedTick.Value ? now - _pausedTick.Value : 0;
            if (_phaseEndTick.Value != 0)
                _phaseEndTick.Value += pausedFor;
            if (_searchingEndTick != 0)
                _searchingEndTick += pausedFor;
            _degradationBaseTick.Value += pausedFor;
            _pausedTick.Value = 0;
        }

        /// <summary>Rôles de la partie, pour le panel F5 de l'hôte (jamais envoyé aux clients).</summary>
        [Server]
        public IEnumerable<KeyValuePair<NetworkConnection, PlayerRole>> DebugRolesServer() => _roles;

        [Server]
        public bool DebugIsNeutralizedServer(NetworkConnection connection) => _neutralizedVillains.Contains(connection);

        // ================= Méchants neutralisés =================

        // Statue figée avant la neutralisation : capturer le dernier fugitif termine la partie, et la fin libère tout le monde.
        [Server]
        private void Capture(NetworkConnection villain)
        {
            VillainCaptured?.Invoke(villain);
            NeutralizeVillain(villain);
            // La partie peut avoir fini si c'était le dernier fugitif.
            if (_phase.Value != GamePhase.End)
                SendFreeTeammatesToCaptured();
        }

        /// <summary>Envoie à chaque fugitif capturé la liste de ses coéquipiers encore libres (caméra spectateur, C06-3).</summary>
        [Server]
        private void SendFreeTeammatesToCaptured()
        {
            List<NetworkObject> freeAvatars = new List<NetworkObject>();
            foreach (KeyValuePair<NetworkConnection, PlayerRole> kv in _roles)
            {
                if (kv.Value == PlayerRole.Villain && !_neutralizedVillains.Contains(kv.Key) && kv.Key.IsActive)
                {
                    foreach (NetworkObject owned in kv.Key.Objects)
                    {
                        if (owned.GetComponentInChildren<PlayerNetworkSetup>(true) != null)
                        {
                            freeAvatars.Add(owned);
                            break;
                        }
                    }
                }
            }

            NetworkObject[] array = freeAvatars.ToArray();
            foreach (NetworkConnection captured in _neutralizedVillains)
            {
                if (captured.IsActive && GetRoleServer(captured) == PlayerRole.Villain)
                    TargetSendFreeTeammates(captured, array);
            }
        }

        [TargetRpc]
        private void TargetSendFreeTeammates(NetworkConnection connection, NetworkObject[] teammates)
        {
            FreeTeammatesReceived?.Invoke(teammates);
        }

        /// <summary>Capture (T06) ou déconnexion. Les gentils gagnent quand tous les méchants sont neutralisés.</summary>
        [Server]
        private void NeutralizeVillain(NetworkConnection villain)
        {
            if (!_neutralizedVillains.Add(villain))
                return;

            int villainCount = 0;
            foreach (PlayerRole role in _roles.Values)
            {
                if (role == PlayerRole.Villain)
                    villainCount++;
            }

            if (_neutralizedVillains.Count >= villainCount)
                EndMatch(Winner.Guardians);
        }

        private void OnRemoteConnectionState(NetworkConnection connection, RemoteConnectionStateArgs args)
        {
            ApplyPresetForPlayers();

            if (args.ConnectionState != RemoteConnectionState.Stopped || !_roles.TryGetValue(connection, out PlayerRole role))
                return;

            if (_phase.Value == GamePhase.Lobby || _phase.Value == GamePhase.End)
            {
                _roles.Remove(connection);
                _addresses.Remove(connection);
                return;
            }

            // Gardé pour son retour : sans adresse (transport qui n'en donne pas), il ne pourra pas être reconnu.
            // Tugboat (partie locale) donne la même adresse à toutes les instances du PC : le premier qui revient prend le rôle.
            bool canReturn = _addresses.Remove(connection, out string address) && !string.IsNullOrEmpty(address);
            if (canReturn)
                _awayPlayers[address] = new AwayPlayer(connection, role, !_neutralizedVillains.Contains(connection));

            // Règle de déconnexion (T18-6) :
            // - dernière chance : s'il était le dernier de son camp encore en jeu, l'autre camp gagne ;
            // - sinon, s'il peut revenir, son départ ne fait gagner personne : il garde son rôle (OnClientLoadedStartScenes).
            // Un joueur qui plante n'est vu parti qu'après le délai d'expiration du ServerManager.
            if (_phase.Value == GamePhase.LastChance && !HasOtherPlayerInPlay(role, connection))
            {
                EndMatch(role == PlayerRole.Villain ? Winner.Guardians : Winner.Villains);
                return;
            }

            if (canReturn)
                return;

            // Ne pourra pas revenir : départ définitif. Un méchant qui quitte est neutralisé (quitter ne fait pas durer la
            // partie), un chasseur ne fait perdre que s'il était le dernier.
            if (role == PlayerRole.Villain)
            {
                NeutralizeVillain(connection);
                return;
            }

            _roles.Remove(connection);
            if (!_roles.ContainsValue(PlayerRole.Guardian))
                EndMatch(Winner.Villains);
        }

        /// <summary>
        /// Hôte, juste après une pose validée (NetworkPlacement) : retient qui a posé l'objet créé à ce pivot.
        /// Seulement à la pose (rare) : on y parcourt les objets réseau pour retrouver celui qui vient d'apparaître.
        /// </summary>
        [Server]
        public void RegisterPlacementServer(Vector3 pivot, NetworkConnection placer)
        {
            // Entrées d'objets disparus autrement que par un tir : retirées au passage.
            _staleKeys.Clear();
            foreach (NetworkObject placed in _placements.Keys)
            {
                if (placed == null || !placed.IsSpawned)
                    _staleKeys.Add(placed);
            }
            foreach (NetworkObject stale in _staleKeys)
                _placements.Remove(stale);

            foreach (NetworkObject spawned in ServerManager.Objects.Spawned.Values)
            {
                if (!_placements.ContainsKey(spawned) && spawned.GetComponent<WorldObject>() != null
                    && (spawned.transform.position - pivot).sqrMagnitude < PlacementMatchSqrDistance)
                {
                    _placements[spawned] = placer;
                    return;
                }
            }

            Debug.LogWarning("[MatchManager] Objet posé introuvable au pivot : pas d'indice possible pour lui (T06-7).", this);
        }

        /// <summary>
        /// Hôte, quand un chasseur détruit un objet posé (NetworkShooting) : son poseur se dévoile en silhouette chez
        /// les chasseurs seulement (T06-7). Rien si le poseur est parti, capturé ou sans avatar, ou si l'objet vient de la map.
        /// </summary>
        [Server]
        public void RevealPoserServer(NetworkObject destroyed)
        {
            if (destroyed == null || !_placements.Remove(destroyed, out NetworkConnection placer))
                return;

            if (placer == null || !placer.IsActive || !IsActiveVillainServer(placer) || _presets == null)
                return;

            NetworkObject avatar = null;
            foreach (NetworkObject owned in placer.Objects)
            {
                if (owned.GetComponentInChildren<PlayerNetworkSetup>(true) != null)
                {
                    avatar = owned;
                    break;
                }
            }

            if (avatar == null)
                return;

            foreach (NetworkConnection connection in ServerManager.Clients.Values)
            {
                if (connection.IsActive && GetRoleServer(connection) == PlayerRole.Guardian)
                    TargetRevealPoser(connection, avatar, _presets.PoserRevealSeconds);
            }
        }

        [TargetRpc]
        private void TargetRevealPoser(NetworkConnection hunter, NetworkObject poser, float seconds)
        {
            if (poser == null)
                return;

            PoserSilhouette.Show(poser, seconds);
            PoserRevealed?.Invoke(poser, seconds);
        }

        // Joueur arrivé en pleine manche (T11) : prévenu, puis déconnecté une fois le message parti (Disconnect(false)).
        [Server]
        private void RefuseLateJoin(NetworkConnection connection)
        {
            TargetJoinRefused(connection, "Une partie est en cours : attends qu'elle se termine pour la rejoindre.");
            connection.Disconnect(false);
        }

        [TargetRpc]
        private void TargetJoinRefused(NetworkConnection connection, string reason) => JoinRefused?.Invoke(reason);

        // Encore en jeu dans ce camp, sans compter le joueur qui vient de partir : connecté, et pour un méchant pas neutralisé.
        // Un joueur parti garde son entrée dans _roles le temps de revenir : sa connexion n'est plus active.
        private bool HasOtherPlayerInPlay(PlayerRole role, NetworkConnection leaving)
        {
            foreach (KeyValuePair<NetworkConnection, PlayerRole> entry in _roles)
            {
                if (entry.Key != leaving && entry.Value == role && entry.Key.IsActive
                    && !(role == PlayerRole.Villain && _neutralizedVillains.Contains(entry.Key)))
                    return true;
            }

            return false;
        }

        // Entrée en dernière chance avec un camp entièrement parti pendant la chasse (T18-6) : l'autre camp gagne.
        [Server]
        private bool TryEndForEmptyCamp()
        {
            // Test en solo : un seul camp par construction, la partie ne se gagne que par la dégradation.
            if (_isSoloMatch)
                return false;

            if (!HasOtherPlayerInPlay(PlayerRole.Villain, null))
            {
                EndMatch(Winner.Guardians);
                return true;
            }

            if (!HasOtherPlayerInPlay(PlayerRole.Guardian, null))
            {
                EndMatch(Winner.Villains);
                return true;
            }

            return false;
        }

        // Après le chargement de la map par le client : son avatar peut apparaître tout de suite.
        private void OnClientLoadedStartScenes(NetworkConnection connection, bool asServer)
        {
            if (!asServer || _phase.Value == GamePhase.Lobby || _phase.Value == GamePhase.End)
                return;

            // Adresse donnée par le transport (SteamID avec Steam), jamais par le client : il ne peut pas prendre le rôle d'un autre.
            string address = connection.GetAddress();
            if (string.IsNullOrEmpty(address) || !_awayPlayers.Remove(address, out AwayPlayer away))
            {
                // Ni joueur de la manche qui revient, ni place libre : il resterait là sans rôle ni avatar.
                RefuseLateJoin(connection);
                return;
            }

            // La nouvelle connexion remplace l'ancienne partout, pour que le décompte des méchants reste juste.
            _roles.Remove(away.Connection);
            bool wasNeutralized = _neutralizedVillains.Remove(away.Connection);
            _roles[connection] = away.Role;
            _addresses[connection] = address;
            if (wasNeutralized && !away.WasActive)
                _neutralizedVillains.Add(connection);

            TargetAssignRole(connection, away.Role);
            PlayerRejoined?.Invoke(connection);
        }

        private void OnPhaseChange(GamePhase previous, GamePhase next, bool asServer)
        {
            // Sur l'hôte, OnChange passe côté serveur puis côté client : on ne lève l'event qu'une fois.
            if (asServer && IsClientInitialized)
                return;

            PhaseChanged?.Invoke(next);
        }

        private List<NetworkConnection> GetActivePlayers()
        {
            List<NetworkConnection> players = new List<NetworkConnection>();
            foreach (NetworkConnection connection in ServerManager.Clients.Values)
            {
                if (connection.IsActive)
                    players.Add(connection);
            }

            return players;
        }

        private static void Shuffle(List<NetworkConnection> players)
        {
            for (int i = players.Count - 1; i > 0; i--)
            {
                int j = UnityEngine.Random.Range(0, i + 1);
                (players[i], players[j]) = (players[j], players[i]);
            }
        }
    }
}
