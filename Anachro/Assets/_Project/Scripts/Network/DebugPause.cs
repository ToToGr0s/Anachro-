using System.Collections.Generic;
using Anachronism.Npc;
using UnityEngine;
using UnityEngine.AI;

namespace Anachronism.Network
{
    /// <summary>
    /// Pause de debug (F7, builds de dev, hôte seulement) : tout s'arrête sauf les joueurs, qui bougent, tirent et posent.
    /// - Temps de la partie (chrono, minuterie cachée de la chasse, barre) : MatchManager, synchronisé chez tout le monde.
    /// - PNJ : figés chez l'hôte, qui fait tourner leur IA ; les clients les voient immobiles par le NetworkTransform.
    /// Les PNJ sont gelés de l'extérieur (composants Unity seulement) : le code PNJ d'Olivier n'est pas touché.
    /// </summary>
    public static class DebugPause
    {
        private readonly struct FrozenNpc
        {
            public readonly NavMeshAgent Agent;
            public readonly bool WasStopped;
            public readonly Animator[] Animators;
            // Vitesse de lecture propre à chaque skin (NpcSkin) : remise telle quelle à la reprise.
            public readonly float[] AnimatorSpeeds;

            public FrozenNpc(NavMeshAgent agent, bool wasStopped, Animator[] animators, float[] animatorSpeeds)
            {
                Agent = agent;
                WasStopped = wasStopped;
                Animators = animators;
                AnimatorSpeeds = animatorSpeeds;
            }
        }

        private static readonly List<FrozenNpc> FrozenNpcs = new List<FrozenNpc>();
        private static NpcDestinationManager _frozenManager;
        private static bool _wasManagerEnabled;
        private static bool _areNpcsFrozen;

        /// <summary>Pause en cours. Chez un client, seul le temps de la partie (MatchManager) le dit.</summary>
        public static bool IsPaused
        {
            get
            {
                MatchManager match = MatchManager.Instance;
                return match != null && match.IsSpawned ? match.IsDebugPaused : _areNpcsFrozen && HostTools.IsHost;
            }
        }

        /// <summary>Met en pause ou relance. Faux hors build de dev ou si ce poste n'est pas l'hôte.</summary>
        public static bool TryToggle()
        {
            if (!Debug.isDebugBuild || !HostTools.IsHost)
                return false;

            bool isPaused = !IsPaused;
            MatchManager match = MatchManager.Instance;
            if (match != null && match.IsServerInitialized)
                match.DebugSetPaused(isPaused);

            if (isPaused)
                FreezeNpcs();
            else
                ReleaseNpcs();
            return true;
        }

        // Cherchés à l'appui sur F7, jamais dans Update (règle de code 1). Un PNJ apparu pendant la pause n'est pas gelé.
        private static void FreezeNpcs()
        {
            ReleaseNpcs();

            // Sans sa boucle, les PNJ ne reçoivent plus d'ordre et leurs minuteries (réaction, pause, blocage) s'arrêtent.
            _frozenManager = Object.FindAnyObjectByType<NpcDestinationManager>();
            if (_frozenManager != null)
            {
                _wasManagerEnabled = _frozenManager.enabled;
                _frozenManager.enabled = false;
            }

            foreach (NpcAgent npc in Object.FindObjectsByType<NpcAgent>(FindObjectsSortMode.None))
            {
                NavMeshAgent agent = npc.Agent;
                if (agent == null || !agent.isActiveAndEnabled || !agent.isOnNavMesh)
                    continue;

                Animator[] animators = agent.GetComponentsInChildren<Animator>();
                var speeds = new float[animators.Length];
                for (int i = 0; i < animators.Length; i++)
                {
                    speeds[i] = animators[i].speed;
                    animators[i].speed = 0f;
                }

                FrozenNpcs.Add(new FrozenNpc(agent, agent.isStopped, animators, speeds));
                agent.isStopped = true;
                agent.velocity = Vector3.zero;
            }

            _areNpcsFrozen = true;
        }

        private static void ReleaseNpcs()
        {
            foreach (FrozenNpc npc in FrozenNpcs)
            {
                // Retiré pendant la pause (despawn, fin de partie, map déchargée).
                if (npc.Agent != null && npc.Agent.isActiveAndEnabled && npc.Agent.isOnNavMesh)
                    npc.Agent.isStopped = npc.WasStopped;
                for (int i = 0; i < npc.Animators.Length; i++)
                {
                    if (npc.Animators[i] != null)
                        npc.Animators[i].speed = npc.AnimatorSpeeds[i];
                }
            }

            FrozenNpcs.Clear();
            // La boucle ne repart que si elle tournait : elle s'arrête seule à la fin de la partie.
            if (_frozenManager != null && _wasManagerEnabled)
                _frozenManager.enabled = true;
            _frozenManager = null;
            _areNpcsFrozen = false;
        }

        // Domain reload désactivé dans ce projet : l'état survivrait d'un Play à l'autre.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnPlay()
        {
            FrozenNpcs.Clear();
            _frozenManager = null;
            _wasManagerEnabled = false;
            _areNpcsFrozen = false;
        }
    }
}
