using System;
using System.Collections.Generic;
using Anachronism.Core;
using Anachronism.Network;
using FishNet.Object;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Anachronism.Gameplay
{
    // Spectateur du fugitif capturé (GDD 2.13.2) : la caméra de la scène est placée aux yeux d'un coéquipier libre,
    // en première personne, dans la direction de son corps : le spectateur voit ce que voit le coéquipier, sans pouvoir
    // tourner la caméra lui-même. TODO (Célian) : le regard haut/bas du coéquipier n'est pas synchronisé, la vue reste à
    // l'horizontale (à voir avec Théo : envoi de l'inclinaison aux seuls coéquipiers capturés).
    // Molette ou clics pour changer de coéquipier ; l'affichage (rappel en bas à droite) est dans SpectatorHud, qui écoute
    // WatchedChanged et Released.
    // Créé par CapturedSpectator, mais indépendant de l'avatar : l'hôte retire l'avatar du capturé après la stase.
    // Fin de partie : rend la caméra de la scène à sa vue d'ensemble, comme pour les autres joueurs.
    // Se détruit à « Rejouer » (repérage), au retour au lobby ou en quittant la partie (déchargement de la map).
    // Après les autres scripts : la caméra de la scène ne doit pas être replacée derrière nous dans la même image.
    [DefaultExecutionOrder(1000)]
    public class SpectatorRig : MonoBehaviour
    {
        private readonly List<NetworkObject> _teammates = new List<NetworkObject>();
        // Rendus du coéquipier regardé, cachés chez le spectateur seulement (sinon on voit l'intérieur de sa tête).
        private readonly List<Renderer> _hiddenRenderers = new List<Renderer>();

        private PlayerControllerSettings _settings;
        private MatchManager _match;
        private Camera _camera;
        // Écoute du son ajoutée avec la caméra de secours (map sans caméra de scène), retirée si celle de la scène revient.
        private AudioListener _ownListener;
        // Client vu connecté au moins une fois : seule une déconnexion après coup veut dire « partie quittée ».
        private bool _wasClientInitialized;
        // Copie des actions du joueur, à nous seuls : l'avatar (et son PlayerInput) est retiré après la stase, et la
        // carte « Player » (tir, pose) reste éteinte : un clic ici ne peut pas tirer.
        private InputActionAsset _actions;
        private InputAction _nextAction;
        private InputAction _previousAction;
        private InputAction _cycleAction;
        private int _index;
        private NetworkObject _watched;
        private Transform _watchedEye;
        // Plus de vue sur les coéquipiers (fin de partie) : la caméra de la scène retrouve sa vue d'ensemble.
        private bool _isReleased;
        // Réglages d'origine de la caméra de la scène, rendus à la fin.
        private bool _hasCameraState;
        private Vector3 _cameraPosition;
        private Quaternion _cameraRotation;
        private float _cameraFieldOfView;
        private float _cameraNearClip;

        /// <summary>Coéquipier regardé (index, nombre de coéquipiers libres) ; nombre à 0 : plus personne à suivre.</summary>
        public event Action<int, int> WatchedChanged;
        /// <summary>Fin du suivi (fin de partie, destruction) : la vue du spectateur doit disparaître.</summary>
        public event Action Released;

        public void Initialize(PlayerControllerSettings settings, NetworkObject[] teammates, InputActionAsset playerActions)
        {
            _settings = settings;
            SetUpActions(playerActions);

            _match = MatchManager.Instance;
            if (_match != null)
            {
                _match.FreeTeammatesReceived += OnFreeTeammatesReceived;
                _match.PhaseChanged += OnPhaseChanged;
            }
            GameMenuState.InputBlockedChanged += OnInputBlockedChanged;
            OnInputBlockedChanged(GameMenuState.IsInputBlocked);

            // Un spectateur ne pose plus rien : la barre d'objets du fugitif disparaît (API publique de l'écran de jeu
            // d'Hanaé, rappelée à « Rejouer » quand le rôle est redonné). Cherché une seule fois, pas dans Update.
            InGameUI inGameUi = FindAnyObjectByType<InGameUI>();
            if (inGameUi != null)
                inGameUi.SetFugitive(false);

            OnFreeTeammatesReceived(teammates);

            // Dernier fugitif capturé : la fin de partie peut arriver avant nous, PhaseChanged ne repassera pas.
            // On applique tout de suite la vue d'ensemble, sinon le cadre resterait sur l'écran de fin.
            if (_match != null && _match.Phase == GamePhase.End)
                OnPhaseChanged(GamePhase.End);
        }

        private void OnDestroy()
        {
            if (_match != null)
            {
                _match.FreeTeammatesReceived -= OnFreeTeammatesReceived;
                _match.PhaseChanged -= OnPhaseChanged;
            }
            GameMenuState.InputBlockedChanged -= OnInputBlockedChanged;
            if (_actions != null)
            {
                _actions.Disable();
                Destroy(_actions);
            }
            // En premier : quitter la partie depuis le menu, plus personne ne gère la souris, elle doit revenir pour le
            // menu principal même si la suite échoue (scène en cours de déchargement).
            UnityEngine.Cursor.lockState = CursorLockMode.None;
            UnityEngine.Cursor.visible = true;
            Release();
        }

        // Carte « Spectator » de Player.inputactions (Suivant, Précédent, molette) : touches modifiables dans l'asset.
        private void SetUpActions(InputActionAsset playerActions)
        {
            if (playerActions == null)
            {
                Debug.LogWarning("SpectatorRig : actions du joueur absentes, impossible de changer de coéquipier.", this);
                return;
            }

            _actions = Instantiate(playerActions);
            InputActionMap map = _actions.FindActionMap("Spectator");
            if (map == null)
            {
                Debug.LogWarning("SpectatorRig : carte « Spectator » absente de Player.inputactions.", this);
                return;
            }

            _nextAction = map.FindAction("Next");
            _previousAction = map.FindAction("Previous");
            _cycleAction = map.FindAction("Cycle");
            map.Enable();
        }

        // Le serveur renvoie la liste à chaque capture : on reste sur le même coéquipier s'il est encore libre.
        private void OnFreeTeammatesReceived(NetworkObject[] teammates)
        {
            NetworkObject previous = _watched;
            _teammates.Clear();
            if (teammates != null)
            {
                foreach (NetworkObject teammate in teammates)
                {
                    if (teammate != null)
                        _teammates.Add(teammate);
                }
            }

            int kept = previous != null ? _teammates.IndexOf(previous) : -1;
            Watch(kept >= 0 ? kept : 0);
        }

        private void OnPhaseChanged(GamePhase phase)
        {
            // « Rejouer » : le joueur retrouve un avatar. Lobby : plus de partie à suivre.
            if (phase == GamePhase.Scouting || phase == GamePhase.Lobby)
            {
                Destroy(gameObject);
                return;
            }

            // Écran de fin : même vue d'ensemble que les autres, la souris sert au menu (comme PlayerNetworkSetup).
            if (phase == GamePhase.End)
            {
                Release();
                GameMenuState.SetEndScreen(true);
            }
        }

        private void OnInputBlockedChanged(bool isBlocked)
        {
            bool isFree = isBlocked || _isReleased;
            UnityEngine.Cursor.lockState = isFree ? CursorLockMode.None : CursorLockMode.Locked;
            UnityEngine.Cursor.visible = isFree;
        }

        // Fin du suivi : corps du coéquipier réaffiché, caméra de la scène remise comme avant, vue prévenue.
        private void Release()
        {
            _isReleased = true;
            ShowWatchedBody();
            if (_hasCameraState && _camera != null)
            {
                _camera.transform.SetPositionAndRotation(_cameraPosition, _cameraRotation);
                _camera.fieldOfView = _cameraFieldOfView;
                _camera.nearClipPlane = _cameraNearClip;
            }
            Released?.Invoke();
        }

        private void Update()
        {
            // Partie quittée (retour au menu principal) : la connexion s'arrête, le MatchManager de la map est désactivé ou
            // détruit ; sans ça ce spectateur continuerait de bloquer la souris dans le menu. Un client pas encore
            // initialisé (début de connexion) n'est pas une sortie : on attend de l'avoir vu connecté.
            if (_match != null && _match.IsClientInitialized)
            {
                _wasClientInitialized = true;
            }
            else if (_match == null || _wasClientInitialized)
            {
                Destroy(gameObject);
                return;
            }

            // Coéquipier parti (déconnexion) ou retiré entre deux listes du serveur.
            if (_watched == null && _teammates.Count > 0)
            {
                _teammates.RemoveAll(teammate => teammate == null);
                Watch(_index);
            }

            if (_isReleased || GameMenuState.IsInputBlocked)
                return;

            // Le retrait de l'avatar libère la souris (PlayerNetworkSetup.DisableLocalControl) : on la reprend.
            if (UnityEngine.Cursor.lockState != CursorLockMode.Locked)
                OnInputBlockedChanged(false);

            float cycle = _cycleAction != null ? _cycleAction.ReadValue<float>() : 0f;
            if (WasPressed(_nextAction) || cycle < 0f)
                Watch(_index + 1);
            else if (WasPressed(_previousAction) || cycle > 0f)
                Watch(_index - 1);
        }

        private void LateUpdate()
        {
            if (_isReleased || _watchedEye == null)
                return;

            // Caméra de la scène : rallumée par PlayerNetworkSetup à la capture, puis au retrait de l'avatar.
            // Map sans caméra de scène (tag MainCamera) : le spectateur prend la sienne, avec l'écoute du son.
            // Caméra de la scène rallumée après coup : on lui rend la main plutôt que de garder deux caméras.
            // Camera.main est mis en cache par Unity : le tester à chaque image ne coûte presque rien.
            if (_camera != null && !_hasCameraState && Camera.main != null)
            {
                Destroy(_camera);
                if (_ownListener != null)
                    Destroy(_ownListener);
                _camera = null;
                _ownListener = null;
            }

            if (_camera == null)
            {
                _camera = Camera.main;
                if (_camera == null)
                {
                    _camera = gameObject.AddComponent<Camera>();
                    _ownListener = gameObject.AddComponent<AudioListener>();
                }
                else
                {
                    _hasCameraState = true;
                    _cameraPosition = _camera.transform.position;
                    _cameraRotation = _camera.transform.rotation;
                    _cameraFieldOfView = _camera.fieldOfView;
                    _cameraNearClip = _camera.nearClipPlane;
                }
                if (_settings != null)
                {
                    _camera.fieldOfView = _settings.FieldOfView;
                    _camera.nearClipPlane = _settings.NearClipPlane;
                }
            }

            // Direction du corps du coéquipier (synchronisée par son NetworkTransform).
            Quaternion look = Quaternion.Euler(0f, _watched.transform.eulerAngles.y, 0f);
            _camera.transform.SetPositionAndRotation(_watchedEye.position, look);
        }

        private void Watch(int index)
        {
            ShowWatchedBody();
            _watched = null;
            _watchedEye = null;

            if (_teammates.Count == 0)
            {
                _index = 0;
                WatchedChanged?.Invoke(0, 0);
                return;
            }

            _index = WrapIndex(index, _teammates.Count);
            _watched = _teammates[_index];
            // Une fois par changement (pas dans LateUpdate) : la caméra éteinte de l'avatar donne la hauteur des yeux.
            Camera eye = _watched.GetComponentInChildren<Camera>(true);
            _watchedEye = eye != null ? eye.transform : _watched.transform;
            HideWatchedBody();
            WatchedChanged?.Invoke(_index, _teammates.Count);
        }

        private static bool WasPressed(InputAction action) => action != null && action.WasPressedThisFrame();

        /// <summary>Index ramené dans la liste en boucle (après le dernier, le premier ; avant le premier, le dernier).
        /// Fonction pure ; count à 0 : renvoie 0.</summary>
        public static int WrapIndex(int index, int count)
        {
            if (count <= 0)
                return 0;
            return (index % count + count) % count;
        }

        private void HideWatchedBody()
        {
            // Fin de partie : plus de suivi, le corps reste affiché même si une nouvelle liste arrive.
            if (_isReleased)
                return;

            foreach (Renderer shown in _watched.GetComponentsInChildren<Renderer>())
            {
                if (!shown.enabled)
                    continue;
                shown.enabled = false;
                _hiddenRenderers.Add(shown);
            }
        }

        private void ShowWatchedBody()
        {
            foreach (Renderer hidden in _hiddenRenderers)
            {
                if (hidden != null)
                    hidden.enabled = true;
            }
            _hiddenRenderers.Clear();
        }
    }
}
