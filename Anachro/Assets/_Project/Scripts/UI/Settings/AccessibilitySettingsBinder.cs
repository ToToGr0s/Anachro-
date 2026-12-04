using Anachronism.Core;
using UnityEngine.UIElements;

namespace Anachronism.UI
{
    public sealed class AccessibilitySettingsBinder : ISettingsBinder
    {
        // Le curseur est en pourcentage, le réglage en facteur (1 = 100 %).
        private const float PercentScale = 100f;

        private readonly Slider _textScaleSlider;

        public AccessibilitySettingsBinder(VisualElement menu)
        {
            _textScaleSlider = menu.Q<Slider>("textScaleSlider");
            _textScaleSlider.RegisterValueChangedCallback(OnTextScaleChanged);
        }

        public void Refresh() => _textScaleSlider.SetValueWithoutNotify(PreferencesService.TextScale * PercentScale);

        public void Dispose() => _textScaleSlider.UnregisterValueChangedCallback(OnTextScaleChanged);

        private void OnTextScaleChanged(ChangeEvent<float> changed) =>
            PreferencesService.TextScale = changed.newValue / PercentScale;
    }
}
