using UnityEngine;
using UnityEngine.UIElements;

namespace Anachronism.Core
{
    /// <summary>
    /// Applique la taille de l'interface du menu Options (GameSettings) au PanelSettings partagé par toutes les UI.
    /// Le PanelSettings est en « Scale With Screen Size » : réduire la résolution de référence agrandit l'interface.
    /// </summary>
    public sealed class InterfaceScaleSettings : MonoBehaviour
    {
        [SerializeField] private PanelSettings _panelSettings;

        private Vector2Int _baseReferenceResolution;
        private float _appliedScale = 1f;

        private void Awake() => _baseReferenceResolution = _panelSettings.referenceResolution;

        private void OnEnable()
        {
            GameSettings.Changed += Apply;
            Apply();
        }

        // L'asset est partagé : dans l'Editor, une modification en Play mode resterait sur l'asset après l'arrêt.
        private void OnDisable()
        {
            GameSettings.Changed -= Apply;
            _panelSettings.referenceResolution = _baseReferenceResolution;
            _appliedScale = 1f;
        }

        private void Apply()
        {
            float scale = GameSettings.InterfaceScale;
            if (Mathf.Approximately(scale, _appliedScale))
                return;
            _appliedScale = scale;
            _panelSettings.referenceResolution = Vector2Int.RoundToInt((Vector2)_baseReferenceResolution / scale);
        }
    }
}
