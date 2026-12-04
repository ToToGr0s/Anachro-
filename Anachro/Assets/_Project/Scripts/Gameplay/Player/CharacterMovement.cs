using System.Collections.Generic;
using UnityEngine;

namespace Anachronism.Gameplay
{
    // Controleur de personnage 100% manuel: pas de Rigidbody, pas de CharacterController.
    // Gravite, saut, collisions (collide-and-slide), pentes et marches sont geres ici.
    // Les deux roles ont le meme deplacement (GDD 2.3): le role n'est pas connu de ce script.
    // TODO (Theo) : mouvement client-autoritaire, n'executer que pour l'owner (IsOwner) une fois FishNet importe.
    // Peut vivre sur un enfant « Controller » : il déplace alors _body (la racine du joueur, qui porte la CapsuleCollider).
    public class CharacterMovement : MonoBehaviour
    {
        [SerializeField] private PlayerControllerSettings _settings;
        [Tooltip("Racine du joueur : l'objet déplacé, qui porte la CapsuleCollider et la caméra. Vide = cet objet.")]
        [SerializeField] private Transform _body;

        private const float SkinWidth = 0.03f;           // marge gardee entre la capsule et les surfaces
        private const float GroundProbeDistance = 0.06f; // en dessous de cette distance, on est "au sol"
        private const float MaxDeltaTime = 0.05f;        // evite de traverser le decor apres un gros lag
        private const int MaxSlideIterations = 4;
        private const float Epsilon = 0.0001f;           // longueur (ou longueur au carre) consideree comme nulle
        private const float MinStepRise = 0.01f;         // marche plus basse : pas la peine de soulever le joueur
        // Deux joueurs qui se chevauchent s'ecartent chacun de cette part : a deux, ils se separent completement.
        private const float PlayerSeparationShare = 0.5f;
        private const int OverlapBufferSize = 16;
        private const int CharacterHitBufferSize = 16;

        // Large : au milieu d'un groupe de PNJ, le sol pouvait sortir des 8 premiers et n'était plus repoussé.
        private readonly Collider[] _overlaps = new Collider[OverlapBufferSize];
        // Joueur ou non, pour chaque capsule de personnage déjà croisée : TryGetComponent une seule fois par collider.
        private readonly Dictionary<Collider, bool> _isPlayerCache = new Dictionary<Collider, bool>();
        // Au-delà, le cache est vidé (PNJ détruits, avatars repartis) : il se reremplit au fil des contacts.
        private const int MaxPlayerCacheSize = 128;
        // Résultats des casts sur les personnages (plusieurs, pour écarter les triggers qui ne sont pas des corps).
        private readonly RaycastHit[] _characterHits = new RaycastHit[CharacterHitBufferSize];
        private bool _hasWarnedFullBuffer;

        private CapsuleCollider _capsule;
        // Décor : tout sauf la couche Character. Les personnages (joueurs, PNJ) sont testés à part : ils bloquent le
        // joueur, mais un PNJ ne le pousse jamais (c'est l'hôte qui écarte le PNJ, PlayerNpcPusher).
        private int _worldMask = ~0;
        // Couche Character (0 si absente). Les joueurs y ont une capsule trigger, d'où QueryTriggerInteraction.Collide.
        private int _characterMask;
        private Transform _cameraTransform;
        private Vector3 _cameraBaseLocalPosition;
        private float _cameraOffsetY; // decalage visuel de la camera (<= 0 apres une montee), ramene vers 0 en douceur

        private Vector3 _movementInput;
        private bool _jumpRequested;
        private bool _isSprinting;
        private bool _isRunning; // course demandee ET en mouvement (sert aux effets de camera)
        private float _verticalVelocity;
        private bool _isGrounded;
        private bool _isLocked;

        public bool IsGrounded => _isGrounded;
        public bool IsSprinting => _isRunning;
        /// <summary>Regles de deplacement, relues par l'hote pour verifier les positions envoyees (MovementValidator).</summary>
        public PlayerControllerSettings Settings => _settings;

        private float Radius => _capsule.radius * Mathf.Max(_body.lossyScale.x, _body.lossyScale.z);
        private float Height => Mathf.Max(_capsule.height * _body.lossyScale.y, Radius * 2f);

        private void Awake()
        {
            if (_settings == null)
            {
                Debug.LogError("CharacterMovement: PlayerControllerSettings manquant.", this);
                enabled = false;
                return;
            }

            if (_body == null)
                _body = transform;

            int characterLayer = LayerMask.NameToLayer("Character");
            if (characterLayer >= 0)
            {
                _worldMask = ~(1 << characterLayer);
                _characterMask = 1 << characterLayer;
            }
            else
            {
                Debug.LogError("CharacterMovement: couche « Character » introuvable (Project Settings > Tags and Layers) : les joueurs se traversent et les PNJ sont traités comme le décor.", this);
            }

            _capsule = _body.GetComponent<CapsuleCollider>();
            if (_capsule == null)
            {
                Debug.LogError("CharacterMovement: CapsuleCollider manquante sur le corps du joueur.", this);
                enabled = false;
                return;
            }

            // Taille de la capsule : celle du prefab, rien n'est imposé ici.
            // Trigger: nos propres requetes (qui ignorent les triggers) ne tapent jamais dans notre capsule
            _capsule.isTrigger = true;

            // Poussée des PNJ (PlayerNpcPusher) ajoutée par code sur la racine, à côté de la capsule : rien à brancher dans
            // le prefab du joueur. Elle sert aussi de repère « ceci est un joueur » (voir IsPlayer).
            // Réglages donnés directement : PlayerNpcPusher n'a rien à chercher, où que soit ce script par rapport au corps.
            if (!_body.TryGetComponent(out PlayerNpcPusher pusher))
                pusher = _body.gameObject.AddComponent<PlayerNpcPusher>();
            pusher.Init(_settings);

            Camera cam = _body.GetComponentInChildren<Camera>();
            if (cam != null)
            {
                // Position de la caméra : celle du prefab. Le balancement de la marche part de là.
                _cameraTransform = cam.transform;
                _cameraBaseLocalPosition = _cameraTransform.localPosition;
            }
        }

        public void Move(Vector3 direction)
        {
            _movementInput = direction;
        }

        public void Jump()
        {
            if (_isLocked) return;

            _jumpRequested = true;
        }

        // Meme regle pour les deux roles: la course multiplie la vitesse de marche (PlayerControllerSettings.SprintMultiplier).
        public void SetSprinting(bool isSprinting)
        {
            _isSprinting = isSprinting;
        }

        // Domain reload desactive dans ce projet: sans ce reset, une course restee "appuyee" a la sortie du Play
        // serait encore active au Play suivant.
        private void OnDisable()
        {
            _isSprinting = false;
            _isRunning = false;
            _isLocked = false;
            _isPlayerCache.Clear();
        }

        // ---------- Geometrie de la capsule et requetes ----------

        private void GetCapsule(Vector3 position, out Vector3 bottomCenter, out Vector3 topCenter)
        {
            Vector3 center = position + _body.rotation * Vector3.Scale(_capsule.center, _body.lossyScale);
            float half = Height / 2f - Radius;
            bottomCenter = center + Vector3.down * half;
            topCenter = center + Vector3.up * half;
        }

        private bool CastCapsule(Vector3 position, Vector3 direction, float distance, out RaycastHit hit)
        {
            GetCapsule(position, out Vector3 bottom, out Vector3 top);
            bool hasHit = Physics.CapsuleCast(bottom, top, Radius, direction, out hit, distance, _worldMask, QueryTriggerInteraction.Ignore);

            // Personnages : obstacles comme le décor (on ne traverse ni joueur ni PNJ). Plusieurs résultats, pour écarter
            // ce qui n'est pas un corps (voir IsCharacterBody) sans masquer un vrai obstacle derrière.
            if (_characterMask == 0)
                return hasHit;

            int count = Physics.CapsuleCastNonAlloc(bottom, top, Radius, direction, _characterHits, distance, _characterMask,
                QueryTriggerInteraction.Collide);
            WarnIfFull(count, _characterHits.Length);
            for (int i = 0; i < count; i++)
            {
                RaycastHit character = _characterHits[i];
                // Déjà chevauché au départ (distance 0, point nul) : ignoré, comme le fait CapsuleCast. Notre propre
                // capsule en fait partie.
                if (character.distance <= 0f && character.point == Vector3.zero)
                    continue;
                if (character.collider == _capsule || !IsCharacterBody(character.collider))
                    continue;
                if (hasHit && character.distance >= hit.distance)
                    continue;

                hit = character;
                hasHit = true;
            }
            return hasHit;
        }

        // Corps d'un personnage : un joueur (repère explicite) ou un PNJ (capsule pleine). Un autre trigger posé un jour
        // sur la couche Character (zone, hitbox) ne doit pas bloquer le joueur.
        private bool IsCharacterBody(Collider other) => !other.isTrigger || IsPlayer(other);

        // Tampon plein : des personnages seraient ignorés en silence dans une foule. Signalé une seule fois.
        private void WarnIfFull(int count, int capacity)
        {
            if (count < capacity || _hasWarnedFullBuffer)
                return;
            _hasWarnedFullBuffer = true;
            Debug.LogWarning($"CharacterMovement: plus de {capacity} collisions autour du joueur, certaines sont ignorées.", this);
        }

        // Repère explicite d'un joueur : sa capsule porte PlayerNpcPusher (ajouté dans Awake sur tous les avatars, même
        // ceux des autres). Tout autre personnage de la couche Character est un PNJ. Ne dépend pas du réglage trigger.
        private bool IsPlayer(Collider other)
        {
            if (_isPlayerCache.TryGetValue(other, out bool isPlayer))
                return isPlayer;

            if (_isPlayerCache.Count >= MaxPlayerCacheSize)
                _isPlayerCache.Clear();
            isPlayer = other.TryGetComponent(out PlayerNpcPusher _);
            _isPlayerCache[other] = isPlayer;
            return isPlayer;
        }

        private bool IsCharacter(Collider other) => (_characterMask & (1 << other.gameObject.layer)) != 0;

        // Vrai si on touche un sol praticable. La normale du cast est fausse sur les aretes
        // (elle parait inclinee): on relit la vraie surface avec un rayon vertical.
        private bool ProbeGround(Vector3 position, float distance, out Vector3 normal, out float hitDistance)
        {
            normal = Vector3.up;
            hitDistance = 0f;
            if (!CastCapsule(position, Vector3.down, distance, out RaycastHit hit)) return false;
            // La tête d'un joueur ou d'un PNJ n'est pas un sol : on en glisse (voir SlideMove).
            if (IsCharacter(hit.collider)) return false;

            normal = hit.normal;
            if (Physics.Raycast(hit.point + Vector3.up * 0.1f, Vector3.down, out RaycastHit surface, 0.3f, _worldMask, QueryTriggerInteraction.Ignore))
                normal = surface.normal;

            hitDistance = hit.distance;
            return Vector3.Angle(normal, Vector3.up) <= _settings.MaxSlopeAngle;
        }

        // Si la capsule est deja dans une surface (apparition, teleportation), on la repousse dehors.
        // Les casts ignorent ce qui les chevauche au depart: sans ca on traverserait le decor.
        private void Depenetrate(ref Vector3 position)
        {
            for (int pass = 0; pass < 2; pass++)
            {
                GetCapsule(position, out Vector3 bottom, out Vector3 top);
                int count = Physics.OverlapCapsuleNonAlloc(bottom, top, Radius, _overlaps, _worldMask, QueryTriggerInteraction.Ignore);
                WarnIfFull(count, _overlaps.Length);
                if (count == 0) return;

                for (int i = 0; i < count; i++)
                {
                    Collider other = _overlaps[i];
                    if (Physics.ComputePenetration(_capsule, position, _body.rotation,
                            other, other.transform.position, other.transform.rotation,
                            out Vector3 direction, out float distance))
                    {
                        // + SkinWidth: pile contre la surface, les casts ne la detectent plus (le sol "disparait",
                        // la gravite s'accumule et le joueur reste enfonce). Avec la marge, il est pose normalement.
                        position += direction * (distance + SkinWidth);
                    }
                }
            }
        }

        // Déjà dans un PNJ (coincé entre deux joueurs, latence) : les casts ignorent ce qu'on chevauche, on le traverserait.
        // On retire du mouvement la part qui s'enfonce vers son centre, sans jamais nous déplacer (un PNJ ne pousse pas).
        private Vector3 HoldBackFromNpcs(Vector3 position, Vector3 move)
        {
            if (_characterMask == 0)
                return move;

            GetCapsule(position, out Vector3 bottom, out Vector3 top);
            int count = Physics.OverlapCapsuleNonAlloc(bottom, top, Radius, _overlaps, _characterMask, QueryTriggerInteraction.Collide);
            WarnIfFull(count, _overlaps.Length);
            for (int i = 0; i < count; i++)
            {
                Collider other = _overlaps[i];
                if (other == _capsule || IsPlayer(other))
                    continue;

                Vector3 toNpc = other.bounds.center - position;
                toNpc.y = 0f;
                if (toNpc.sqrMagnitude < Epsilon)
                    continue;

                toNpc.Normalize();
                float inward = Vector3.Dot(move, toNpc);
                if (inward > 0f)
                    move -= toNpc * inward;
            }
            return move;
        }

        // Deux joueurs qui se chevauchent (latence, apparition au même endroit) : chacun s'écarte de la moitié, à
        // l'horizontale, sur sa propre machine. Sans ça, les casts ignorant ce qui chevauche au départ, ils se
        // traverseraient. Les PNJ (capsule non trigger) sont laissés : ils ne poussent pas le joueur, l'hôte les écarte.
        private void SeparateFromPlayers(ref Vector3 position)
        {
            if (_characterMask == 0)
                return;

            GetCapsule(position, out Vector3 bottom, out Vector3 top);
            int count = Physics.OverlapCapsuleNonAlloc(bottom, top, Radius, _overlaps, _characterMask, QueryTriggerInteraction.Collide);
            WarnIfFull(count, _overlaps.Length);
            Vector3 separation = Vector3.zero;
            for (int i = 0; i < count; i++)
            {
                Collider other = _overlaps[i];
                if (other == _capsule || !IsPlayer(other))
                    continue;

                if (!Physics.ComputePenetration(_capsule, position, _body.rotation,
                        other, other.transform.position, other.transform.rotation,
                        out Vector3 direction, out float distance))
                    continue;

                direction.y = 0f;
                if (direction.sqrMagnitude < Epsilon)
                    continue;

                separation += direction.normalized * (distance * PlayerSeparationShare + SkinWidth);
            }

            // Par SlideMove, comme un déplacement normal : contre un mur, l'écart glisse le long au lieu d'entrer dedans.
            // Le joueur qu'on chevauche ne bloque pas ce cast (ignoré car chevauché au départ).
            if (separation != Vector3.zero)
                SlideMove(ref position, separation, false, false);
        }

        // ---------- Collisions: collide-and-slide ----------

        // Avance de "move" en glissant le long des surfaces touchees.
        // verticalPass: gravite/saut, on s'arrete sur un sol praticable au lieu de glisser dessus.
        private void SlideMove(ref Vector3 position, Vector3 move, bool allowStep, bool verticalPass)
        {
            for (int i = 0; i < MaxSlideIterations; i++)
            {
                float distance = move.magnitude;
                if (distance < Epsilon) return;
                Vector3 direction = move / distance;

                if (!CastCapsule(position, direction, distance + SkinWidth, out RaycastHit hit))
                {
                    position += move;
                    return;
                }

                float travel = Mathf.Clamp(hit.distance - SkinWidth, 0f, distance);
                position += direction * travel;
                Vector3 remaining = move - direction * travel;

                Vector3 normal = hit.normal;

                // Retombée sur la tête d'un personnage : on glisse sur le côté, à l'opposé de son axe. La chute devient
                // un glissement, qui grandit avec la gravité (pas « au sol » là-haut) : on tombe vite à côté.
                if (verticalPass && move.y < 0f && IsCharacter(hit.collider))
                {
                    Vector3 away = position - hit.collider.bounds.center;
                    away.y = 0f;
                    if (away.sqrMagnitude < Epsilon)
                        away = _body.forward; // pile au centre : n'importe quel côté
                    move = away.normalized * remaining.magnitude;
                    continue;
                }

                bool walkable = !IsCharacter(hit.collider) && Vector3.Angle(normal, Vector3.up) <= _settings.MaxSlopeAngle;

                if (walkable)
                {
                    if (verticalPass) return;                          // pose sur le sol
                    move = Vector3.ProjectOnPlane(remaining, normal);  // glisse le long de la pente
                    continue;
                }

                if (allowStep && !verticalPass && TryStepUp(ref position, remaining))
                {
                    move = remaining; // on a ete souleve, on continue d'avancer
                    continue;
                }

                move = SlideAlongSteep(remaining, normal);
            }
        }

        // Mur ou pente trop raide: on retire la part du mouvement qui va vers lui (pas de "grimpe")
        private Vector3 SlideAlongSteep(Vector3 remaining, Vector3 normal)
        {
            Vector3 flat = new Vector3(normal.x, 0f, normal.z);
            Vector3 horizontal = new Vector3(remaining.x, 0f, remaining.z);

            if (flat.sqrMagnitude > Epsilon)
            {
                flat.Normalize();
                float into = Vector3.Dot(horizontal, flat);
                if (into < 0f) horizontal -= into * flat;
            }

            float vertical = remaining.y;
            if (normal.y < 0f) return horizontal + Vector3.up * Mathf.Min(vertical, 0f); // plafond / surplomb
            if (vertical < 0f) return horizontal + Vector3.ProjectOnPlane(Vector3.up * vertical, normal); // glisse vers le bas
            return horizontal + Vector3.up * vertical;
        }

        // Souleve le joueur sur une marche basse. Le saut de hauteur est instantane pour la physique,
        // mais la camera le rattrape en douceur (voir _cameraOffsetY dans Update): effet de glisse.
        private bool TryStepUp(ref Vector3 position, Vector3 remaining)
        {
            Vector3 horizontal = new Vector3(remaining.x, 0f, remaining.z);
            float length = horizontal.magnitude;
            if (length < Epsilon) return false;
            Vector3 direction = horizontal / length;

            GetCapsule(position, out Vector3 bottom, out _);
            float feetY = bottom.y - Radius;

            // Hauteur du dessus de la marche, juste apres l'obstacle
            Vector3 origin = position + direction * (Radius + SkinWidth + 0.05f);
            origin.y = feetY + _settings.MaxStepHeight + 0.05f;
            if (!Physics.Raycast(origin, Vector3.down, out RaycastHit top, _settings.MaxStepHeight + 0.1f, _worldMask, QueryTriggerInteraction.Ignore)) return false;
            if (Vector3.Angle(top.normal, Vector3.up) > _settings.MaxSlopeAngle) return false;

            float rise = top.point.y - feetY + SkinWidth;
            if (rise <= MinStepRise || rise > _settings.MaxStepHeight + SkinWidth) return false;

            // Rien au-dessus de la tete
            if (CastCapsule(position, Vector3.up, rise + SkinWidth, out _)) return false;

            // Une fois souleve, la voie doit etre libre devant (sinon c'est un mur plus haut)
            Vector3 raised = position + Vector3.up * rise;
            if (CastCapsule(raised, direction, Mathf.Max(length, 0.05f) + SkinWidth, out _)) return false;

            position = raised;
            return true;
        }

        // ---------- Boucle principale ----------

        private void Update()
        {
            float dt = Mathf.Min(Time.deltaTime, MaxDeltaTime);
            if (dt <= 0f) return;

            Vector3 position = _body.position;
            float heightBeforePush = position.y;
            Depenetrate(ref position);
            SeparateFromPlayers(ref position);
            // Repousse vers le haut (apparition dans le sol): la vitesse de chute accumulee n'a plus de sens
            if (position.y > heightBeforePush + 0.001f && _verticalVelocity < 0f)
                _verticalVelocity = 0f;

            // Pas "au sol" tant qu'on monte (sinon un saut est annule a haute frequence d'images)
            bool onGround = ProbeGround(position, GroundProbeDistance, out Vector3 groundNormal, out _) && _verticalVelocity <= 0f;
            bool wasOnGround = onGround;

            bool jumped = false;
            if (_jumpRequested && onGround)
            {
                _verticalVelocity = _settings.JumpSpeed;
                onGround = false;
                jumped = true;
            }
            _jumpRequested = false;

            // 1) Deplacement horizontal (relatif a l'orientation du joueur, la souris tourne le corps)
            Vector3 raw = _isLocked ? Vector3.zero : _movementInput;
            Vector3 input = Vector3.ClampMagnitude(new Vector3(raw.x, 0f, raw.z), 1f);
            Vector3 direction = _body.right * input.x + _body.forward * input.z;
            _isRunning = _isSprinting && direction.sqrMagnitude > Epsilon;
            if (direction.sqrMagnitude > Epsilon)
            {
                float currentSpeed = _isSprinting ? _settings.WalkSpeed * _settings.SprintMultiplier : _settings.WalkSpeed;
                float amount = currentSpeed * dt * direction.magnitude;
                Vector3 move = onGround
                    ? Vector3.ProjectOnPlane(direction, groundNormal).normalized * amount // suit la pente
                    : direction.normalized * amount;
                move = HoldBackFromNpcs(position, move);
                SlideMove(ref position, move, onGround, false);
            }

            // 2) Gravite et saut (vitesse verticale geree a la main)
            if (onGround) _verticalVelocity = 0f;
            else _verticalVelocity += _settings.Gravity * dt;

            if (Mathf.Abs(_verticalVelocity) > 0f)
                SlideMove(ref position, Vector3.up * (_verticalVelocity * dt), false, true);

            // 3) Sol apres le mouvement
            bool grounded = ProbeGround(position, GroundProbeDistance, out _, out _);
            if (grounded && _verticalVelocity > 0f) grounded = false; // on monte encore
            if (grounded) _verticalVelocity = Mathf.Min(_verticalVelocity, 0f);

            // 4) Colle au sol: descente de marche ou de pente (la camera glisse vers le bas)
            if (!grounded && wasOnGround && !jumped && _verticalVelocity <= 0f)
            {
                if (ProbeGround(position, _settings.MaxStepHeight + SkinWidth, out _, out float hitDistance))
                {
                    float drop = Mathf.Max(0f, hitDistance - SkinWidth);
                    position += Vector3.down * drop;
                    _verticalVelocity = 0f;
                    grounded = true;
                }
            }

            // Glisse: quand on marche au sol, la camera ne suit pas les changements de hauteur d'un coup
            // (marches, rebords, pentes). Elle les rattrape en douceur. En l'air (saut, chute): aucun lissage.
            if (grounded && wasOnGround && !jumped)
                _cameraOffsetY -= position.y - _body.position.y;

            _isGrounded = grounded;
            _body.position = position;
            UpdateCameraSmoothing(dt);
        }

        private void UpdateCameraSmoothing(float dt)
        {
            _cameraOffsetY = Mathf.Clamp(_cameraOffsetY, -0.6f, 0.6f);
            _cameraOffsetY = Mathf.Lerp(_cameraOffsetY, 0f, 1f - Mathf.Exp(-_settings.StepSmoothing * dt));
            if (_cameraTransform != null)
                _cameraTransform.localPosition = _cameraBaseLocalPosition + Vector3.up * _cameraOffsetY;
        }

        /// <summary>Déplacement instantané (bureau ↔ carte, demandé par l'hôte). MouseLook relit l'orientation du corps.</summary>
        public void Teleport(Vector3 position, Quaternion rotation)
        {
            _body.SetPositionAndRotation(position, rotation);
            _verticalVelocity = 0f;
            _cameraOffsetY = 0f;
            _jumpRequested = false;
        }

        // Immobilise le joueur (pose d'un objet) ; le regard reste libre.
        public void SetMovementLocked(bool isLocked)
        {
            _isLocked = isLocked;
            if (isLocked)
                _jumpRequested = false;
        }
    }
}
