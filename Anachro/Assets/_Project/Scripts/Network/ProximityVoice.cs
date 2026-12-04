using System;
using System.Collections.Generic;
using FishNet.Connection;
using FishNet.Object;
using FishNet.Transporting;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Anachronism.Network
{
    /// <summary>
    /// Vocal de proximité sur l'avatar. Voix captée par Unity Microphone (choix du device en jeu), envoyée à l'hôte en
    /// PCM 16 bits 16 kHz, relayée aux joueurs à portée, jouée en 3D sur l'avatar source.
    /// Aucun indicateur de parole (règle réseau 9). Réglages (MicDevice, OutputVolume, IsPushToTalk) exposés pour l'UI.
    /// </summary>
    public sealed class ProximityVoice : NetworkBehaviour
    {
        private const string PushToTalkPrefKey = "Anachro.Voice.PushToTalk";
        private const string MicDevicePrefKey = "Anachro.Voice.MicDevice";
        private const string VolumePrefKey = "Anachro.Voice.Volume";
        // Bornes de la RPC (toute RPC client → serveur est hostile) : taille d'un paquet et cadence.
        private const int MaxPacketBytes = 8192;
        private const int MaxUnreliableBytes = 1000;
        private const float MaxPacketsPerSecond = 30f;
        // Envoi groupé : 20 paquets par seconde pour limiter le délai (~50 ms de buffering).
        private const float SendInterval = 0.05f;
        private const int CaptureRate = 16000;
        private const int MicLoopLengthSec = 1;
        private const float VoiceActivationThreshold = 0.01f;

        // Côté hôte : les avatars qui peuvent écouter, pour trouver ceux à portée sans chercher dans la scène.
        private static readonly List<ProximityVoice> ServerVoices = new List<ProximityVoice>();

        [Tooltip("Source 3D de la voix (enfant à hauteur de tête).")]
        [SerializeField] private AudioSource _audioSource;

        // Capture (owner)
        private AudioClip _micClip;
        private string _activeMicDevice;
        private string _micDeviceOnStart;
        private int _micReadPos;
        private float[] _clipBuffer;
        private byte[] _sendBuffer;
        private float _nextSendTime;

        // Relay (server)
        private float _packetBudget = MaxPacketsPerSecond;
        private float _lastPacketTime;
        private ProximityVoice _originServer;

        // Playback (client)
        private readonly object _ringLock = new object();
        private float[] _ring;
        private int _ringRead;
        private int _ringCount;

        /// <summary>Préférence du joueur (menu options d'Olivier, O10) : vrai = parler en maintenant V, faux = activation vocale.</summary>
        public static bool IsPushToTalk
        {
            get => PlayerPrefs.GetInt(PushToTalkPrefKey, 1) == 1;
            set => PlayerPrefs.SetInt(PushToTalkPrefKey, value ? 1 : 0);
        }

        public static string MicDevice
        {
            get => PlayerPrefs.GetString(MicDevicePrefKey, "");
            set => PlayerPrefs.SetString(MicDevicePrefKey, value ?? "");
        }

        public static float OutputVolume
        {
            get => PlayerPrefs.GetFloat(VolumePrefKey, 1f);
            set => PlayerPrefs.SetFloat(VolumePrefKey, Mathf.Clamp01(value));
        }

        public override void OnStartServer()
        {
            base.OnStartServer();
            ServerVoices.Add(this);
        }

        public override void OnStopServer()
        {
            base.OnStopServer();
            ServerVoices.Remove(this);
        }

        public override void OnStartClient()
        {
            base.OnStartClient();
            // Aussi sur son propre avatar : on ne s'y entend jamais (l'hôte ne renvoie pas la voix à son auteur), mais la
            // voix d'un capturé peut en sortir (SetVoiceOriginServer).
            StartPlayback();
        }

        public override void OnStopClient()
        {
            base.OnStopClient();
            StopCapture();
        }

        /// <summary>
        /// Hôte : la voix de ce joueur sort à la position d'un autre avatar (null = la sienne). Prévu pour la prison de
        /// Célian (C06) : un fugitif capturé parle depuis l'endroit voulu, à portée de ceux qui y sont.
        /// </summary>
        [Server]
        public void SetVoiceOriginServer(ProximityVoice origin) => _originServer = origin == this ? null : origin;

        private void StartCapture()
        {
            StopCapture();

            string[] devices = Microphone.devices;
            if (devices.Length == 0)
                return;

            string wanted = MicDevice;
            _micDeviceOnStart = wanted;
            string device = null;

            if (!string.IsNullOrEmpty(wanted))
            {
                foreach (string d in devices)
                {
                    if (d == wanted) { device = d; break; }
                }
            }
            // device null → Microphone.Start(null) utilise le micro par défaut du système.

            _micClip = Microphone.Start(device, true, MicLoopLengthSec, CaptureRate);
            if (_micClip == null)
                return;
            _activeMicDevice = device;
            _micReadPos = 0;
            _clipBuffer = new float[CaptureRate * MicLoopLengthSec];
            _sendBuffer = new byte[MaxPacketBytes];
        }

        private void StopCapture()
        {
            if (_micClip != null)
            {
                Microphone.End(_activeMicDevice);
                Destroy(_micClip);
                _micClip = null;
            }
        }

        private void Update()
        {
            if (!IsOwner)
                return;

            MatchManager match = MatchManager.Instance;
            bool shouldCapture = !IsVoiceMuted(match);

            // Démarrer / couper le micro selon la phase de jeu.
            if (shouldCapture && _micClip == null)
                StartCapture();
            else if (!shouldCapture && _micClip != null)
                StopCapture();

            // Redémarrer si le joueur a changé de micro dans les réglages.
            if (_micClip != null && MicDevice != _micDeviceOnStart)
            {
                StopCapture();
                if (shouldCapture)
                    StartCapture();
            }

            if (_micClip == null)
                return;

            Keyboard keyboard = Keyboard.current;
            bool wantsToTalk = !IsPushToTalk || (keyboard != null && keyboard.vKey.isPressed);
            if (!wantsToTalk)
                return;

            if (Time.unscaledTime < _nextSendTime)
                return;
            _nextSendTime = Time.unscaledTime + SendInterval;

            int micPos = Microphone.GetPosition(_activeMicDevice);
            int totalSamples = _micClip.samples;
            int samplesToRead = micPos - _micReadPos;
            if (samplesToRead < 0)
                samplesToRead += totalSamples;
            if (samplesToRead == 0)
                return;

            // Lire le clip entier, ne traiter que les nouveaux échantillons.
            _micClip.GetData(_clipBuffer, 0);

            // En activation vocale, ignorer le silence.
            if (!IsPushToTalk)
            {
                float peak = 0f;
                for (int i = 0; i < samplesToRead; i++)
                {
                    float abs = Mathf.Abs(_clipBuffer[(_micReadPos + i) % totalSamples]);
                    if (abs > peak) peak = abs;
                }
                if (peak < VoiceActivationThreshold)
                {
                    _micReadPos = micPos;
                    return;
                }
            }

            // Si trop d'échantillons accumulés (saccade), garder les plus récents.
            int maxSamples = MaxPacketBytes / 2;
            int startOffset = 0;
            if (samplesToRead > maxSamples)
            {
                startOffset = samplesToRead - maxSamples;
                samplesToRead = maxSamples;
            }

            int byteCount = samplesToRead * 2;
            for (int i = 0; i < samplesToRead; i++)
            {
                float sample = _clipBuffer[(_micReadPos + startOffset + i) % totalSamples];
                short pcm = (short)(Mathf.Clamp(sample, -1f, 1f) * 32767f);
                _sendBuffer[i * 2] = (byte)(pcm & 0xFF);
                _sendBuffer[i * 2 + 1] = (byte)((pcm >> 8) & 0xFF);
            }
            _micReadPos = micPos;

            VoiceServerRpc(new ArraySegment<byte>(_sendBuffer, 0, byteCount), ChannelFor(byteCount));
        }

        // RequireOwnership (par défaut) : on ne parle qu'avec sa propre voix. Taille et cadence bornées.
        [ServerRpc]
        private void VoiceServerRpc(ArraySegment<byte> data, Channel channel = Channel.Unreliable)
        {
            if (data.Count == 0 || data.Count > MaxPacketBytes)
                return;

            // Re-vérifié ici : le client a déjà coupé son micro, mais un client modifié peut envoyer quand même.
            MatchManager match = MatchManager.Instance;
            if (IsVoiceMuted(match))
                return;

            float now = Time.unscaledTime;
            _packetBudget = Mathf.Min(MaxPacketsPerSecond, _packetBudget + (now - _lastPacketTime) * MaxPacketsPerSecond);
            _lastPacketTime = now;
            if (_packetBudget < 1f)
                return;
            _packetBudget -= 1f;

            float range = match != null ? match.VoiceRange : MatchPresetTable.DefaultVoiceRange;
            ProximityVoice origin = _originServer != null ? _originServer : this;
            Vector3 from = origin.transform.position;
            float rangeSqr = range * range;
            bool speakerCaptured = match != null && match.IsCapturedVillainServer(Owner);

            foreach (ProximityVoice listener in ServerVoices)
            {
                NetworkConnection listenerConnection = listener.Owner;
                if (listener == this || listenerConnection == null || !listenerConnection.IsActive)
                    continue;
                if ((listener.transform.position - from).sqrMagnitude > rangeSqr || !origin.Observers.Contains(listenerConnection))
                    continue;

                // Un capturé ne parle qu'avec son équipe, et n'entend que son équipe.
                if (match != null && (speakerCaptured || match.IsCapturedVillainServer(listenerConnection)))
                {
                    if (match.GetRoleServer(Owner) != match.GetRoleServer(listenerConnection))
                        continue;
                }

                origin.TargetPlayVoice(listenerConnection, data, ChannelFor(data.Count));
            }
        }

        [TargetRpc]
        private void TargetPlayVoice(NetworkConnection listener, ArraySegment<byte> data, Channel channel = Channel.Unreliable)
        {
            if (_ring == null || data.Count < 2)
                return;

            // PCM 16 bits mono, petit-boutiste. Tampon plein (retard qui s'accumule) : les plus vieux échantillons sautent.
            int samples = data.Count / 2;
            lock (_ringLock)
            {
                for (int i = 0; i < samples; i++)
                {
                    int offset = data.Offset + i * 2;
                    float sample = (short)(data.Array[offset] | (data.Array[offset + 1] << 8)) / 32768f;
                    int write = (_ringRead + _ringCount) % _ring.Length;
                    _ring[write] = sample;
                    if (_ringCount < _ring.Length)
                        _ringCount++;
                    else
                        _ringRead = (_ringRead + 1) % _ring.Length;
                }
            }
        }

        // Choix de Théo : pas de vocal de proximité au lobby. Écran de fin et capturé : gardé.
        // Sans MatchManager (test rapide en éditeur), la voix reste active.
        private static bool IsVoiceMuted(MatchManager match) => match != null && match.Phase == GamePhase.Lobby;

        private static Channel ChannelFor(int bytes) => bytes <= MaxUnreliableBytes ? Channel.Unreliable : Channel.Reliable;

        private void StartPlayback()
        {
            if (_audioSource == null)
                return;

            _ring = new float[CaptureRate];

            MatchManager match = MatchManager.Instance;
            _audioSource.maxDistance = match != null ? match.VoiceRange : MatchPresetTable.DefaultVoiceRange;
            _audioSource.volume = OutputVolume;
            _audioSource.clip = AudioClip.Create("Voix", CaptureRate, 1, CaptureRate, true, OnAudioRead);
            _audioSource.loop = true;
            _audioSource.Play();
        }

        // Thread audio : on vide le tampon, du silence quand personne ne parle.
        private void OnAudioRead(float[] data)
        {
            lock (_ringLock)
            {
                for (int i = 0; i < data.Length; i++)
                {
                    if (_ringCount > 0)
                    {
                        data[i] = _ring[_ringRead];
                        _ringRead = (_ringRead + 1) % _ring.Length;
                        _ringCount--;
                    }
                    else
                    {
                        data[i] = 0f;
                    }
                }
            }
        }
    }
}
