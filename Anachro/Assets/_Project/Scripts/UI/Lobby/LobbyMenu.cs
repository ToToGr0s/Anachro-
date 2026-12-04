using Anachronism.Network;
using FishNet;
using FishNet.Managing;
using System.Collections.Generic;
using FishNet.Transporting;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;
using UnityEngine.SceneManagement;
using UnitySceneManager = UnityEngine.SceneManagement.SceneManager;

namespace Anachronism.UI
{
    /// <summary>
    /// Lobby : créer une partie, rejoindre avec un code, lancer, quitter le jeu.
    /// Caché sur l'écran titre et le menu principal d'Hanaé, pendant la partie (son écran de jeu) et à la fin (son écran de fin).
    /// Passe par SteamLobby et MatchManager, ne modifie jamais l'état réseau lui-même (règle de code 5).
    /// </summary>
    // TODO (Olivier) : version provisoire posée par Théo pour tester le code de partie, à reprendre (UXML/USS).
    [RequireComponent(typeof(UIDocument))]
    public sealed class LobbyMenu : MonoBehaviour
    {
        private enum MenuScreen
        {
            Hidden,
            Home,
            Connecting,
            Lobby
        }

        // « commencer » du menu principal d'Hanaé charge cette scène : l'accueil du lobby n'apparaît que là.
        [SerializeField] private string _homeSceneName = "Lobby";

        private UIDocument _document;
        private NetworkManager _networkManager;
        private SteamLobby _steamLobby;
        private LocalSession _localSession;
        private MapSelection _maps;

        private VisualElement _homePanel;
        private VisualElement _connectingPanel;
        private VisualElement _lobbyPanel;
        private TextField _codeField;
        private Button _createButton;
        private Button _joinButton;
        private Button _startButton;
        private Button _copyButton;
        private Button _leaveButton;
        private Button _cancelButton;
        private Button _quitButton;
        private Button _optionsButton;
        private VisualElement _settingsMenu;
        private Button _settingsCloseButton;
        private SettingsMenuController _settingsController;
        private Button _localHostButton;
        private Button _localJoinButton;
        private Button _soloRoleButton;
        private Label _steamWarning;
        private Label _lobbyCode;
        private Label _playerCount;
        private Label _resultLabel;
        private Label _waitingLabel;
        private Label _statusLabel;
        private DropdownField _mapField;
        private VisualElement _settingsPanel;
        private IntegerField _villainsField;
        private IntegerField _objectsField;
        private IntegerField _scoutingField;
        private IntegerField _searchingField;
        private IntegerField _lastChanceField;
        private IntegerField _reloadSmallField;
        private IntegerField _reloadMediumField;
        private IntegerField _reloadLargeField;
        private Label _settingsSummary;

        // Mis à jour au changement de scène : lire Scene.name dans Update allouerait une chaîne à chaque frame.
        private bool _isHomeScene;
        private MenuScreen _currentScreen = (MenuScreen)(-1);
        // Dernières valeurs affichées : on ne reconstruit les textes que quand elles changent (pas d'allocation par frame).
        private int _shownPlayers = -1;
        // Réglages affichés aux joueurs (non-hôte) : texte reconstruit seulement quand ils changent.
        private (byte, byte, float, float) _shownSettings;
        // Champs de l'hôte remplis : l'écran du lobby s'ouvre souvent avant que le MatchManager de la carte soit prêt,
        // on les remplit dès qu'il l'est. Tant qu'ils sont vides, une modification enverrait des 0.
        private bool _hasHostSettings;
        // Connexion arrivée jusqu'au bout : à l'arrêt, la partie s'est arrêtée (hôte parti) plutôt que jamais établie.
        private bool _wasConnected;
        private string _refusalReason;
        private const string DisconnectedMessage = "La partie s'est arrêtée : l'hôte est parti ou la connexion a été perdue.";
        // Rôle d'une partie de test en solo, choisi par l'hôte seul dans le lobby.
        private PlayerRole _soloRole = PlayerRole.Guardian;

        private void Awake()
        {
            // Le menu vit dans Boot et doit survivre au chargement du menu puis de la map.
            DontDestroyOnLoad(gameObject);
            _document = GetComponent<UIDocument>();
        }

        private void OnEnable()
        {
            // UIDocument reconstruit son arbre à chaque activation : on rebranche tout ici.
            VisualElement root = _document.rootVisualElement;
            _homePanel = root.Q<VisualElement>("home-panel");
            _connectingPanel = root.Q<VisualElement>("connecting-panel");
            _lobbyPanel = root.Q<VisualElement>("lobby-panel");
            _codeField = root.Q<TextField>("code-field");
            _createButton = root.Q<Button>("create-button");
            _joinButton = root.Q<Button>("join-button");
            _startButton = root.Q<Button>("start-button");
            _steamWarning = root.Q<Label>("steam-warning");
            _lobbyCode = root.Q<Label>("lobby-code");
            _playerCount = root.Q<Label>("player-count");
            _resultLabel = root.Q<Label>("result-label");
            _waitingLabel = root.Q<Label>("waiting-label");
            _statusLabel = root.Q<Label>("status-label");
            _mapField = root.Q<DropdownField>("map-field");
            _settingsPanel = root.Q<VisualElement>("settings-panel");
            _villainsField = root.Q<IntegerField>("villains-field");
            _objectsField = root.Q<IntegerField>("objects-field");
            _scoutingField = root.Q<IntegerField>("scouting-field");
            _searchingField = root.Q<IntegerField>("searching-field");
            _lastChanceField = root.Q<IntegerField>("last-chance-field");
            _reloadSmallField = root.Q<IntegerField>("reload-small-field");
            _reloadMediumField = root.Q<IntegerField>("reload-medium-field");
            _reloadLargeField = root.Q<IntegerField>("reload-large-field");
            _settingsSummary = root.Q<Label>("settings-summary");
            _mapField.RegisterValueChangedCallback(OnMapChanged);
            foreach (IntegerField field in SettingFields())
                field.RegisterCallback<FocusOutEvent>(OnSettingEdited);

            _createButton.clicked += OnCreateClicked;
            _joinButton.clicked += OnJoinClicked;
            _startButton.clicked += OnStartClicked;
            _copyButton = root.Q<Button>("copy-button");
            _leaveButton = root.Q<Button>("leave-button");
            _cancelButton = root.Q<Button>("cancel-button");
            _quitButton = root.Q<Button>("quit-button");
            _optionsButton = root.Q<Button>("options-button");
            _settingsMenu = root.Q<VisualElement>("settings-menu");
            _settingsCloseButton = _settingsMenu.Q<Button>("closeButton");
            _settingsController = new SettingsMenuController(_settingsMenu);
            _localHostButton = root.Q<Button>("local-host-button");
            _localJoinButton = root.Q<Button>("local-join-button");
            _soloRoleButton = root.Q<Button>("solo-role-button");

            _copyButton.clicked += OnCopyClicked;
            _leaveButton.clicked += OnLeaveClicked;
            _cancelButton.clicked += OnLeaveClicked;
            _quitButton.clicked += OnQuitClicked;
            _optionsButton.clicked += OnOptionsClicked;
            _settingsCloseButton.clicked += OnSettingsCloseClicked;
            _localHostButton.clicked += OnLocalHostClicked;
            _localJoinButton.clicked += OnLocalJoinClicked;
            _soloRoleButton.clicked += OnSoloRoleClicked;
            _codeField.RegisterCallback<KeyDownEvent>(OnCodeFieldKeyDown);

            _currentScreen = (MenuScreen)(-1);
        }

        private void OnDisable()
        {
            // Mêmes références qu'à l'abonnement : l'arbre a pu être reconstruit entre-temps.
            _createButton.clicked -= OnCreateClicked;
            _joinButton.clicked -= OnJoinClicked;
            _startButton.clicked -= OnStartClicked;
            _copyButton.clicked -= OnCopyClicked;
            _leaveButton.clicked -= OnLeaveClicked;
            _cancelButton.clicked -= OnLeaveClicked;
            _quitButton.clicked -= OnQuitClicked;
            _optionsButton.clicked -= OnOptionsClicked;
            _settingsCloseButton.clicked -= OnSettingsCloseClicked;
            _settingsController.Dispose();
            _localHostButton.clicked -= OnLocalHostClicked;
            _localJoinButton.clicked -= OnLocalJoinClicked;
            _soloRoleButton.clicked -= OnSoloRoleClicked;
            _codeField.UnregisterCallback<KeyDownEvent>(OnCodeFieldKeyDown);
            _mapField.UnregisterValueChangedCallback(OnMapChanged);
            foreach (IntegerField field in SettingFields())
                field.UnregisterCallback<FocusOutEvent>(OnSettingEdited);
        }

        private IEnumerable<IntegerField> SettingFields()
        {
            yield return _villainsField;
            yield return _objectsField;
            yield return _scoutingField;
            yield return _searchingField;
            yield return _lastChanceField;
            yield return _reloadSmallField;
            yield return _reloadMediumField;
            yield return _reloadLargeField;
        }

        private void Start()
        {
            // Un nom de scène renommé casserait « commencer » sans erreur visible.
            if (!Application.CanStreamedLevelBeLoaded(_homeSceneName))
                Debug.LogError($"[LobbyMenu] Scène « {_homeSceneName} » absente des Build Settings.", this);

            UnitySceneManager.activeSceneChanged += OnActiveSceneChanged;
            OnActiveSceneChanged(default, UnitySceneManager.GetActiveScene());

            _networkManager = InstanceFinder.NetworkManager;
            if (_networkManager == null)
            {
                Debug.LogError("[LobbyMenu] Pas de NetworkManager : lancer le jeu depuis Boot.");
                enabled = false;
                return;
            }

            _steamLobby = _networkManager.GetComponent<SteamLobby>();
            _localSession = _networkManager.GetComponent<LocalSession>();
            _maps = _networkManager.GetComponent<MapSelection>();
            SetVisible(_mapField, _maps != null && _maps.Names.Count > 1);
            if (_maps != null)
            {
                _mapField.choices = new List<string>(_maps.Names);
                if (_maps.SelectedIndex >= 0)
                    _mapField.SetValueWithoutNotify(_maps.Names[_maps.SelectedIndex]);
            }
            // Boot sans transport local (base réseau pas reconstruite) : on cache les boutons au lieu de planter.
            SetVisible(_localHostButton, _localSession != null);
            SetVisible(_localJoinButton, _localSession != null);
            _steamLobby.Failed += OnLobbyFailed;
            _steamLobby.LobbyChanged += OnLobbyChanged;
            _networkManager.ClientManager.OnClientConnectionState += OnClientConnectionState;
            MatchManager.JoinRefused += OnJoinRefused;
        }

        private void OnDestroy()
        {
            UnitySceneManager.activeSceneChanged -= OnActiveSceneChanged;
            if (_steamLobby != null)
            {
                _steamLobby.Failed -= OnLobbyFailed;
                _steamLobby.LobbyChanged -= OnLobbyChanged;
            }

            if (_networkManager != null)
                _networkManager.ClientManager.OnClientConnectionState -= OnClientConnectionState;
            MatchManager.JoinRefused -= OnJoinRefused;
        }

        private void Update()
        {
            MenuScreen screen = GetScreen();
            if (screen != _currentScreen)
                ShowScreen(screen);

            // Textes qui bougent en continu (joueurs, chrono) : mis à jour seulement sur l'écran visible.
            if (screen == MenuScreen.Home)
                RefreshHome();
            else if (screen == MenuScreen.Lobby)
                RefreshLobby();

            // Échap dans les options : retour à l'écran d'avant, sauf s'il annule la saisie d'une touche.
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame && _settingsMenu.style.display == DisplayStyle.Flex
                && !_settingsController.IsCapturingKeys)
                OnSettingsCloseClicked();
        }

        private MenuScreen GetScreen()
        {
            if (_networkManager.IsClientStarted)
            {
                // En partie, l'écran de jeu d'Hanaé ; à la fin, son écran de fin (avec « Rejouer ») pour qui a joué.
                MatchManager match = MatchManager.Instance;
                bool isPlaying = match != null && match.Phase != GamePhase.Lobby && match.Phase != GamePhase.End;
                bool isEndScreen = match != null && match.Phase == GamePhase.End && match.LocalRole != PlayerRole.None;
                return isPlaying || isEndScreen ? MenuScreen.Hidden : MenuScreen.Lobby;
            }

            bool isConnecting = _steamLobby.IsBusy || _networkManager.ClientManager.Started;
            if (isConnecting)
                return MenuScreen.Connecting;
            return _isHomeScene ? MenuScreen.Home : MenuScreen.Hidden;
        }

        private void ShowScreen(MenuScreen screen)
        {
            _currentScreen = screen;
            _shownPlayers = -1;
            SetVisible(_homePanel, screen == MenuScreen.Home);
            SetVisible(_connectingPanel, screen == MenuScreen.Connecting);
            SetVisible(_lobbyPanel, screen == MenuScreen.Lobby);
            SetVisible(_settingsMenu, false);
            // Le message (ex. « Déconnecté de la partie. ») attend le retour au lobby, pas par-dessus les écrans d'Hanaé.
            SetVisible(_statusLabel, screen != MenuScreen.Hidden);

            if (screen == MenuScreen.Lobby)
            {
                bool isHost = _networkManager.IsServerStarted;
                SetVisible(_startButton, isHost);
                SetVisible(_waitingLabel, !isHost);
                bool isLocal = _localSession != null && _localSession.IsLocal;
                SetVisible(_copyButton, !isLocal);
                _lobbyCode.text = isLocal ? "LOCAL" : _steamLobby.Code;
                SetStatus(string.Empty);

                // L'hôte règle la partie ; les autres voient un résumé (sans la durée de la chasse, cachée).
                foreach (IntegerField field in SettingFields())
                    SetVisible(field, isHost);
                SetVisible(_settingsSummary, !isHost);
                _shownSettings = default;
                _hasHostSettings = false;
                if (isHost)
                    ShowHostSettings();
            }
        }

        private void RefreshHome()
        {
            bool isSteamReady = _steamLobby.IsSteamReady;
            SetVisible(_steamWarning, !isSteamReady);
            _createButton.SetEnabled(isSteamReady);
            _joinButton.SetEnabled(isSteamReady && !string.IsNullOrWhiteSpace(_codeField.value));
        }

        private void RefreshLobby()
        {
            int players = _steamLobby.MemberCount;
            if (players != _shownPlayers)
            {
                _shownPlayers = players;
                _playerCount.text = players > 0 ? $"{players} / {_steamLobby.MaxPlayers} joueurs" : string.Empty;
            }

            MatchManager match = MatchManager.Instance;
            bool hasEnded = match != null && match.Phase == GamePhase.End;
            SetVisible(_resultLabel, hasEnded);
            if (hasEnded)
                _resultLabel.text = match.Winner == Winner.Guardians ? "Victoire des chasseurs" : "Victoire des fugitifs";

            _startButton.text = hasEnded ? "Rejouer" : "Lancer la partie";
            _startButton.SetEnabled(match != null);
            if (!_hasHostSettings && _networkManager.IsServerStarted)
                ShowHostSettings();
            RefreshSettingsSummary(match);

            // Hôte seul : partie de test, il choisit son rôle. Même règle que celle appliquée au lancement par MatchManager.
            bool isSolo = match != null && match.IsServerInitialized && MatchManager.IsSoloTest(match.CountActivePlayers());
            SetVisible(_soloRoleButton, isSolo);
            if (isSolo)
                _soloRoleButton.text = _soloRole == PlayerRole.Villain ? "Test solo : fugitif" : "Test solo : chasseur";
        }

        private void OnCreateClicked()
        {
            SetStatus(string.Empty);
            _steamLobby.HostLobby();
        }

        private void OnJoinClicked()
        {
            SetStatus(string.Empty);
            _steamLobby.JoinByCode(_codeField.value);
        }

        private void OnSoloRoleClicked() =>
            _soloRole = _soloRole == PlayerRole.Villain ? PlayerRole.Guardian : PlayerRole.Villain;

        private void OnLocalHostClicked()
        {
            SetStatus(string.Empty);
            if (!_localSession.Host())
                SetStatus("Impossible d'héberger en local (une partie locale tourne déjà sur ce PC ?).");
        }

        private void OnLocalJoinClicked()
        {
            SetStatus(string.Empty);
            if (!_localSession.Join())
                SetStatus("Impossible de rejoindre la partie locale.");
        }

        private void OnCodeFieldKeyDown(KeyDownEvent keyEvent)
        {
            if ((keyEvent.keyCode == KeyCode.Return || keyEvent.keyCode == KeyCode.KeypadEnter) && _joinButton.enabledSelf)
                OnJoinClicked();
        }

        private void OnMapChanged(ChangeEvent<string> changeEvent)
        {
            if (_maps == null || !_maps.Select(_mapField.index))
                SetStatus("La carte se choisit avant de créer la partie.");
        }

        // Champs de l'hôte remplis depuis les réglages actuels (préréglage ou derniers choix).
        private void ShowHostSettings()
        {
            MatchManager match = MatchManager.Instance;
            if (match == null || !match.IsServerInitialized)
                return;

            MatchSettings settings = match.GetNextSettingsServer();
            _villainsField.SetValueWithoutNotify(settings.VillainCount);
            _objectsField.SetValueWithoutNotify(settings.ObjectsPerVillain);
            _scoutingField.SetValueWithoutNotify(Mathf.RoundToInt(settings.ScoutingDuration));
            _searchingField.SetValueWithoutNotify(Mathf.RoundToInt(settings.SearchingDuration / 60f));
            _lastChanceField.SetValueWithoutNotify(Mathf.RoundToInt(settings.LastChanceDuration));
            _reloadSmallField.SetValueWithoutNotify(Mathf.RoundToInt(settings.SmallReloadSeconds));
            _reloadMediumField.SetValueWithoutNotify(Mathf.RoundToInt(settings.MediumReloadSeconds));
            _reloadLargeField.SetValueWithoutNotify(Mathf.RoundToInt(settings.LargeReloadSeconds));
            _hasHostSettings = true;
        }

        // Validé en quittant le champ (pas à chaque chiffre tapé). MatchManager refuse pendant une manche ou si c'est invalide.
        private void OnSettingEdited(FocusOutEvent focusEvent)
        {
            MatchManager match = MatchManager.Instance;
            if (match == null || !_networkManager.IsServerStarted || !_hasHostSettings)
                return;

            MatchSettings current = match.GetNextSettingsServer();
            var edited = new MatchSettings(
                (byte)Mathf.Clamp(_villainsField.value, 0, byte.MaxValue),
                (byte)Mathf.Clamp(_objectsField.value, 0, byte.MaxValue),
                _scoutingField.value,
                _searchingField.value * 60f,
                _lastChanceField.value,
                current.WrongShotPenalty,
                _reloadSmallField.value,
                _reloadMediumField.value,
                _reloadLargeField.value);
            SetStatus(match.TrySetNextSettings(edited, out string error) ? string.Empty : $"Réglage refusé : {error}.");
            ShowHostSettings();
        }

        private void RefreshSettingsSummary(MatchManager match)
        {
            if (match == null || _networkManager.IsServerStarted)
                return;

            var settings = (match.NextVillainCount, match.NextObjectsPerVillain, match.NextScoutingDuration, match.NextLastChanceDuration);
            if (settings == _shownSettings)
                return;

            _shownSettings = settings;
            _settingsSummary.text = $"{settings.Item1} fugitif(s), {settings.Item2} objets chacun · repérage {FormatTime(Mathf.RoundToInt(settings.Item3))}"
                + $" · dernière chance {FormatTime(Mathf.RoundToInt(settings.Item4))}";
        }

        private void OnStartClicked()
        {
            // StartMatch est réservé au serveur : le bouton n'est montré qu'à l'hôte, on revérifie quand même.
            MatchManager match = MatchManager.Instance;
            if (match == null || !_networkManager.IsServerStarted)
                return;

            SetStatus(match.StartMatch(_soloRole) switch
            {
                MatchStartResult.NotEnoughPlayers => "Pas assez de joueurs pour lancer la partie.",
                MatchStartResult.PlayersLoading => "Un joueur charge encore la map, réessaie dans un instant.",
                MatchStartResult.InvalidSettings => "Réglages de partie invalides (voir la console).",
                MatchStartResult.WrongPhase => "Une partie est déjà en cours.",
                _ => string.Empty
            });
        }

        private void OnCopyClicked() => GUIUtility.systemCopyBuffer = _steamLobby.Code;

        private void OnLeaveClicked() => _steamLobby.LeaveGame();

        private void OnQuitClicked() => Application.Quit();

        private void OnOptionsClicked()
        {
            _settingsController.Refresh();
            SetVisible(_homePanel, false);
            SetVisible(_settingsMenu, true);
        }

        private void OnSettingsCloseClicked()
        {
            _settingsController.Save();
            SetVisible(_settingsMenu, false);
            SetVisible(_homePanel, _currentScreen == MenuScreen.Home);
        }

        private void OnActiveSceneChanged(Scene previous, Scene next) => _isHomeScene = next.name == _homeSceneName;

        private void OnLobbyFailed(string message) => SetStatus(message);

        private void OnLobbyChanged() => _shownPlayers = -1;

        private void OnClientConnectionState(ClientConnectionStateArgs args)
        {
            if (args.ConnectionState == LocalConnectionState.Started)
                _wasConnected = true;
            if (args.ConnectionState != LocalConnectionState.Stopped)
                return;

            // Départ volontaire, y compris depuis les menus d'Hanaé (pause, fin de partie) : pas de message d'erreur.
            // Sinon on dit ce qui s'est passé : partie arrêtée (hôte parti, connexion perdue) ou connexion jamais établie
            // (hôte introuvable, délai dépassé). Le transport ne donne pas la raison exacte.
            if (_refusalReason != null)
                SetStatus(_refusalReason);
            else if (!_steamLobby.IsLeavingOnPurpose)
                SetStatus(_wasConnected
                    ? DisconnectedMessage
                    : "Impossible de rejoindre la partie : hôte introuvable ou injoignable.");
            _wasConnected = false;
            _refusalReason = null;
        }

        // Raison donnée par l'hôte juste avant de nous déconnecter : affichée au lieu du message générique.
        private void OnJoinRefused(string reason) => _refusalReason = reason;

        private void SetStatus(string message) => _statusLabel.text = message;

        private static void SetVisible(VisualElement element, bool isVisible) =>
            element.style.display = isVisible ? DisplayStyle.Flex : DisplayStyle.None;

        private static string FormatTime(int seconds) =>
            seconds <= 0 ? string.Empty : $"{seconds / 60}:{seconds % 60:00}";
    }
}
