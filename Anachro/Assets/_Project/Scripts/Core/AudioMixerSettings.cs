using UnityEngine;
using UnityEngine.Audio;

namespace Anachronism.Core
{
    /// <summary>
    /// Applique les volumes du menu Options (GameSettings) au mixer AM_Main, au démarrage et à chaque changement.
    /// Toute AudioSource du jeu doit sortir sur un groupe de ce mixer, sinon ces volumes ne la touchent pas.
    /// </summary>
    public sealed class AudioMixerSettings : MonoBehaviour
    {
        private const string MasterVolumeParameter = "MasterVolume";
        private const string MusicVolumeParameter = "MusicVolume";
        private const string SfxVolumeParameter = "SfxVolume";
        private const string VoiceVolumeParameter = "VoiceVolume";
        private const float MutedDecibels = -80f;
        private const float MinAudibleVolume = 0.0001f;

        [SerializeField] private AudioMixer _mixer;

        private void OnEnable() => GameSettings.Changed += Apply;

        private void OnDisable() => GameSettings.Changed -= Apply;

        // AudioMixer.SetFloat est ignoré dans Awake : premier passage dans Start.
        private void Start() => Apply();

        private void Apply()
        {
            SetVolume(MasterVolumeParameter, GameSettings.MasterVolume);
            SetVolume(MusicVolumeParameter, GameSettings.MusicVolume);
            SetVolume(SfxVolumeParameter, GameSettings.EffectsVolume);
            SetVolume(VoiceVolumeParameter, GameSettings.VoiceVolume);
        }

        // L'oreille perçoit le volume de façon logarithmique : un curseur linéaire en dB serait presque muet sur la moitié de sa course.
        private void SetVolume(string parameter, float volume) =>
            _mixer.SetFloat(parameter, volume > MinAudibleVolume ? 20f * Mathf.Log10(volume) : MutedDecibels);
    }
}
