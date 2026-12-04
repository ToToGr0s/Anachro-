using Anachronism.Core;
using UnityEngine.UIElements;

namespace Anachronism.UI
{
    public sealed class ControlsSettingsBinder : ISettingsBinder
    {
        private readonly Slider _sensitivitySlider;
        private readonly Toggle _invertYToggle;

        public ControlsSettingsBinder(VisualElement menu)
        {
            _sensitivitySlider = menu.Q<Slider>("mouseSensitivitySlider");
            _invertYToggle = menu.Q<Toggle>("invertYToggle");

            _sensitivitySlider.RegisterValueChangedCallback(OnSensitivityChanged);
            _invertYToggle.RegisterValueChangedCallback(OnInvertYChanged);
        }

        public void Refresh()
        {
            _sensitivitySlider.SetValueWithoutNotify(GameSettings.MouseSensitivity);
            _invertYToggle.SetValueWithoutNotify(GameSettings.IsInvertY);
        }

        public void Dispose()
        {
            _sensitivitySlider.UnregisterValueChangedCallback(OnSensitivityChanged);
            _invertYToggle.UnregisterValueChangedCallback(OnInvertYChanged);
        }

        private void OnSensitivityChanged(ChangeEvent<float> changed) => GameSettings.MouseSensitivity = changed.newValue;

        private void OnInvertYChanged(ChangeEvent<bool> changed) => GameSettings.IsInvertY = changed.newValue;
    }
}
