using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LevelTools.MeshCutting.EditorTools
{
    /// <summary>
    /// Sauvegarde : la scène enregistre toujours le mesh d'origine dans le MeshFilter (le mesh découpé n'est
    /// jamais écrit), donc rien n'est perdu même si l'outil est retiré du projet.
    /// </summary>
    [InitializeOnLoad]
    static class MeshCutSceneSaving
    {
        static MeshCutSceneSaving()
        {
            EditorSceneManager.sceneSaving += (scene, path) => ForEach(scene, t => t.ShowSource(false));
            EditorSceneManager.sceneSaved += scene => ForEach(scene, t => t.ShowResult());
        }

        static void ForEach(Scene scene, System.Action<MeshCutTarget> action)
        {
            foreach (var root in scene.GetRootGameObjects())
                foreach (var t in root.GetComponentsInChildren<MeshCutTarget>(true))
                    if (t.isActiveAndEnabled) action(t);
        }
    }

    /// <summary>
    /// Build : chaque objet découpé reçoit une copie figée de son mesh (écrite dans la scène du build),
    /// puis le composant et les volumes sont retirés. Aucun calcul de découpe au lancement du jeu,
    /// et pas besoin de Read/Write sur les meshes importés.
    /// </summary>
    sealed class MeshCutBuildProcessor : IProcessSceneWithReport
    {
        public int callbackOrder => 0;

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            if (!BuildPipeline.isBuildingPlayer) return; // en Play dans l'éditeur, le composant fait le travail
            foreach (var root in scene.GetRootGameObjects())
                foreach (var target in root.GetComponentsInChildren<MeshCutTarget>(true))
                {
                    if (target.isActiveAndEnabled)
                    {
                        Mesh baked = target.CreateBakedCopy();
                        if (baked != null)
                        {
                            target.GetComponent<MeshFilter>().sharedMesh = baked;
                            if (target.updateCollider && target.TryGetComponent(out MeshCollider col)) col.sharedMesh = baked;
                        }
                    }
                    foreach (var cut in target.GetComponentsInChildren<MeshCutVolume>(true))
                    {
                        var go = cut.gameObject;
                        Object.DestroyImmediate(cut);
                        if (go.transform.childCount == 0 && go.GetComponents<Component>().Length == 1) Object.DestroyImmediate(go);
                    }
                    Object.DestroyImmediate(target);
                }
        }
    }
}
