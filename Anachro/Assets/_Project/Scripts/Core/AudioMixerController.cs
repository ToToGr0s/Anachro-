using UnityEngine;
using UnityEngine.Audio;

namespace Anachronism.Core
{
    /// <summary>
    /// Applique les volumes du menu Options (PreferencesService) au mixer AM_Main, au démarrage et à chaque changement.
    /// Toute AudioSource du jeu doit sortir sur un groupe de ce mixer, sinon ces volumes ne la touchent pas.
    /// </summary>
    public sealed class AudioMixerController : MonoBehaviour
    {
        private const string MasterVolumeParameter = "MasterVolume";
        private const string MusicVolumeParameter = "MusicVolume";
        private const string SfxVolumeParameter = "SfxVolume";
        private const string VoiceVolumeParameter = "VoiceVolume";
        private const float MutedDecibels = -80f;
        private const float MinAudibleVolume = 0.0001f;

        [SerializeField] private AudioMixer _mixer;

        private void OnEnable() => PreferencesService.Changed += OnPreferencesChanged;

        private void OnDisable() => PreferencesService.Changed -= OnPreferencesChanged;

        // AudioMixer.SetFloat est ignoré dans Awake : premier passage dans Start.
        private void Start() => OnPreferencesChanged();

        private void OnPreferencesChanged()
        {
            SetVolume(MasterVolumeParameter, PreferencesService.MasterVolume);
            SetVolume(MusicVolumeParameter, PreferencesService.MusicVolume);
            SetVolume(SfxVolumeParameter, PreferencesService.EffectsVolume);
            SetVolume(VoiceVolumeParameter, PreferencesService.VoiceVolume);
        }

        // L'oreille perçoit le volume de façon logarithmique : un curseur linéaire en dB serait presque muet sur la moitié de sa course.
        private void SetVolume(string parameter, float volume) =>
            _mixer.SetFloat(parameter, volume > MinAudibleVolume ? 20f * Mathf.Log10(volume) : MutedDecibels);
    }
}
