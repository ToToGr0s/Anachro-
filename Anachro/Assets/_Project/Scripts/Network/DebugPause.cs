using System;
using System.Collections.Generic;
using Anachronism.Npc;
using UnityEngine;
using UnityEngine.AI;
using Object = UnityEngine.Object;

namespace Anachronism.Network
{
    /// <summary>
    /// Pause de debug (F7, builds de dev, hôte seulement) : tout s'arrête sauf les joueurs, qui bougent, tirent et posent.
    /// - Temps de la partie (chrono, minuterie cachée de la chasse, barre) : MatchManager, synchronisé chez tout le monde.
    /// - PNJ : figés chez l'hôte, qui fait tourner leur IA ; les clients les voient immobiles par le NetworkTransform.
    /// Les PNJ sont gelés de l'extérieur (composants Unity seulement) : le code PNJ d'Olivier n'est pas touché.
    /// Une nouvelle partie (lancement, « Rejouer ») met fin à la pause.
    /// État statique comme ShotDebugLog et RefusedRequests : outil de debug de l'hôte, pas un service du jeu.
    /// </summary>
    public static class DebugPause
    {
        private sealed class FrozenNpc
        {
            public readonly NavMeshAgent Agent;
            public readonly bool WasStopped;
            public readonly List<Animator> Animators = new List<Animator>();
            // Vitesse de lecture propre à chaque skin (NpcSkin) : remise telle quelle à la reprise.
            public readonly List<float> AnimatorSpeeds = new List<float>();

            public FrozenNpc(NavMeshAgent agent, bool wasStopped)
            {
                Agent = agent;
                WasStopped = wasStopped;
            }

            // Gèle aussi les Animators apparus depuis (nouveau skin : NpcSkin crée un nouveau modèle).
            public void FreezeAnimators()
            {
                foreach (Animator animator in Agent.GetComponentsInChildren<Animator>())
                {
                    if (Animators.Contains(animator))
                        continue;

                    Animators.Add(animator);
                    AnimatorSpeeds.Add(animator.speed);
                    animator.speed = 0f;
                }
            }
        }

        private static readonly Dictionary<NavMeshAgent, FrozenNpc> FrozenNpcs = new Dictionary<NavMeshAgent, FrozenNpc>();
        private static NpcDestinationManager _frozenManager;
        private static bool _wasManagerEnabled;
        private static bool _areNpcsFrozen;

        /// <summary>Pause en cours. Chez un client, seul le temps de la partie (MatchManager) le dit.</summary>
        public static bool IsPaused
        {
            get
            {
                MatchManager match = MatchManager.Instance;
                if (match != null && match.IsSpawned)
                    return match.IsDebugPaused;

                // Map quittée en pause : le gestionnaire des PNJ gelés n'existe plus, plus rien n'est en pause.
                return _areNpcsFrozen && _frozenManager != null && HostTools.IsHost;
            }
        }

        /// <summary>Met en pause ou relance. Faux hors build de dev ou si ce poste n'est pas l'hôte.</summary>
        public static bool TryToggle()
        {
            if (!Debug.isDebugBuild || !HostTools.IsHost)
                return false;

            SetPaused(!IsPaused);
            return true;
        }

        /// <summary>
        /// Fin de la pause sans F7 : nouvelle partie (MatchManager.StartMatch, hôte). Chez l'hôte, PhaseChanged arrive
        /// après coup (retour client du SyncVar) : la boucle des PNJ doit déjà tourner pour ajuster la foule au repérage.
        /// </summary>
        public static void Resume()
        {
            if (_areNpcsFrozen || IsPaused)
                SetPaused(false);
        }

        /// <summary>
        /// Commande de l'hôte sur les PNJ (recharger) : la boucle des PNJ refuse les ordres quand elle est coupée.
        /// Elle tourne le temps de la commande, puis tous les PNJ (les nouveaux compris) sont gelés à nouveau.
        /// </summary>
        public static void RunWithNpcsReleased(Action command)
        {
            if (!_areNpcsFrozen)
            {
                command();
                return;
            }

            ReleaseNpcs();
            try
            {
                command();
            }
            finally
            {
                FreezeNpcs();
            }
        }

        /// <summary>
        /// Appelé à chaque skin posé sur un PNJ (NetworkNpc). Chez l'hôte, un nouveau skin arrive après la commande
        /// (retour client du SyncVar) : sans ça, son nouvel Animator rejouerait la marche sur un PNJ figé.
        /// </summary>
        public static void OnNpcSkinApplied(NpcAgent npc)
        {
            if (!_areNpcsFrozen || npc == null || npc.Agent == null)
                return;

            if (FrozenNpcs.TryGetValue(npc.Agent, out FrozenNpc frozen))
                frozen.FreezeAnimators();
        }

        private static void SetPaused(bool isPaused)
        {
            MatchManager match = MatchManager.Instance;
            if (match != null && match.IsServerInitialized)
                match.DebugSetPaused(isPaused);

            if (isPaused)
                FreezeNpcs();
            else
                ReleaseNpcs();
        }

        // Cherchés à l'appui sur F7 ou à une commande, jamais dans Update (règle de code 1).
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
                if (agent == null || !agent.isActiveAndEnabled || !agent.isOnNavMesh || FrozenNpcs.ContainsKey(agent))
                    continue;

                var frozen = new FrozenNpc(agent, agent.isStopped);
                frozen.FreezeAnimators();
                FrozenNpcs.Add(agent, frozen);
                agent.isStopped = true;
                agent.velocity = Vector3.zero;
            }

            _areNpcsFrozen = true;
        }

        private static void ReleaseNpcs()
        {
            foreach (FrozenNpc npc in FrozenNpcs.Values)
            {
                // Retiré pendant la pause (despawn, fin de partie, map déchargée).
                if (npc.Agent != null && npc.Agent.isActiveAndEnabled && npc.Agent.isOnNavMesh)
                    npc.Agent.isStopped = npc.WasStopped;
                for (int i = 0; i < npc.Animators.Count; i++)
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
