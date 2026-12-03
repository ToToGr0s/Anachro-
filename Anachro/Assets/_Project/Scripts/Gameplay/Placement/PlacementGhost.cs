using System.Collections.Generic;
using UnityEngine;

namespace Anachronism.Gameplay
{
    // Apercu de l'objet a poser : le vrai mesh de la definition, vert si PlacementRules l'accepte, rouge sinon.
    // Le fantome vise le centre de la boite de pose (PlacementRules.PositionFor) et le rejoint en glissant ; il apparait
    // et disparait en fondu. Visuel seul, aucune regle ici : la pose part toujours du point vise, pas de la position lissee.
    public class PlacementGhost : MonoBehaviour
    {
        // Un modele de fantome par definition, cree une seule fois : Show est appele a chaque frame.
        private class GhostVisual
        {
            public GameObject Root;
            public Renderer[] Renderers;
            public Material[][] ValidSlots;
            public Material[][] InvalidSlots;
            public int AppliedState = -1;   // -1 : rien d'applique, 0 : rouge, 1 : vert
        }

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        [SerializeField] private Material _validMaterial;
        [SerializeField] private Material _invalidMaterial;
        [Tooltip("Vitesse a laquelle le fantome rejoint le point vise : plus haut = plus sec, 0 = colle au point vise.")]
        [SerializeField, Min(0f)] private float _followSharpness = 20f;
        [Tooltip("Duree (s) du fondu d'apparition et de disparition.")]
        [SerializeField, Min(0.01f)] private float _fadeDuration = 0.12f;

        private readonly Dictionary<AnachronismDefinition, GhostVisual> _visuals = new Dictionary<AnachronismDefinition, GhostVisual>();
        private GhostVisual _current;
        private bool _isValid;
        private bool _isShown;
        private bool _snapNext;
        private float _visibility;
        private float _appliedVisibility = -1f;
        private Vector3 _targetPosition;
        private Quaternion _targetRotation = Quaternion.identity;

        // Copies : le fondu change leur alpha, il ne doit pas modifier les materiaux du projet.
        private Material _validInstance;
        private Material _invalidInstance;
        private float _validAlpha;
        private float _invalidAlpha;

        private void Awake()
        {
            transform.localScale = Vector3.one;   // les dimensions viennent du modele, plus d'un cube mis a l'echelle

            if (_validMaterial == null || _invalidMaterial == null)
            {
                Debug.LogError("PlacementGhost : materiau vert ou rouge manquant.", this);
                enabled = false;
                return;
            }

            _validInstance = new Material(_validMaterial);
            _invalidInstance = new Material(_invalidMaterial);
            _validAlpha = AlphaOf(_validInstance);
            _invalidAlpha = AlphaOf(_invalidInstance);
        }

        private void OnDestroy()
        {
            Destroy(_validInstance);
            Destroy(_invalidInstance);
        }

        public void Show(AnachronismDefinition definition)
        {
            // Composant eteint par Awake (materiaux manquants) : pas d'apercu plutot que des materiaux vides.
            if (!enabled)
                return;

            if (definition == null || definition.Mesh == null)
            {
                Hide();
                return;
            }

            if (!_visuals.TryGetValue(definition, out GhostVisual visual))
            {
                visual = CreateVisual(definition);
                _visuals.Add(definition, visual);
            }

            // Reapparition apres avoir ete completement cache : on part directement du point vise, sans traverser la piece.
            if (_visibility <= 0f)
                _snapNext = true;
            _isShown = true;

            if (_current == visual)
                return;

            // Changement d'objet (autre taille) : remplacement immediat, le fondu en cours continue.
            if (_current != null)
                _current.Root.SetActive(false);
            _current = visual;
            _current.Root.SetActive(true);
            ApplyMaterials(_current);
        }

        // Appele apres Show : la premiere position d'une apparition est prise telle quelle, les suivantes sont lissees.
        public void MoveTo(Vector3 position, Quaternion rotation)
        {
            _targetPosition = position;
            _targetRotation = rotation;
            if (!_snapNext)
                return;

            transform.SetPositionAndRotation(position, rotation);
            _snapNext = false;
        }

        public void SetValid(bool isValid)
        {
            _isValid = isValid;
            if (_current != null)
                ApplyMaterials(_current);
        }

        // Disparition en fondu, sur place.
        public void Hide()
        {
            _isShown = false;
        }

        private void LateUpdate()
        {
            if (_current == null)
                return;

            _visibility = Mathf.MoveTowards(_visibility, _isShown ? 1f : 0f, Time.deltaTime / _fadeDuration);
            ApplyVisibility();
            if (!_isShown && _visibility <= 0f)
            {
                _current.Root.SetActive(false);
                _current = null;
                return;
            }

            // Lissage exponentiel : meme rendu quel que soit le nombre d'images par seconde.
            float t = _followSharpness <= 0f ? 1f : 1f - Mathf.Exp(-_followSharpness * Time.deltaTime);
            transform.SetPositionAndRotation(
                Vector3.Lerp(transform.position, _targetPosition, t),
                Quaternion.Slerp(transform.rotation, _targetRotation, t));
        }

        private void ApplyMaterials(GhostVisual visual)
        {
            int state = _isValid ? 1 : 0;
            if (visual.AppliedState == state)
                return;

            Material[][] slots = _isValid ? visual.ValidSlots : visual.InvalidSlots;
            for (int i = 0; i < visual.Renderers.Length; i++)
                visual.Renderers[i].sharedMaterials = slots[i];

            visual.AppliedState = state;
        }

        private void ApplyVisibility()
        {
            if (Mathf.Approximately(_visibility, _appliedVisibility))
                return;

            SetAlpha(_validInstance, _validAlpha * _visibility);
            SetAlpha(_invalidInstance, _invalidAlpha * _visibility);
            _appliedVisibility = _visibility;
        }

        private static float AlphaOf(Material material) =>
            material.HasProperty(BaseColorId) ? material.GetColor(BaseColorId).a : 1f;

        private static void SetAlpha(Material material, float alpha)
        {
            if (material == null || !material.HasProperty(BaseColorId))
                return;

            Color color = material.GetColor(BaseColorId);
            color.a = alpha;
            material.SetColor(BaseColorId, color);
        }

        // Mesh seul, sans collider : le fantome ne doit pas bloquer les rayons de visee.
        private GhostVisual CreateVisual(AnachronismDefinition definition)
        {
            GameObject root = new GameObject(definition.DisplayName + " (fantome)");
            root.SetActive(false);
            root.transform.SetParent(transform, false);

            // Le pivot du mesh n'est pas forcement au centre de sa boite : on le decale pour que la boite soit centree sur le fantome.
            GameObject model = new GameObject("Modele", typeof(MeshFilter), typeof(MeshRenderer));
            model.transform.SetParent(root.transform, false);
            model.transform.localPosition = -definition.BoundsCenter;
            model.GetComponent<MeshFilter>().sharedMesh = definition.Mesh;
            model.GetComponent<MeshRenderer>().sharedMaterials = new Material[Mathf.Max(1, definition.Mesh.subMeshCount)];

            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            GhostVisual visual = new GhostVisual
            {
                Root = root,
                Renderers = renderers,
                ValidSlots = new Material[renderers.Length][],
                InvalidSlots = new Material[renderers.Length][]
            };

            for (int i = 0; i < renderers.Length; i++)
            {
                renderers[i].shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                int slotCount = Mathf.Max(1, renderers[i].sharedMaterials.Length);
                visual.ValidSlots[i] = FilledArray(_validInstance, slotCount);
                visual.InvalidSlots[i] = FilledArray(_invalidInstance, slotCount);
            }

            return visual;
        }

        private static Material[] FilledArray(Material material, int count)
        {
            Material[] slots = new Material[count];
            for (int i = 0; i < count; i++)
                slots[i] = material;

            return slots;
        }
    }
}
