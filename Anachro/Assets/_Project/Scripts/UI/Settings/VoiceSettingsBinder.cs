using System.Collections.Generic;
using Anachronism.Core;
using UnityEngine;
using UnityEngine.UIElements;

namespace Anachronism.UI
{
    public sealed class VoiceSettingsBinder : ISettingsBinder
    {
        private const string DefaultMicrophoneLabel = "Par défaut";
        private const int PushToTalkIndex = 0;
        private const int AlwaysOnIndex = 1;

        private readonly DropdownField _microphoneDropdown;
        private readonly PercentSliderBinding _microphoneGainSlider;
        private readonly DropdownField _voiceModeDropdown;
        private readonly List<string> _microphones = new();

        public VoiceSettingsBinder(VisualElement menu)
        {
            _microphoneDropdown = menu.Q<DropdownField>("microphoneDropdown");
            _microphoneGainSlider = new PercentSliderBinding(menu, "microphoneGainSlider",
                () => PreferencesService.MicrophoneGain, value => PreferencesService.MicrophoneGain = value);
            _voiceModeDropdown = menu.Q<DropdownField>("voiceModeDropdown");

            _microphoneDropdown.RegisterValueChangedCallback(OnMicrophoneChanged);
            _voiceModeDropdown.RegisterValueChangedCallback(OnVoiceModeChanged);
        }

        public void Refresh()
        {
            _microphones.Clear();
            _microphones.Add(DefaultMicrophoneLabel);
            _microphones.AddRange(Microphone.devices);
            _microphoneDropdown.choices = _microphones;

            string device = PreferencesService.MicrophoneDevice;
            _microphoneDropdown.SetValueWithoutNotify(_microphones.IndexOf(device) > 0 ? device : DefaultMicrophoneLabel);
            _microphoneGainSlider.Refresh();
            _voiceModeDropdown.SetValueWithoutNotify(
                _voiceModeDropdown.choices[PreferencesService.IsPushToTalk ? PushToTalkIndex : AlwaysOnIndex]);
        }

        public void Dispose()
        {
            _microphoneDropdown.UnregisterValueChangedCallback(OnMicrophoneChanged);
            _microphoneGainSlider.Dispose();
            _voiceModeDropdown.UnregisterValueChangedCallback(OnVoiceModeChanged);
        }

        // Chaîne vide = micro par défaut du système pour ProximityVoice.
        private void OnMicrophoneChanged(ChangeEvent<string> changed) =>
            PreferencesService.MicrophoneDevice = _microphones.IndexOf(changed.newValue) > 0 ? changed.newValue : string.Empty;

        private void OnVoiceModeChanged(ChangeEvent<string> changed) =>
            PreferencesService.IsPushToTalk = _voiceModeDropdown.index == PushToTalkIndex;
    }
}
