using UnityEngine;
using UnityEngine.UIElements;

namespace Anachronism.Gameplay
{
    // Vue du spectateur : affiche « Coéquipier 2 / 3 » et le rappel Précédent / Suivant (SpectatorHud.uxml / .uss).
    // N'écoute que SpectatorRig (Observer) : aucune règle ici, la mise en page se change dans l'UXML et l'USS.
    [RequireComponent(typeof(UIDocument))]
    public class SpectatorHud : MonoBehaviour
    {
        private SpectatorRig _rig;
        private UIDocument _document;
        private Label _countLabel;

        public void Initialize(SpectatorRig rig, PanelSettings panelSettings, VisualTreeAsset layout)
        {
            _rig = rig;
            _document = GetComponent<UIDocument>();
            if (panelSettings == null || layout == null)
            {
                Debug.LogWarning("SpectatorHud : PanelSettings ou UXML manquant, le rappel Précédent / Suivant ne s'affiche pas.", this);
                return;
            }

            _document.panelSettings = panelSettings;
            _document.visualTreeAsset = layout;
            _countLabel = _document.rootVisualElement.Q<Label>("spectator-count");
            if (_countLabel == null)
                Debug.LogWarning("SpectatorHud : label « spectator-count » absent de l'UXML.", this);

            _rig.WatchedChanged += OnWatchedChanged;
            _rig.Released += OnReleased;
        }

        private void OnDestroy()
        {
            if (_rig != null)
            {
                _rig.WatchedChanged -= OnWatchedChanged;
                _rig.Released -= OnReleased;
            }
        }

        private void OnWatchedChanged(int index, int count)
        {
            if (_countLabel != null)
                _countLabel.text = count > 0 ? $"Coéquipier {index + 1} / {count}" : "Aucun coéquipier libre";
        }

        // Fin de partie : même vue que les autres joueurs, sans le rappel.
        private void OnReleased()
        {
            // Pendant la destruction, l'UIDocument a déjà rendu son arbre : rootVisualElement est alors null.
            VisualElement root = _document != null ? _document.rootVisualElement : null;
            if (root != null)
                root.style.display = DisplayStyle.None;
        }
    }
}
