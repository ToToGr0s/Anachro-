using Anachronism.Core;
using UnityEngine;
using UnityEngine.UIElements;

namespace Anachronism.UI
{
    /// <summary>
    /// Applique la taille de l'interface du menu Options (PreferencesService) au PanelSettings partagé par toutes les UI.
    /// Le PanelSettings est en « Scale With Screen Size » : réduire la résolution de référence agrandit l'interface.
    /// </summary>
    public sealed class AccessibilityApplier : MonoBehaviour
    {
        [SerializeField] private PanelSettings _panelSettings;

        private Vector2Int _baseReferenceResolution;
        private float _appliedScale = 1f;

        private void Awake() => _baseReferenceResolution = _panelSettings.referenceResolution;

        private void OnEnable()
        {
            PreferencesService.Changed += OnPreferencesChanged;
            OnPreferencesChanged();
        }

        // L'asset est partagé : dans l'Editor, une modification en Play mode resterait sur l'asset après l'arrêt.
        private void OnDisable()
        {
            PreferencesService.Changed -= OnPreferencesChanged;
            _panelSettings.referenceResolution = _baseReferenceResolution;
            _appliedScale = 1f;
        }

        private void OnPreferencesChanged() => ApplyTextScale(PreferencesService.TextScale);

        private void ApplyTextScale(float scale)
        {
            if (Mathf.Approximately(scale, _appliedScale))
                return;
            _appliedScale = scale;
            _panelSettings.referenceResolution = Vector2Int.RoundToInt((Vector2)_baseReferenceResolution / scale);
        }
    }
}
