using System.Collections;
using FishNet.Object;
using UnityEngine;

namespace Anachronism.Network
{
    /// <summary>
    /// Indice T06-7, chez un chasseur : le fugitif qui a posé l'objet détruit apparaît en silhouette à travers les murs
    /// pendant quelques secondes. Un matériau de plus sur ses renderers, retiré à la fin : rien n'est envoyé aux autres.
    /// </summary>
    public static class PoserSilhouette
    {
        private const string ShaderResource = "PoserSilhouette";

        private static Material _material;

        public static IEnumerator Show(NetworkObject poser, float seconds)
        {
            Material silhouette = GetMaterial();
            if (silhouette == null || poser == null)
                yield break;

            // Corps et objet tenu, pas les particules (un FX en cours garderait un matériau inadapté).
            Renderer[] renderers = poser.GetComponentsInChildren<Renderer>();
            var originals = new Material[renderers.Length][];
            for (int i = 0; i < renderers.Length; i++)
            {
                if (!(renderers[i] is MeshRenderer) && !(renderers[i] is SkinnedMeshRenderer))
                    continue;

                originals[i] = renderers[i].sharedMaterials;
                var withSilhouette = new Material[originals[i].Length + 1];
                originals[i].CopyTo(withSilhouette, 0);
                withSilhouette[originals[i].Length] = silhouette;
                renderers[i].sharedMaterials = withSilhouette;
            }

            yield return new WaitForSeconds(seconds);

            // Poseur parti ou capturé entre-temps : ses renderers ont pu disparaître avec lui.
            for (int i = 0; i < renderers.Length; i++)
            {
                if (originals[i] != null && renderers[i] != null)
                    renderers[i].sharedMaterials = originals[i];
            }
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
