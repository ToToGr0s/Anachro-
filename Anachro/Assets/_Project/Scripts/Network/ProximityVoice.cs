using System;
using System.Collections.Generic;
using Concentus;
using Concentus.Enums;
using FishNet.Connection;
using FishNet.Object;
using FishNet.Transporting;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Anachronism.Network
{
    /// <summary>
    /// Vocal de proximité sur l'avatar. Voix captée par Unity Microphone (choix du device en jeu), compressée en Opus
    /// 16 kHz (Concentus, C# pur), envoyée à l'hôte, relayée aux joueurs à portée, jouée en 3D sur l'avatar source.
    /// Aucun indicateur de parole (règle réseau 9). Réglages (MicDevice, OutputVolume, IsPushToTalk) exposés pour l'UI.
    /// </summary>
    public sealed class ProximityVoice : NetworkBehaviour
    {
        private const string PushToTalkPrefKey = "Anachro.Voice.PushToTalk";
        private const string MicDevicePrefKey = "Anachro.Voice.MicDevice";
        private const string VolumePrefKey = "Anachro.Voice.Volume";
        // Bornes de la RPC (toute RPC client → serveur est hostile) : taille d'un paquet et cadence.
        // Sous la limite du canal non fiable : un paquet perdu ne bloque jamais les suivants (pas de renvoi).
        private const int MaxPacketBytes = 1000;
        // Une trame Opus par paquet : 50 paquets/s en parole continue, marge pour les rafales après une image lente.
        private const float MaxPacketsPerSecond = 75f;
        // Le micro est relu 20 fois par seconde ; les trames complètes partent aussitôt.
        private const float SendInterval = 0.05f;
        private const int CaptureRate = 16000;
        // Trame Opus de 20 ms : la taille standard pour la voix, ~60 octets à 24 kbit/s (contre 640 en PCM brut).
        private const int OpusFrameSamples = CaptureRate / 50;
        private const int OpusBitrate = 24000;
        // Concentus est du C# pur : complexité moyenne pour ne pas charger le thread principal.
        private const int OpusComplexity = 5;
        // Sortie du décodeur : la trame Opus la plus longue (60 ms) ; au-delà le paquet est rejeté.
        private const int MaxDecodedSamples = CaptureRate * 60 / 1000;
        // Au-delà, le retard de capture (image lente) est jeté plutôt qu'envoyé en retard.
        private const int MaxSendBacklogSamples = CaptureRate / 10;
        // Retard toléré côté écoute en plus du bloc que lit Unity ; le surplus est jeté pour rattraper le direct.
        private const int MaxPlaybackLagSamples = CaptureRate / 10;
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
        private IOpusEncoder _encoder;
        private float[] _frameBuffer;
        private int _frameFill;

        // Relay (server)
        private float _packetBudget = MaxPacketsPerSecond;
        private float _lastPacketTime;
        private ProximityVoice _originServer;

        // Playback (client)
        private readonly object _ringLock = new object();
        private float[] _ring;
        private int _ringRead;
        private int _ringCount;
        private IOpusDecoder _decoder;
        private float[] _decodeBuffer;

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
            _frameBuffer = new float[OpusFrameSamples];
            _frameFill = 0;
            _encoder = OpusCodecFactory.CreateEncoder(CaptureRate, 1, OpusApplication.OPUS_APPLICATION_VOIP);
            _encoder.Bitrate = OpusBitrate;
            _encoder.Complexity = OpusComplexity;
            _encoder.SignalType = OpusSignal.OPUS_SIGNAL_VOICE;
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
            {
                // À l'appui sur V, partir du présent : ce qui a été dit avant ne s'ajoute pas en retard.
                _micReadPos = Microphone.GetPosition(_activeMicDevice);
                _frameFill = 0;
                return;
            }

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
                    _frameFill = 0;
                    return;
                }
            }

            // Si trop d'échantillons accumulés (saccade), garder les plus récents.
            int startOffset = 0;
            if (samplesToRead > MaxSendBacklogSamples)
            {
                startOffset = samplesToRead - MaxSendBacklogSamples;
                samplesToRead = MaxSendBacklogSamples;
            }

            // Une trame Opus de 20 ms par paquet ; le reste attend l'envoi suivant.
            for (int i = 0; i < samplesToRead; i++)
            {
                _frameBuffer[_frameFill++] = Mathf.Clamp(_clipBuffer[(_micReadPos + startOffset + i) % totalSamples], -1f, 1f);
                if (_frameFill < OpusFrameSamples)
                    continue;

                _frameFill = 0;
                int bytes = _encoder.Encode(_frameBuffer, OpusFrameSamples, _sendBuffer, _sendBuffer.Length);
                if (bytes > 0)
                    VoiceServerRpc(new ArraySegment<byte>(_sendBuffer, 0, bytes));
            }
            _micReadPos = micPos;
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

                origin.TargetPlayVoice(listenerConnection, data);
            }
        }

        [TargetRpc]
        private void TargetPlayVoice(NetworkConnection listener, ArraySegment<byte> data, Channel channel = Channel.Unreliable)
        {
            if (_ring == null || _decoder == null || data.Count == 0)
                return;

            // L'hôte ne relit pas l'Opus : un client modifié peut envoyer n'importe quoi, le décodeur ne doit pas planter.
            int samples;
            try
            {
                samples = _decoder.Decode(new ReadOnlySpan<byte>(data.Array, data.Offset, data.Count), _decodeBuffer,
                    _decodeBuffer.Length, false);
            }
            catch (Exception)
            {
                return;
            }

            // Tampon plein (retard qui s'accumule) : les plus vieux échantillons sautent.
            lock (_ringLock)
            {
                for (int i = 0; i < samples; i++)
                {
                    int write = (_ringRead + _ringCount) % _ring.Length;
                    _ring[write] = _decodeBuffer[i];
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

        private void StartPlayback()
        {
            if (_audioSource == null)
                return;

            _ring = new float[CaptureRate];
            _decoder = OpusCodecFactory.CreateDecoder(CaptureRate, 1);
            _decodeBuffer = new float[MaxDecodedSamples];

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
                // Retard accumulé (rafale réseau, image lente) : on saute les plus vieux échantillons pour revenir au direct.
                // Mesuré par rapport au bloc demandé, dont Unity choisit la taille.
                int excess = _ringCount - (data.Length + MaxPlaybackLagSamples);
                if (excess > 0)
                {
                    _ringRead = (_ringRead + excess) % _ring.Length;
                    _ringCount -= excess;
                }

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
