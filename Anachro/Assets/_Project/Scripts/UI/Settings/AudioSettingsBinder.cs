using Anachronism.Core;
using UnityEngine.UIElements;

namespace Anachronism.UI
{
    public sealed class AudioSettingsBinder : ISettingsBinder
    {
        private readonly PercentSliderBinding[] _sliders;

        public AudioSettingsBinder(VisualElement menu)
        {
            _sliders = new[]
            {
                new PercentSliderBinding(menu, "masterVolumeSlider",
                    () => PreferencesService.MasterVolume, value => PreferencesService.MasterVolume = value),
                new PercentSliderBinding(menu, "musicVolumeSlider",
                    () => PreferencesService.MusicVolume, value => PreferencesService.MusicVolume = value),
                new PercentSliderBinding(menu, "sfxVolumeSlider",
                    () => PreferencesService.EffectsVolume, value => PreferencesService.EffectsVolume = value),
                new PercentSliderBinding(menu, "voiceVolumeSlider",
                    () => PreferencesService.VoiceVolume, value => PreferencesService.VoiceVolume = value)
            };
        }

        public void Refresh()
        {
            foreach (PercentSliderBinding slider in _sliders)
                slider.Refresh();
        }

        public void Dispose()
        {
            foreach (PercentSliderBinding slider in _sliders)
                slider.Dispose();
        }
    }
}
