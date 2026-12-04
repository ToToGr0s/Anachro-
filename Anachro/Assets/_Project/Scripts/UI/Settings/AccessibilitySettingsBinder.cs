using Anachronism.Core;
using UnityEngine.UIElements;

namespace Anachronism.UI
{
    public sealed class AccessibilitySettingsBinder : ISettingsBinder
    {
        // Le curseur est en pourcentage, le réglage en facteur (1 = 100 %).
        private const float PercentScale = 100f;

        private readonly Slider _interfaceScaleSlider;

        public AccessibilitySettingsBinder(VisualElement menu)
        {
            _interfaceScaleSlider = menu.Q<Slider>("textScaleSlider");
            _interfaceScaleSlider.RegisterValueChangedCallback(OnInterfaceScaleChanged);
        }

        public void Refresh() => _interfaceScaleSlider.SetValueWithoutNotify(GameSettings.InterfaceScale * PercentScale);

        public void Dispose() => _interfaceScaleSlider.UnregisterValueChangedCallback(OnInterfaceScaleChanged);

        private void OnInterfaceScaleChanged(ChangeEvent<float> changed) =>
            GameSettings.InterfaceScale = changed.newValue / PercentScale;
    }
}
