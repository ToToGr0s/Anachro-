using System;
using UnityEngine;

namespace Anachronism.Core
{
    /// <summary>
    /// Réglages du joueur (menu Options) : gardés en mémoire, appliqués dès qu'ils changent, relus de settings.json au
    /// lancement. Save() écrit le fichier ; le menu l'appelle après chaque changement.
    /// </summary>
    public static class GameSettings
    {
        private static SettingsData _data = new();

        /// <summary>Un réglage a changé (à sauvegarder).</summary>
        public static event Action Changed;

        /// <summary>settings.json vient d'être écrit.</summary>
        public static event Action Saved;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Load()
        {
            _data = SettingsStore.LoadSettings();
            QualitySettings.vSyncCount = _data.IsVSync ? 1 : 0;
            ApplySavedDisplay();
        }

        public static void Save()
        {
            SettingsStore.SaveSettings(_data);
            Saved?.Invoke();
        }

        public static bool IsFullScreen
        {
            get => _data.IsFullScreen;
            set
            {
                _data.IsFullScreen = value;
                Screen.fullScreenMode = ToMode(value);
                Changed?.Invoke();
            }
        }

        public static void SetResolution(int width, int height)
        {
            _data.ResolutionWidth = width;
            _data.ResolutionHeight = height;
            Screen.SetResolution(width, height, ToMode(_data.IsFullScreen));
            Changed?.Invoke();
        }

        public static bool IsVSync
        {
            get => _data.IsVSync;
            set
            {
                _data.IsVSync = value;
                QualitySettings.vSyncCount = value ? 1 : 0;
                Changed?.Invoke();
            }
        }

        public static float MasterVolume
        {
            get => _data.MasterVolume;
            set
            {
                _data.MasterVolume = value;
                Changed?.Invoke();
            }
        }

        public static float MusicVolume
        {
            get => _data.MusicVolume;
            set
            {
                _data.MusicVolume = value;
                Changed?.Invoke();
            }
        }

        public static float EffectsVolume
        {
            get => _data.EffectsVolume;
            set
            {
                _data.EffectsVolume = value;
                Changed?.Invoke();
            }
        }

        public static float VoiceVolume
        {
            get => _data.VoiceVolume;
            set
            {
                _data.VoiceVolume = value;
                Changed?.Invoke();
            }
        }

        public static string MicrophoneDevice
        {
            get => _data.MicrophoneDevice;
            set
            {
                _data.MicrophoneDevice = value;
                Changed?.Invoke();
            }
        }

        public static bool IsPushToTalk
        {
            get => _data.IsPushToTalk;
            set
            {
                _data.IsPushToTalk = value;
                Changed?.Invoke();
            }
        }

        public static float MicrophoneGain
        {
            get => _data.MicrophoneGain;
            set
            {
                _data.MicrophoneGain = value;
                Changed?.Invoke();
            }
        }

        /// <summary>Multiplicateur du joueur, appliqué à la sensibilité de base du SO PlayerControllerSettings.</summary>
        public static float MouseSensitivity
        {
            get => _data.MouseSensitivity;
            set
            {
                _data.MouseSensitivity = value;
                Changed?.Invoke();
            }
        }

        public static bool IsInvertY
        {
            get => _data.IsInvertY;
            set
            {
                _data.IsInvertY = value;
                Changed?.Invoke();
            }
        }

        // TODO (Olivier) : appliquer l'échelle à AnachroPanelSettings (étape accessibilité).
        public static float InterfaceScale
        {
            get => _data.InterfaceScale;
            set
            {
                _data.InterfaceScale = value;
                Changed?.Invoke();
            }
        }

        // Les instances de test sont lancées avec -screen-width/-screen-height : leur taille de fenêtre passe avant.
        private static void ApplySavedDisplay()
        {
            if (Application.isEditor || HasScreenArguments())
                return;

            Resolution native = Screen.currentResolution;
            int width = _data.ResolutionWidth > 0 ? _data.ResolutionWidth : native.width;
            int height = _data.ResolutionHeight > 0 ? _data.ResolutionHeight : native.height;
            Screen.SetResolution(width, height, ToMode(_data.IsFullScreen));
        }

        private static bool HasScreenArguments()
        {
            foreach (string argument in Environment.GetCommandLineArgs())
            {
                if (argument.StartsWith("-screen-", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static FullScreenMode ToMode(bool isFullScreen) =>
            isFullScreen ? FullScreenMode.FullScreenWindow : FullScreenMode.Windowed;
    }
}
