using Anachronism.Core;
using UnityEngine.UIElements;

namespace Anachronism.UI
{
    public sealed class AudioSettingsBinder : ISettingsBinder
    {
        // Les curseurs vont de 0 à 100, les réglages de 0 à 1.
        private const float SliderScale = 100f;

        private readonly Slider _masterSlider;
        private readonly Slider _musicSlider;
        private readonly Slider _effectsSlider;
        private readonly Slider _voiceSlider;

        public AudioSettingsBinder(VisualElement menu)
        {
            _masterSlider = menu.Q<Slider>("masterVolumeSlider");
            _musicSlider = menu.Q<Slider>("musicVolumeSlider");
            _effectsSlider = menu.Q<Slider>("sfxVolumeSlider");
            _voiceSlider = menu.Q<Slider>("voiceVolumeSlider");

            _masterSlider.RegisterValueChangedCallback(OnMasterChanged);
            _musicSlider.RegisterValueChangedCallback(OnMusicChanged);
            _effectsSlider.RegisterValueChangedCallback(OnEffectsChanged);
            _voiceSlider.RegisterValueChangedCallback(OnVoiceChanged);
        }

        public void Refresh()
        {
            _masterSlider.SetValueWithoutNotify(PreferencesService.MasterVolume * SliderScale);
            _musicSlider.SetValueWithoutNotify(PreferencesService.MusicVolume * SliderScale);
            _effectsSlider.SetValueWithoutNotify(PreferencesService.EffectsVolume * SliderScale);
            _voiceSlider.SetValueWithoutNotify(PreferencesService.VoiceVolume * SliderScale);
        }

        public void Dispose()
        {
            _masterSlider.UnregisterValueChangedCallback(OnMasterChanged);
            _musicSlider.UnregisterValueChangedCallback(OnMusicChanged);
            _effectsSlider.UnregisterValueChangedCallback(OnEffectsChanged);
            _voiceSlider.UnregisterValueChangedCallback(OnVoiceChanged);
        }

        private void OnMasterChanged(ChangeEvent<float> changed) => PreferencesService.MasterVolume = changed.newValue / SliderScale;

        private void OnMusicChanged(ChangeEvent<float> changed) => PreferencesService.MusicVolume = changed.newValue / SliderScale;

        private void OnEffectsChanged(ChangeEvent<float> changed) => PreferencesService.EffectsVolume = changed.newValue / SliderScale;

        private void OnVoiceChanged(ChangeEvent<float> changed) => PreferencesService.VoiceVolume = changed.newValue / SliderScale;
    }
}
