using System.Collections.Generic;
using FishNet.Object;
using UnityEngine;

namespace Anachronism.Network
{
    /// <summary>
    /// Indice T06-7, chez un chasseur : le fugitif qui a posé l'objet détruit apparaît en silhouette à travers les murs
    /// pendant quelques secondes. Un matériau de plus sur ses renderers, retiré à la fin : rien n'est envoyé aux autres.
    /// Composant ajouté à l'avatar du poseur à la volée : un second indice pendant le premier prolonge la durée au lieu
    /// d'empiler, et si l'avatar ou la map disparaît, la silhouette part avec lui (OnDisable).
    /// </summary>
    public sealed class PoserSilhouette : MonoBehaviour
    {
        private const string ShaderResource = "PoserSilhouette";

        private static Material _material;

        private readonly List<Renderer> _renderers = new List<Renderer>();
        private float _hideTime;
        private bool _isShown;

        /// <summary>Montre la silhouette du poseur pendant <paramref name="seconds"/> (ou prolonge celle en cours).</summary>
        public static void Show(NetworkObject poser, float seconds)
        {
            if (poser == null || GetMaterial() == null)
                return;

            if (!poser.TryGetComponent(out PoserSilhouette silhouette))
                silhouette = poser.gameObject.AddComponent<PoserSilhouette>();
            silhouette.ShowFor(seconds);
        }

        private void ShowFor(float seconds)
        {
            _hideTime = Mathf.Max(_hideTime, Time.time + seconds);
            enabled = true;
            if (_isShown)
                return;

            // Corps et objet tenu, pas les particules (un FX en cours garderait un matériau inadapté).
            _renderers.Clear();
            foreach (Renderer target in GetComponentsInChildren<Renderer>())
            {
                if (!(target is MeshRenderer) && !(target is SkinnedMeshRenderer))
                    continue;

                Material[] materials = target.sharedMaterials;
                var withSilhouette = new Material[materials.Length + 1];
                materials.CopyTo(withSilhouette, 0);
                withSilhouette[materials.Length] = _material;
                target.sharedMaterials = withSilhouette;
                _renderers.Add(target);
            }

            _isShown = true;
        }

        private void Update()
        {
            if (Time.time >= _hideTime)
                enabled = false;
        }

        private void OnDisable()
        {
            if (!_isShown)
                return;

            // Retiré par référence, pas en remettant un tableau gardé : un autre script a pu changer les matériaux entre-temps.
            foreach (Renderer target in _renderers)
            {
                if (target == null)
                    continue;

                Material[] materials = target.sharedMaterials;
                var without = new List<Material>(materials.Length);
                foreach (Material material in materials)
                {
                    if (material != _material)
                        without.Add(material);
                }

                target.sharedMaterials = without.ToArray();
            }

            _renderers.Clear();
            _isShown = false;
        }

        private static Material GetMaterial()
        {
            if (_material != null)
                return _material;

            Shader shader = Resources.Load<Shader>(ShaderResource);
            if (shader == null)
            {
                Debug.LogError($"[PoserSilhouette] Shader Resources/{ShaderResource} introuvable : pas d'indice affiché.");
                return null;
            }

            _material = new Material(shader) { name = "PoserSilhouette (runtime)" };
            return _material;
        }
    }
}
