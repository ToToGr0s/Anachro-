using System.Collections.Generic;
using FishNet;
using UnityEngine;
using UnityEngine.AI;

namespace Anachronism.Gameplay
{
    // Sur la racine de l'avatar, à côté de sa CapsuleCollider. Chez l'hôte seulement (les PNJ sont à lui, IA serveur) :
    // - un PNJ qui arrive sur un joueur est dévié autour de lui (il ne fonce pas dessus sans fin) ;
    // - un PNJ trop près d'un joueur est écarté à l'horizontale (NavMeshAgent.Move), en douceur.
    // Leur NetworkTransform diffuse le résultat à tous ; le client n'envoie rien, la position du joueur suffit.
    // Côté joueur, CharacterMovement s'arrête au contact du PNJ (on ne le traverse pas) et ne se laisse jamais pousser :
    // marcher vers un PNJ le fait reculer, un PNJ coincé contre un mur bloque simplement le joueur.
    // Choix validé par Théo : écart assumé à la règle réseau 5 (les PNJ se poussent, les joueurs non).
    [RequireComponent(typeof(CapsuleCollider))]
    public class PlayerNpcPusher : MonoBehaviour
    {
        private readonly Collider[] _overlaps = new Collider[16];
        // Agent de chaque PNJ déjà croisé : GetComponentInParent une seule fois par PNJ, pas à chaque image.
        private readonly Dictionary<Collider, NavMeshAgent> _agents = new Dictionary<Collider, NavMeshAgent>();

        private CapsuleCollider _capsule;
        private PlayerControllerSettings _settings;
        private int _characterMask;

        private void Awake()
        {
            _capsule = GetComponent<CapsuleCollider>();
            // Mêmes réglages que le déplacement du joueur : pas de deuxième référence à brancher dans le prefab.
            CharacterMovement movement = GetComponentInChildren<CharacterMovement>(true);
            _settings = movement != null ? movement.Settings : null;
            int characterLayer = LayerMask.NameToLayer("Character");
            if (_settings == null || characterLayer < 0)
            {
                Debug.LogError("PlayerNpcPusher : CharacterMovement (réglages) ou couche « Character » introuvable, le joueur ne pousse pas les PNJ.", this);
                enabled = false;
                return;
            }
            _characterMask = 1 << characterLayer;

            AddNavMeshObstacle();
        }

        // L'évitement des agents contourne aussi les obstacles du NavMesh : un premier écart, de loin. Obstacle mobile sans
        // découpe (carving) : le NavMesh ne change pas. Ajouté ici, sans toucher au prefab ni au code des PNJ.
        private void AddNavMeshObstacle()
        {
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
            if (!InstanceFinder.IsServerStarted)
                return;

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

                if (!TryGetGap(center, radius, npc, out Vector3 away, out float gap))
                    continue;

                if (gap < steerDistance + reach)
                    SteerAround(agent, away);

                // Plus près que la portée : on l'écarte, limité à une vitesse de marche pour rester fluide.
                if (gap < reach)
                    agent.Move(away * Mathf.Min(reach - gap, maxPush));
            }
        }

        // Retire de la vitesse du PNJ la part qui va vers le joueur : il glisse autour de lui au lieu de lui foncer
        // dessus. De face, pile vers le joueur, on la tourne sur le côté (toujours le même pour ce PNJ).
        private static void SteerAround(NavMeshAgent agent, Vector3 away)
        {
            Vector3 velocity = agent.velocity;
            float inward = -Vector3.Dot(velocity, away);
            if (inward <= 0f)
                return;

            Vector3 slide = velocity + away * inward;
            if (slide.sqrMagnitude < inward * inward * 0.01f)
            {
                Vector3 side = Vector3.Cross(Vector3.up, away);
                if (Vector3.Dot(side, agent.desiredVelocity) < 0f)
                    side = -side;
                slide = side * inward;
            }
            agent.velocity = slide;
        }

        // Direction horizontale du joueur vers le PNJ et espace libre entre leurs deux bords (négatif s'ils se chevauchent).
        private static bool TryGetGap(Vector3 playerCenter, float playerRadius, CapsuleCollider npc, out Vector3 away, out float gap)
        {
            Transform npcTransform = npc.transform;
            Vector3 npcScale = npcTransform.lossyScale;
            float npcRadius = npc.radius * Mathf.Max(npcScale.x, npcScale.z);
            Vector3 npcCenter = npcTransform.position + npcTransform.rotation * Vector3.Scale(npc.center, npcScale);

            away = npcCenter - playerCenter;
            away.y = 0f;
            float distance = away.magnitude;
            gap = distance - playerRadius - npcRadius;
            if (distance < 0.0001f)
                return false;

            away /= distance;
            return true;
        }

        private NavMeshAgent GetAgent(Collider npc)
        {
            if (!_agents.TryGetValue(npc, out NavMeshAgent agent))
            {
                agent = npc.GetComponentInParent<NavMeshAgent>();
                _agents[npc] = agent;
            }
            return agent;
        }
    }
}
