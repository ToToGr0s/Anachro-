using Anachronism.Network;
using FishNet.Object;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace Anachronism.Gameplay
{
    // Sur l'avatar : à la capture du joueur local, crée le spectateur (SpectatorRig) qui lui survit, puisque l'hôte retire
    // l'avatar après la stase. Écoute aussi la liste des coéquipiers libres envoyée par l'hôte (MatchManager, TargetRpc) :
    // elle peut arriver juste avant ou juste après l'avis de capture, on garde donc la dernière reçue.
    public class CapturedSpectator : MonoBehaviour
    {
        [SerializeField] private PlayerNetworkSetup _setup;
        [SerializeField] private PlayerControllerSettings _settings;
        [Tooltip("PanelSettings de l'UI (AnachroPanelSettings), pour le rappel Précédent / Suivant.")]
        [SerializeField] private PanelSettings _panelSettings;
        [Tooltip("Mise en page du rappel Précédent / Suivant (Prefabs/UI/Spectator/SpectatorHud.uxml).")]
        [SerializeField] private VisualTreeAsset _hudLayout;

        private MatchManager _match;
        private NetworkObject[] _lastTeammates;
        private SpectatorRig _rig;
        // Actions du joueur (carte « Spectator » de Player.inputactions) : prises au PlayerInput de l'avatar, sans
        // nouvelle référence dans le prefab. Le spectateur en fait sa propre copie, l'avatar étant retiré après la stase.
        private PlayerInput _playerInput;

        private void Awake()
        {
            if (_setup == null)
            {
                Debug.LogError("CapturedSpectator : PlayerNetworkSetup manquant.", this);
                enabled = false;
                return;
            }

            _playerInput = GetComponentInChildren<PlayerInput>(true);
            if (_playerInput == null)
                Debug.LogWarning("CapturedSpectator : PlayerInput absent de l'avatar, le spectateur ne pourra pas changer de coéquipier.", this);
        }

        private void OnEnable()
        {
            if (_setup == null)
                return;

            _setup.LocalCapturedChanged += OnLocalCapturedChanged;
            SubscribeToMatch();
        }

        // MatchManager pas encore là à l'activation de l'avatar : on réessaie à la capture (voir OnLocalCapturedChanged).
        private void SubscribeToMatch()
        {
            if (_match != null)
                return;

            _match = MatchManager.Instance;
            if (_match != null)
                _match.FreeTeammatesReceived += OnFreeTeammatesReceived;
        }

        private void OnDisable()
        {
            if (_setup != null)
                _setup.LocalCapturedChanged -= OnLocalCapturedChanged;
            if (_match != null)
                _match.FreeTeammatesReceived -= OnFreeTeammatesReceived;
            _match = null;
            _lastTeammates = null;
        }

        private void OnFreeTeammatesReceived(NetworkObject[] teammates) => _lastTeammates = teammates;

        private void OnLocalCapturedChanged(bool isCaptured)
        {
            // Un seul spectateur : l'avis de capture peut être rejoué (avatar du pool, observateurs reconstruits).
            if (!isCaptured || _rig != null)
                return;

            // Liste des coéquipiers envoyée avant l'avis de capture : perdue si on n'écoutait pas encore le MatchManager.
            // Le spectateur la recevra à la prochaine capture ; en attendant il affiche « Aucun coéquipier libre ».
            if (_match == null)
            {
                SubscribeToMatch();
                Debug.LogWarning("CapturedSpectator : MatchManager absent à l'activation de l'avatar, liste des coéquipiers peut-être manquée.", this);
            }

            // Dans la scène de la map, pas sous l'avatar : il disparaît avec elle en fin de partie (retour au lobby).
            GameObject rig = new GameObject("Spectateur (capturé)");
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(rig, gameObject.scene);
            // La vue d'abord : elle doit écouter le rig avant qu'il choisisse son premier coéquipier.
            SpectatorHud hud = rig.AddComponent<SpectatorHud>();
            _rig = rig.AddComponent<SpectatorRig>();
            hud.Initialize(_rig, _panelSettings, _hudLayout);
            _rig.Initialize(_settings, _lastTeammates, _playerInput != null ? _playerInput.actions : null);
        }
    }
}
