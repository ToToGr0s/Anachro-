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
        // Le curseur est en pourcentage, le réglage en facteur (1 = 100 %).
        private const float PercentScale = 100f;

        private readonly DropdownField _microphoneDropdown;
        private readonly Slider _microphoneGainSlider;
        private readonly DropdownField _voiceModeDropdown;
        private readonly List<string> _microphones = new();

        public VoiceSettingsBinder(VisualElement menu)
        {
            _microphoneDropdown = menu.Q<DropdownField>("microphoneDropdown");
            _microphoneGainSlider = menu.Q<Slider>("microphoneGainSlider");
            _voiceModeDropdown = menu.Q<DropdownField>("voiceModeDropdown");

            _microphoneDropdown.RegisterValueChangedCallback(OnMicrophoneChanged);
            _microphoneGainSlider.RegisterValueChangedCallback(OnMicrophoneGainChanged);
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
            _microphoneGainSlider.SetValueWithoutNotify(PreferencesService.MicrophoneGain * PercentScale);
            _voiceModeDropdown.SetValueWithoutNotify(
                _voiceModeDropdown.choices[PreferencesService.IsPushToTalk ? PushToTalkIndex : AlwaysOnIndex]);
        }

        public void Dispose()
        {
            _microphoneDropdown.UnregisterValueChangedCallback(OnMicrophoneChanged);
            _microphoneGainSlider.UnregisterValueChangedCallback(OnMicrophoneGainChanged);
            _voiceModeDropdown.UnregisterValueChangedCallback(OnVoiceModeChanged);
        }

        // Chaîne vide = micro par défaut du système pour ProximityVoice.
        private void OnMicrophoneChanged(ChangeEvent<string> changed) =>
            PreferencesService.MicrophoneDevice = _microphones.IndexOf(changed.newValue) > 0 ? changed.newValue : string.Empty;

        private void OnMicrophoneGainChanged(ChangeEvent<float> changed) =>
            PreferencesService.MicrophoneGain = changed.newValue / PercentScale;

        private void OnVoiceModeChanged(ChangeEvent<string> changed) =>
            PreferencesService.IsPushToTalk = _voiceModeDropdown.index == PushToTalkIndex;
    }
}
