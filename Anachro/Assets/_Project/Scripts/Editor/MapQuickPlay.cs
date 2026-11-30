using System.Linq;
using Anachronism.Network;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Anachronism.Editor
{
    /// <summary>
    /// Play depuis une map = vraie partie : le Play démarre sur Boot, puis EditorQuickPlay héberge en local sur la map
    /// ouverte et lance la partie seul. Interrupteur dans le menu Anachro (par poste) : décoché, le Play se fait dans la
    /// scène ouverte comme avant (Player_LD pour tester le level design).
    /// Une map = une scène avec un MatchManager (posé par « Rendre la scène jouable »).
    /// </summary>
    [InitializeOnLoad]
    public static class MapQuickPlay
    {
        private const string MenuPath = "Anachro/Play depuis une map = partie en ligne";
        private const string EnabledKey = "Anachro.MapQuickPlay.Enabled";

        private static bool IsEnabled
        {
            get => EditorPrefs.GetBool(EnabledKey, true);
            set => EditorPrefs.SetBool(EnabledKey, value);
        }

        static MapQuickPlay()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        [MenuItem(MenuPath, priority = 0)]
        private static void Toggle() => IsEnabled = !IsEnabled;

        [MenuItem(MenuPath, true)]
        private static bool ToggleValidate()
        {
            Menu.SetChecked(MenuPath, IsEnabled);
            return true;
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingEditMode)
                Prepare();
            // Sinon le Play suivant, lancé depuis une autre scène, partirait encore de Boot.
            else if (change == PlayModeStateChange.EnteredEditMode)
                EditorSceneManager.playModeStartScene = null;
        }

        private static void Prepare()
        {
            EditorSceneManager.playModeStartScene = null;
            EditorQuickPlay.ClearRequest();
            if (!IsEnabled)
                return;

            Scene map = SceneManager.GetActiveScene();
            if (!map.GetRootGameObjects().Any(root => root.GetComponentInChildren<MatchManager>(true) != null))
                return;

            if (!EditorBuildSettings.scenes.Any(scene => scene.enabled && scene.path == map.path))
            {
                Debug.LogWarning($"[MapQuickPlay] {map.name} absente des Build Settings : Play dans la scène, sans réseau. " +
                                 "Lance Anachro > Level Design > Rendre la scène jouable.");
                return;
            }

            SceneAsset boot = AssetDatabase.FindAssets("Boot t:Scene")
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => System.IO.Path.GetFileName(path) == "Boot.unity")
                .Select(AssetDatabase.LoadAssetAtPath<SceneAsset>)
                .FirstOrDefault();
            if (boot == null)
            {
                Debug.LogError("[MapQuickPlay] Boot.unity introuvable : Play dans la scène, sans réseau.");
                return;
            }

            // FishNet recharge la map depuis le disque : des modifications non sauvegardées n'y seraient pas.
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                EditorApplication.isPlaying = false;
                return;
            }

            EditorSceneManager.playModeStartScene = boot;
            EditorQuickPlay.Request(map.path);
        }
    }
}
