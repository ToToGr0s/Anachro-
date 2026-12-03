using System;
using System.Collections.Generic;
using Anachronism.Core;
using FishNet.Connection;
using FishNet.Object;
using FishNet.Transporting;
using Steamworks;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Anachronism.Network
{
    /// <summary>
    /// Vocal de proximité (T10), sur l'avatar. Voix captée et compressée par Steam (SteamUser), envoyée à l'hôte, qui ne
    /// la relaie qu'aux joueurs à portée (un client modifié n'entend pas toute la carte), jouée en 3D sur l'avatar.
    /// Aucun indicateur de parole (règle réseau 9). Sans Steam (partie locale Tugboat), pas de voix.
    /// Push-to-talk (touche V) ou activation vocale : Steam ne renvoie de données que quand on parle.
    /// </summary>
    public sealed class ProximityVoice : NetworkBehaviour
    {
        private const string PushToTalkPrefKey = "Anachro.Voice.PushToTalk";
        // Bornes de la RPC (toute RPC client → serveur est hostile) : taille d'un paquet et cadence.
        private const int MaxPacketBytes = 8192;
        // Un message non fiable doit tenir dans un paquet du transport (~1 Ko Tugboat, ~1,2 Ko Steam) : au-delà (voix
        // accumulée après une saccade), il part en fiable, que FishNet sait découper.
        private const int MaxUnreliableBytes = 1000;
        private const float MaxPacketsPerSecond = 30f;
        // Envoi groupé : 10 paquets par seconde, assez court pour ne pas s'entendre en retard.
        private const float SendInterval = 0.1f;

        // Côté hôte : les avatars qui peuvent écouter, pour trouver ceux à portée sans chercher dans la scène.
        private static readonly List<ProximityVoice> ServerVoices = new List<ProximityVoice>();

        [Tooltip("Source 3D de la voix (enfant à hauteur de tête).")]
        [SerializeField] private AudioSource _audioSource;

        private readonly byte[] _captureBuffer = new byte[MaxPacketBytes];
        private readonly byte[] _compressedBuffer = new byte[MaxPacketBytes];
        private readonly object _ringLock = new object();
        private byte[] _pcmBuffer;
        private float[] _ring;
        private int _ringRead;
        private int _ringCount;
        private uint _sampleRate;
        private bool _isRecording;
        private float _nextSendTime;
        private float _packetBudget = MaxPacketsPerSecond;
        private float _lastPacketTime;
        private ProximityVoice _originServer;
        private bool _voiceActive;
        private float _voiceActiveTimeout;
        private Texture2D _dotTexture;

        /// <summary>Préférence du joueur (menu options d'Olivier, O10) : vrai = parler en maintenant V, faux = activation vocale.</summary>
        public static bool IsPushToTalk
        {
            get => PlayerPrefs.GetInt(PushToTalkPrefKey, 1) == 1;
            set => PlayerPrefs.SetInt(PushToTalkPrefKey, value ? 1 : 0);
        }

        private static bool IsSteamReady => SteamService.Instance != null && SteamService.Instance.IsInitialized;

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
            if (IsOwner && _isRecording && IsSteamReady)
                SteamUser.StopVoiceRecording();
            _isRecording = false;
        }

        /// <summary>
        /// Hôte : la voix de ce joueur sort à la position d'un autre avatar (null = la sienne). Prévu pour la prison de
        /// Célian (C06) : un fugitif capturé parle depuis l'endroit voulu, à portée de ceux qui y sont.
        /// </summary>
        [Server]
        public void SetVoiceOriginServer(ProximityVoice origin) => _originServer = origin == this ? null : origin;

        private void Update()
        {
            if (!IsOwner || !IsSteamReady)
            {
                if (IsOwner && !IsSteamReady)
                    Debug.LogWarning("[Voice] Steam pas prêt, micro désactivé");
                return;
            }

            Keyboard keyboard = Keyboard.current;
            bool wantsToTalk = !IsVoiceMuted(MatchManager.Instance)
                && (!IsPushToTalk || (keyboard != null && keyboard.vKey.isPressed));
            if (wantsToTalk != _isRecording)
            {
                if (wantsToTalk)
                {
                    SteamUser.StartVoiceRecording();
                    Debug.Log("[Voice] Micro ON (push-to-talk=" + IsPushToTalk + ")");
                }
                else
                {
                    SteamUser.StopVoiceRecording();
                    Debug.Log("[Voice] Micro OFF");
                }
                _isRecording = wantsToTalk;
            }

            // Steam rend encore la fin de la phrase juste après l'arrêt : on continue de lire même sans enregistrer.
            if (Time.unscaledTime < _nextSendTime)
                return;
            _nextSendTime = Time.unscaledTime + SendInterval;

            if (SteamUser.GetAvailableVoice(out uint available) != EVoiceResult.k_EVoiceResultOK || available == 0)
                return;
            if (SteamUser.GetVoice(true, _captureBuffer, (uint)_captureBuffer.Length, out uint written) != EVoiceResult.k_EVoiceResultOK
                || written == 0)
                return;

            Debug.Log($"[Voice] Envoi {written} octets au serveur");
            _voiceActive = true;
            _voiceActiveTimeout = Time.unscaledTime + 0.3f;
            VoiceServerRpc(new ArraySegment<byte>(_captureBuffer, 0, (int)written), ChannelFor((int)written));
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

                Debug.Log($"[Voice] Hôte relaie {data.Count} octets vers {listenerConnection.ClientId}");
                origin.TargetPlayVoice(listenerConnection, data, ChannelFor(data.Count));
            }
        }

        [TargetRpc]
        private void TargetPlayVoice(NetworkConnection listener, ArraySegment<byte> data, Channel channel = Channel.Unreliable)
        {
            if (!IsSteamReady || _ring == null || data.Count > _compressedBuffer.Length)
                return;

            Buffer.BlockCopy(data.Array, data.Offset, _compressedBuffer, 0, data.Count);
            EVoiceResult result = SteamUser.DecompressVoice(_compressedBuffer, (uint)data.Count, _pcmBuffer, (uint)_pcmBuffer.Length,
                out uint bytes, _sampleRate);
            if (result != EVoiceResult.k_EVoiceResultOK)
                return;

            // PCM 16 bits mono, petit-boutiste. Tampon plein (retard qui s'accumule) : les plus vieux échantillons sautent.
            int samples = (int)bytes / 2;
            lock (_ringLock)
            {
                for (int i = 0; i < samples; i++)
                {
                    float sample = (short)(_pcmBuffer[i * 2] | (_pcmBuffer[i * 2 + 1] << 8)) / 32768f;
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
            if (!IsSteamReady || _audioSource == null)
                return;

            _sampleRate = SteamUser.GetVoiceOptimalSampleRate();
            _pcmBuffer = new byte[_sampleRate * 2];
            _ring = new float[_sampleRate];

            MatchManager match = MatchManager.Instance;
            _audioSource.maxDistance = match != null ? match.VoiceRange : MatchPresetTable.DefaultVoiceRange;
            _audioSource.clip = AudioClip.Create("Voix", (int)_sampleRate, 1, (int)_sampleRate, true, OnAudioRead);
            _audioSource.loop = true;
            _audioSource.Play();
        }

        private void OnGUI()
        {
            if (!IsOwner)
                return;

            if (_voiceActive && Time.unscaledTime > _voiceActiveTimeout)
                _voiceActive = false;

            if (_dotTexture == null)
            {
                _dotTexture = new Texture2D(1, 1);
                _dotTexture.SetPixel(0, 0, Color.white);
                _dotTexture.Apply();
            }

            Color color = _voiceActive ? Color.green : (_isRecording ? new Color(1f, 0.5f, 0f) : Color.red);
            GUI.color = color;
            GUI.DrawTexture(new Rect(Screen.width / 2f - 8f, 12f, 16f, 16f), _dotTexture);
            GUI.color = Color.white;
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
