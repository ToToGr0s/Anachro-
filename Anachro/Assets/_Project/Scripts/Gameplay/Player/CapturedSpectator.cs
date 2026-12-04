using Anachronism.Network;
using FishNet.Object;
using UnityEngine;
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

        private void Awake()
        {
            if (_setup == null)
            {
                Debug.LogError("CapturedSpectator : PlayerNetworkSetup manquant.", this);
                enabled = false;
            }
        }

        private void OnEnable()
        {
            if (_setup == null)
                return;

            _setup.LocalCapturedChanged += OnLocalCapturedChanged;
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

            // Dans la scène de la map, pas sous l'avatar : il disparaît avec elle en fin de partie (retour au lobby).
            GameObject rig = new GameObject("Spectateur (capturé)");
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(rig, gameObject.scene);
            // La vue d'abord : elle doit écouter le rig avant qu'il choisisse son premier coéquipier.
            SpectatorHud hud = rig.AddComponent<SpectatorHud>();
            _rig = rig.AddComponent<SpectatorRig>();
            hud.Initialize(_rig, _panelSettings, _hudLayout);
            _rig.Initialize(_settings, _lastTeammates);
        }
    }
}
