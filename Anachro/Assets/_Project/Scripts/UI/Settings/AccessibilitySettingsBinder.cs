using Anachronism.Core;
using UnityEngine.UIElements;

namespace Anachronism.UI
{
    public sealed class AccessibilitySettingsBinder : ISettingsBinder
    {
        private readonly PercentSliderBinding _textScaleSlider;

        public AccessibilitySettingsBinder(VisualElement menu) =>
            _textScaleSlider = new PercentSliderBinding(menu, "textScaleSlider",
                () => PreferencesService.TextScale, value => PreferencesService.TextScale = value);

        public void Refresh() => _textScaleSlider.Refresh();

        public void Dispose() => _textScaleSlider.Dispose();
    }
}
