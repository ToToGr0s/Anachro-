using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace LevelTools.MeshCutting.EditorTools
{
    /// <summary>Exporte les données exactes d'une découpe (mesh d'origine + volumes) pour la rejouer hors Unity.</summary>
    static class MeshCutDiagnostic
    {
        [MenuItem("Tools/Mesh Cutter/Exporter un diagnostic")]
        static void Export()
        {
            var target = MeshCutSceneGUI.TargetFromSelection(out _);
            if (target == null) { EditorUtility.DisplayDialog("Mesh Cutter", "Sélectionnez un objet découpé (ou une de ses découpes).", "OK"); return; }
            target.Rebuild();
            var src = target.SourceTrianglesForDiagnostic;
            if (src == null) { Debug.LogError("Mesh Cutter : mesh d'origine illisible."); return; }

            var text = target.DiagnosticText(target.AllPrisms(), target.OpenEdgeCount);
            string path = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Library", "MeshCutterDiagnostic.txt"));
            File.WriteAllText(path, text);
            Debug.Log($"Mesh Cutter : diagnostic écrit dans {path} ({target.OpenEdgeCount} arête(s) ouverte(s)).");
        }
    }
}
