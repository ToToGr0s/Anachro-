using System.Collections.Generic;
using FishNet;
using UnityEngine;
using UnityEngine.AI;

namespace Anachronism.Gameplay
{
    // Sur la racine de l'avatar, à côté de sa CapsuleCollider. Là où tournent les PNJ (l'hôte, ou hors ligne) :
    // - un PNJ qui arrive sur un joueur est dévié autour de lui (il ne fonce pas dessus sans fin) ;
    // - un PNJ trop près d'un joueur est écarté à l'horizontale (NavMeshAgent.Move), en douceur.
    // Leur NetworkTransform diffuse le résultat à tous ; le client n'envoie rien, la position du joueur suffit.
    // Côté joueur, CharacterMovement s'arrête au contact du PNJ (on ne le traverse pas) et ne se laisse jamais pousser :
    // marcher vers un PNJ le fait reculer, un PNJ coincé contre un mur bloque simplement le joueur.
    // Écart assumé à la règle réseau 5 (les PNJ se poussent, les joueurs non) : décision de Théo pour la tâche
    // « Pousser les personnages », voir la description de la PR.
    // Mouvement client-autoritaire (règle réseau 8) : un client qui falsifie sa position peut écarter des PNJ, mais
    // jamais plus vite que la vitesse max de poussée (NpcMaxPushSpeedFactor).
    [RequireComponent(typeof(CapsuleCollider))]
    public class PlayerNpcPusher : MonoBehaviour
    {
        private const float Epsilon = 0.0001f; // distance considérée comme nulle
        // Vitesse restante (au carré, en part de la vitesse vers le joueur) sous laquelle le PNJ arrive « de face » :
        // moins de 10 % de côté, on le tourne franchement sur le côté (voir SteerAround).
        private const float HeadOnRatioSqr = 0.01f;
        private const int NpcBufferSize = 32;

        // Large : foule dense autour du joueur. S'il est plein, des PNJ seraient ignorés : signalé une fois (voir Update).
        private readonly Collider[] _overlaps = new Collider[NpcBufferSize];
        // Agent de chaque PNJ déjà croisé : GetComponentInParent une seule fois par PNJ, pas à chaque image.
        private readonly Dictionary<Collider, NavMeshAgent> _agents = new Dictionary<Collider, NavMeshAgent>();
        private const int MaxAgentCacheSize = 256;

        // Poussées demandées pour chaque PNJ pendant cette image, tous joueurs confondus, appliquées une seule fois en
        // LateUpdate. Additionnées en vecteurs : deux joueurs de part et d'autre s'annulent (le PNJ reste coincé entre eux
        // au lieu d'être poussé à travers l'un), deux joueurs du même côté ne le projettent pas (total borné).
        // Partagé entre les avatars, vidé après application (pas de fuite, même sans rechargement de domaine).
        private static readonly Dictionary<NavMeshAgent, Vector3> PendingPushes = new Dictionary<NavMeshAgent, Vector3>();
        // Vitesse max de la dernière demande : la même pour tous, car tous les avatars partagent le même asset
        // PlayerControllerSettings. Si les rôles avaient un jour des réglages différents, la borne serait à revoir.
        private static float _pendingMaxPush;
        private static int _appliedFrame = -1;

        // Rechargement de domaine désactivé dans ce projet : sans ça, une poussée en attente survivrait d'un Play à l'autre.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            PendingPushes.Clear();
            _pendingMaxPush = 0f;
            _appliedFrame = -1;
        }

        private CapsuleCollider _capsule;
        private PlayerControllerSettings _settings;
        private int _characterMask;
        private bool _hasObstacle;
        private bool _hasWarnedFullBuffer;

        // Les PNJ ne bougent que là où tourne leur IA : chez l'hôte, ou hors ligne (aucun réseau démarré, sandbox).
        // Un client connecté ne fait rien : il n'a pas d'agent actif. Pendant sa connexion (client pas encore démarré),
        // ceci est vrai un court instant : l'obstacle peut alors être ajouté chez lui, sans effet (aucun agent à éviter).
        // Sans NetworkManager dans la scène (sandbox), InstanceFinder écrirait un log à chaque appel : on le teste d'abord.
        private static bool RunsNpcs => FishNet.Managing.NetworkManager.Instances.Count == 0
            || InstanceFinder.IsServerStarted || !InstanceFinder.IsClientStarted;

        private void Awake()
        {
            _capsule = GetComponent<CapsuleCollider>();
            int characterLayer = LayerMask.NameToLayer("Character");
            if (characterLayer < 0)
            {
                Debug.LogError("PlayerNpcPusher : couche « Character » introuvable, le joueur ne pousse pas les PNJ.", this);
                enabled = false;
                return;
            }
            _characterMask = 1 << characterLayer;
        }

        /// <summary>Appelé par CharacterMovement juste après l'ajout : mêmes réglages que le déplacement du joueur, sans
        /// référence à brancher dans le prefab ni recherche dans la hiérarchie. Sans réglages, rien n'est poussé.</summary>
        public void Init(PlayerControllerSettings settings)
        {
            _settings = settings;
            if (_settings == null)
                Debug.LogError("PlayerNpcPusher : PlayerControllerSettings manquant, le joueur ne pousse pas les PNJ.", this);
        }

        // L'évitement des agents contourne aussi les obstacles du NavMesh : un premier écart, de loin. Obstacle mobile sans
        // découpe (carving) : le NavMesh ne change pas. Ajouté la première fois qu'on fait tourner les PNJ (hôte ou hors
        // ligne), pas sur les clients qui n'en ont pas l'usage, et sans toucher au prefab ni au code des PNJ.
        private void AddNavMeshObstacle()
        {
            _hasObstacle = true;
            if (!TryGetComponent(out NavMeshObstacle obstacle))
                obstacle = gameObject.AddComponent<NavMeshObstacle>();

            obstacle.shape = NavMeshObstacleShape.Capsule;
            obstacle.center = _capsule.center;
            obstacle.radius = _capsule.radius;
            obstacle.height = _capsule.height;
            obstacle.carving = false;
        }

        private void OnDisable() => _agents.Clear();

        private void Update()
        {
            if (_settings == null || !RunsNpcs)
                return;

            if (!_hasObstacle)
                AddNavMeshObstacle();

            // Temps d'image et non ticks (règle réseau 6) : la poussée n'est qu'un lissage visuel côté hôte, pas une
            // règle de jeu ; elle ne fait que limiter un déplacement par image.
            float dt = Time.deltaTime;
            if (dt <= 0f)
                return;

            Transform body = transform;
            Vector3 scale = body.lossyScale;
            float radius = _capsule.radius * Mathf.Max(scale.x, scale.z);
            float height = Mathf.Max(_capsule.height * scale.y, radius * 2f);
            Vector3 center = body.position + body.rotation * Vector3.Scale(_capsule.center, scale);
            Vector3 half = Vector3.up * (height / 2f - radius);
            float feetY = center.y - height / 2f;
            // Réglages dans PlayerControllerSettings (section Personnages) : écart, contournement, vitesse max de poussée.
            float reach = _settings.NpcPushReach;
            float steerDistance = _settings.NpcSteerDistance;
            float maxPush = _settings.WalkSpeed * _settings.SprintMultiplier * _settings.NpcMaxPushSpeedFactor * dt;

            // Capsule élargie : le joueur s'arrête au contact (il ne chevauche jamais le PNJ chez lui), et le contournement
            // commence un peu avant. Triggers ignorés : notre capsule et celles des autres joueurs ne remontent pas.
            int count = Physics.OverlapCapsuleNonAlloc(center - half, center + half, radius + reach + steerDistance,
                _overlaps, _characterMask, QueryTriggerInteraction.Ignore);
            if (count == _overlaps.Length && !_hasWarnedFullBuffer)
            {
                _hasWarnedFullBuffer = true;
                Debug.LogWarning($"PlayerNpcPusher : plus de {_overlaps.Length} PNJ autour du joueur, certains ne sont pas écartés.", this);
            }

            for (int i = 0; i < count; i++)
            {
                if (!(_overlaps[i] is CapsuleCollider npc))
                    continue;

                // Joueur sur la tête du PNJ : il en glisse tout seul (CharacterMovement) ; pousser le PNJ ici le ferait
                // sauter de côté d'un coup.
                if (feetY > npc.bounds.center.y)
                    continue;

                NavMeshAgent agent = GetAgent(npc);
                if (agent == null || !agent.enabled || !agent.isOnNavMesh)
                    continue;

                GetNpcCircle(npc, out Vector3 npcCenter, out float npcRadius);
                if (!TryGetGap(center, radius, npcCenter, npcRadius, out Vector3 away, out float gap))
                    continue;

                if (gap < steerDistance + reach)
                    agent.velocity = SteerAround(agent.velocity, agent.desiredVelocity, away);

                // Plus près que la portée : on demande à l'écarter ; appliqué avec les autres joueurs en LateUpdate.
                Vector3 push = PushOffset(away, gap, reach, maxPush);
                if (push == Vector3.zero)
                    continue;

                PendingPushes.TryGetValue(agent, out Vector3 pending);
                PendingPushes[agent] = pending + push;
                _pendingMaxPush = maxPush;
            }
        }

        // Après tous les Update : le premier avatar applique les poussées de tous, une fois par image.
        private void LateUpdate()
        {
            if (_appliedFrame == Time.frameCount || PendingPushes.Count == 0)
                return;

            _appliedFrame = Time.frameCount;
            foreach (KeyValuePair<NavMeshAgent, Vector3> pending in PendingPushes)
            {
                NavMeshAgent agent = pending.Key;
                if (agent != null && agent.enabled && agent.isOnNavMesh)
                    agent.Move(CombinePushes(pending.Value, _pendingMaxPush));
            }
            PendingPushes.Clear();
        }

        /// <summary>Somme des poussées d'un PNJ, bornée à la vitesse max : opposées elles s'annulent. Fonction pure.</summary>
        public static Vector3 CombinePushes(Vector3 sum, float maxPush) => Vector3.ClampMagnitude(sum, maxPush);

        /// <summary>Vitesse du PNJ sans la part qui va vers le joueur : il glisse autour de lui au lieu de lui foncer
        /// dessus. De face, pile vers le joueur, elle est tournée sur le côté vers lequel il voulait aller.
        /// Fonction pure ; away = direction horizontale unitaire du joueur vers le PNJ.</summary>
        public static Vector3 SteerAround(Vector3 velocity, Vector3 desiredVelocity, Vector3 away)
        {
            float inward = -Vector3.Dot(velocity, away);
            if (inward <= 0f)
                return velocity;

            Vector3 slide = velocity + away * inward;
            if (slide.sqrMagnitude >= inward * inward * HeadOnRatioSqr)
                return slide;

            Vector3 side = Vector3.Cross(Vector3.up, away);
            if (Vector3.Dot(side, desiredVelocity) < 0f)
                side = -side;
            return side * inward;
        }

        /// <summary>Déplacement qui ramène le PNJ à « reach » du bord du joueur, borné à maxPush ; zéro s'il est assez loin.
        /// Fonction pure.</summary>
        public static Vector3 PushOffset(Vector3 away, float gap, float reach, float maxPush)
        {
            if (gap >= reach)
                return Vector3.zero;
            return away * Mathf.Min(reach - gap, maxPush);
        }

        /// <summary>Direction horizontale du joueur vers le PNJ et espace libre entre leurs bords (négatif s'ils se
        /// chevauchent). Faux s'ils sont pile l'un sur l'autre (pas de direction). Fonction pure.</summary>
        public static bool TryGetGap(Vector3 playerCenter, float playerRadius, Vector3 npcCenter, float npcRadius,
            out Vector3 away, out float gap)
        {
            away = npcCenter - playerCenter;
            away.y = 0f;
            float distance = away.magnitude;
            gap = distance - playerRadius - npcRadius;
            if (distance < Epsilon)
                return false;

            away /= distance;
            return true;
        }

        private static void GetNpcCircle(CapsuleCollider npc, out Vector3 center, out float radius)
        {
            Transform npcTransform = npc.transform;
            Vector3 npcScale = npcTransform.lossyScale;
            radius = npc.radius * Mathf.Max(npcScale.x, npcScale.z);
            center = npcTransform.position + npcTransform.rotation * Vector3.Scale(npc.center, npcScale);
        }

        private NavMeshAgent GetAgent(Collider npc)
        {
            // PNJ détruit depuis (respawn, fin de partie) : l'entrée est retirée et recherchée à nouveau.
            if (_agents.TryGetValue(npc, out NavMeshAgent agent))
            {
                if (agent != null)
                    return agent;
                _agents.Remove(npc);
            }

            // Pas mis en cache s'il n'a pas d'agent : seules de vraies entrées de PNJ restent. Vidé au-delà d'une taille
            // raisonnable (longue partie, PNJ remplacés) : il se reremplit au fil des contacts.
            agent = npc.GetComponentInParent<NavMeshAgent>();
            if (agent != null)
            {
                if (_agents.Count >= MaxAgentCacheSize)
                    _agents.Clear();
                _agents[npc] = agent;
            }
            return agent;
        }
    }
}
