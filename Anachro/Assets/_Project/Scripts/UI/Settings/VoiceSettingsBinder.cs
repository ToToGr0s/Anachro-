using System;
using System.Collections.Generic;
using Anachronism.Network;
using UnityEngine;
using UnityEngine.UIElements;

namespace Anachronism.UI
{
    public sealed class VoiceSettingsBinder : IDisposable
    {
        private const string DefaultMicrophoneLabel = "Par défaut";
        private const int PushToTalkIndex = 0;
        private const int AlwaysOnIndex = 1;

        private readonly DropdownField _microphoneDropdown;
        private readonly DropdownField _voiceModeDropdown;
        private readonly List<string> _microphones = new();

        public VoiceSettingsBinder(VisualElement menu)
        {
            _microphoneDropdown = menu.Q<DropdownField>("microphoneDropdown");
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

            string device = ProximityVoice.MicDevice;
            _microphoneDropdown.SetValueWithoutNotify(_microphones.IndexOf(device) > 0 ? device : DefaultMicrophoneLabel);
            _voiceModeDropdown.SetValueWithoutNotify(
                _voiceModeDropdown.choices[ProximityVoice.IsPushToTalk ? PushToTalkIndex : AlwaysOnIndex]);
        }

        public void Dispose()
        {
            _microphoneDropdown.UnregisterValueChangedCallback(OnMicrophoneChanged);
            _voiceModeDropdown.UnregisterValueChangedCallback(OnVoiceModeChanged);
        }

        // Chaîne vide = micro par défaut du système pour ProximityVoice.
        private void OnMicrophoneChanged(ChangeEvent<string> changed) =>
            ProximityVoice.MicDevice = _microphones.IndexOf(changed.newValue) > 0 ? changed.newValue : string.Empty;

        private void OnVoiceModeChanged(ChangeEvent<string> changed) =>
            ProximityVoice.IsPushToTalk = _voiceModeDropdown.index == PushToTalkIndex;
    }
}
