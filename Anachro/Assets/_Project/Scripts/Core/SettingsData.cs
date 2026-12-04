using System;
using UnityEngine;

namespace Anachronism.Core
{
    /// <summary>Réglages du joueur tels qu'écrits dans settings.json. Les valeurs initiales sont celles du premier lancement.</summary>
    [Serializable]
    public sealed class SettingsData
    {
        public const int CurrentVersion = 1;
        // Au-delà de 125 %, les écrans pensés en 16:9 débordent.
        public const float MinInterfaceScale = 0.8f;
        public const float MaxInterfaceScale = 1.25f;

        [SerializeField] private int _version = CurrentVersion;
        [SerializeField] private bool _isFullScreen = true;
        // 0 = résolution native de l'écran.
        [SerializeField] private int _resolutionWidth;
        [SerializeField] private int _resolutionHeight;
        [SerializeField] private bool _isVSync;
        // Volumes de 0 à 1.
        [SerializeField] private float _masterVolume = 1f;
        [SerializeField] private float _musicVolume = 1f;
        [SerializeField] private float _effectsVolume = 1f;
        [SerializeField] private float _voiceVolume = 1f;
        // Vide = micro par défaut du système.
        [SerializeField] private string _microphoneDevice = string.Empty;
        [SerializeField] private bool _isPushToTalk = true;
        // Gain appliqué à sa propre voix avant l'envoi : 1 = inchangé, 2 = deux fois plus fort.
        [SerializeField] private float _microphoneGain = 1f;
        [SerializeField] private float _mouseSensitivity = 1f;
        [SerializeField] private bool _isInvertY;
        // 1 = taille normale de l'interface.
        [SerializeField] private float _interfaceScale = 1f;

        public int Version => _version;

        public bool IsFullScreen
        {
            get => _isFullScreen;
            set => _isFullScreen = value;
        }

        public int ResolutionWidth
        {
            get => _resolutionWidth;
            set => _resolutionWidth = value;
        }

        public int ResolutionHeight
        {
            get => _resolutionHeight;
            set => _resolutionHeight = value;
        }

        public bool IsVSync
        {
            get => _isVSync;
            set => _isVSync = value;
        }

        public float MasterVolume
        {
            get => _masterVolume;
            set => _masterVolume = Mathf.Clamp01(value);
        }

        public float MusicVolume
        {
            get => _musicVolume;
            set => _musicVolume = Mathf.Clamp01(value);
        }

        public float EffectsVolume
        {
            get => _effectsVolume;
            set => _effectsVolume = Mathf.Clamp01(value);
        }

        public float VoiceVolume
        {
            get => _voiceVolume;
            set => _voiceVolume = Mathf.Clamp01(value);
        }

        public string MicrophoneDevice
        {
            get => _microphoneDevice;
            set => _microphoneDevice = value ?? string.Empty;
        }

        public bool IsPushToTalk
        {
            get => _isPushToTalk;
            set => _isPushToTalk = value;
        }

        public float MicrophoneGain
        {
            get => _microphoneGain;
            set => _microphoneGain = Mathf.Clamp(value, 0f, 2f);
        }

        public float MouseSensitivity
        {
            get => _mouseSensitivity;
            set => _mouseSensitivity = Mathf.Max(0f, value);
        }

        public bool IsInvertY
        {
            get => _isInvertY;
            set => _isInvertY = value;
        }

        public float InterfaceScale
        {
            get => _interfaceScale;
            set => _interfaceScale = Mathf.Clamp(value, MinInterfaceScale, MaxInterfaceScale);
        }
    }
}
