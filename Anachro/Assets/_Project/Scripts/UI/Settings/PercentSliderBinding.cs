using System;
using UnityEngine.UIElements;

namespace Anachronism.UI
{
    /// <summary>Relie un curseur en pourcentage (0 à 100) à un réglage en facteur (1 = 100 %).</summary>
    public sealed class PercentSliderBinding : ISettingsBinder
    {
        private const float PercentScale = 100f;

        private readonly Slider _slider;
        private readonly Func<float> _getValue;
        private readonly Action<float> _setValue;

        public PercentSliderBinding(VisualElement menu, string sliderName, Func<float> getValue, Action<float> setValue)
        {
            _slider = menu.Q<Slider>(sliderName);
            _getValue = getValue;
            _setValue = setValue;
            _slider.RegisterValueChangedCallback(OnValueChanged);
        }

        public void Refresh() => _slider.SetValueWithoutNotify(_getValue() * PercentScale);

        public void Dispose() => _slider.UnregisterValueChangedCallback(OnValueChanged);

        private void OnValueChanged(ChangeEvent<float> changed) => _setValue(changed.newValue / PercentScale);
    }
}
