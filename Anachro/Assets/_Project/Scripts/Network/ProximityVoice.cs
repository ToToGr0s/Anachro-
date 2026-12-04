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
        // Une trame Opus de 20 ms à 24 kbit/s fait ~60 octets (pics VBR ~150) : plus large, un client modifié ferait
        // relayer du bruit à tout le monde. Reste sous la limite du canal non fiable (pas de renvoi qui bloque).
        private const int MaxPacketBytes = 250;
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
        private bool _hasEncoderFailed;
        private string _failedMicDevice;

        // Relay (server)
        private float _packetBudget = MaxPacketsPerSecond;
        private float _lastPacketTime;
        private ProximityVoice _originServer;

        // Playback (client) : une voix par locuteur (clé = ClientId), lue sur le thread audio.
        private readonly object _streamsLock = new object();
        private Dictionary<int, VoiceStream> _streams;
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
            StopPlayback();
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

            // Nouveau micro ou retour au lobby : l'encodeur repart de zéro, sans trame entamée.
            (_encoder as IDisposable)?.Dispose();
            _encoder = null;
            _frameFill = 0;
        }

        private void Update()
        {
            if (!IsOwner)
                return;

            MatchManager match = MatchManager.Instance;
            bool shouldCapture = !IsVoiceMuted(match);

            // Encodeur en échec : pas de relance à chaque frame, seulement quand le joueur change de micro.
            if (_hasEncoderFailed && MicDevice != _failedMicDevice)
                _hasEncoderFailed = false;

            // Démarrer / couper le micro selon la phase de jeu.
            if (shouldCapture && _micClip == null && !_hasEncoderFailed)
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
                int bytes;
                try
                {
                    bytes = _encoder.Encode(_frameBuffer, OpusFrameSamples, _sendBuffer, _sendBuffer.Length);
                }
                catch (Exception e)
                {
                    // Sinon l'erreur reviendrait à chaque frame : micro coupé jusqu'au prochain changement de micro.
                    Debug.LogError($"[ProximityVoice] Encodage Opus impossible, micro coupé : {e.Message}");
                    _hasEncoderFailed = true;
                    _failedMicDevice = MicDevice;
                    StopCapture();
                    return;
                }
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

                origin.TargetPlayVoice(listenerConnection, Owner.ClientId, data);
            }
        }

        // speakerId : plusieurs voix peuvent sortir du même avatar (prison C06). Opus garde un état entre les trames :
        // chaque voix a son décodeur et son tampon, mixés à la lecture.
        [TargetRpc]
        private void TargetPlayVoice(NetworkConnection listener, int speakerId, ArraySegment<byte> data,
            Channel channel = Channel.Unreliable)
        {
            if (_streams == null || _decodeBuffer == null || data.Count == 0)
                return;

            VoiceStream stream;
            lock (_streamsLock)
            {
                if (!_streams.TryGetValue(speakerId, out stream))
                {
                    stream = new VoiceStream(OpusCodecFactory.CreateDecoder(CaptureRate, 1), CaptureRate);
                    _streams.Add(speakerId, stream);
                }
            }

            // L'hôte ne relit pas l'Opus : un client modifié peut envoyer n'importe quoi, le décodeur ne doit pas planter.
            // Décodeur utilisé seulement ici (thread principal) : décodage hors verrou.
            int samples;
            try
            {
                samples = stream.Decoder.Decode(new ReadOnlySpan<byte>(data.Array, data.Offset, data.Count), _decodeBuffer,
                    _decodeBuffer.Length, false);
            }
            catch (Exception)
            {
                return;
            }

            lock (_streamsLock)
                stream.Write(_decodeBuffer, samples);
        }

        // Choix de Théo : pas de vocal de proximité au lobby. Écran de fin et capturé : gardé.
        // Sans MatchManager (test rapide en éditeur), la voix reste active.
        private static bool IsVoiceMuted(MatchManager match) => match != null && match.Phase == GamePhase.Lobby;

        private void StartPlayback()
        {
            if (_audioSource == null)
                return;

            lock (_streamsLock)
                _streams = new Dictionary<int, VoiceStream>();
            _decodeBuffer = new float[MaxDecodedSamples];

            MatchManager match = MatchManager.Instance;
            _audioSource.maxDistance = match != null ? match.VoiceRange : MatchPresetTable.DefaultVoiceRange;
            _audioSource.volume = OutputVolume;
            _audioSource.clip = AudioClip.Create("Voix", CaptureRate, 1, CaptureRate, true, OnAudioRead);
            _audioSource.loop = true;
            _audioSource.Play();
        }

        private void StopPlayback()
        {
            lock (_streamsLock)
            {
                if (_streams == null)
                    return;
                foreach (VoiceStream stream in _streams.Values)
                    (stream.Decoder as IDisposable)?.Dispose();
                _streams = null;
            }
        }

        // Thread audio : on mixe les voix, du silence quand personne ne parle.
        private void OnAudioRead(float[] data)
        {
            Array.Clear(data, 0, data.Length);
            lock (_streamsLock)
            {
                if (_streams == null)
                    return;
                foreach (VoiceStream stream in _streams.Values)
                    stream.MixInto(data, MaxPlaybackLagSamples);
            }

            for (int i = 0; i < data.Length; i++)
                data[i] = Mathf.Clamp(data[i], -1f, 1f);
        }

        /// <summary>Voix d'un locuteur côté écoute : son décodeur Opus et son tampon. Accès au tampon sous verrou.</summary>
        private sealed class VoiceStream
        {
            private readonly float[] _ring;
            private int _read;
            private int _count;

            public VoiceStream(IOpusDecoder decoder, int capacity)
            {
                Decoder = decoder;
                _ring = new float[capacity];
            }

            public IOpusDecoder Decoder { get; }

            // Tampon plein (retard qui s'accumule) : les plus vieux échantillons sautent.
            public void Write(float[] samples, int count)
            {
                for (int i = 0; i < count; i++)
                {
                    _ring[(_read + _count) % _ring.Length] = samples[i];
                    if (_count < _ring.Length)
                        _count++;
                    else
                        _read = (_read + 1) % _ring.Length;
                }
            }

            public void MixInto(float[] output, int maxLagSamples)
            {
                // Retard accumulé (rafale réseau, image lente) : on saute les plus vieux échantillons pour revenir au direct.
                // Mesuré par rapport au bloc demandé, dont Unity choisit la taille.
                int excess = _count - (output.Length + maxLagSamples);
                if (excess > 0)
                {
                    _read = (_read + excess) % _ring.Length;
                    _count -= excess;
                }

                int available = Mathf.Min(_count, output.Length);
                for (int i = 0; i < available; i++)
                {
                    output[i] += _ring[_read];
                    _read = (_read + 1) % _ring.Length;
                }
                _count -= available;
            }
        }
    }
}
