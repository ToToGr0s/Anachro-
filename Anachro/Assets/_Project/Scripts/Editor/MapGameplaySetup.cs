using System.Collections.Generic;
using System.IO;
using System.Linq;
using Anachronism.Network;
using Anachronism.Npc;
using Anachronism.World;
using FishNet.Object;
using Unity.AI.Navigation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

namespace Anachronism.Editor
{
    /// <summary>
    /// Rend jouable une scène de LD nue (décor seul) : tous les systèmes de la partie viennent du prefab MapGameplay,
    /// la scène n'apporte que le décor et ses ObjectSpawnZone. Les zones sont obligatoires : où les objets peuvent
    /// apparaître se décide à la main, pas au hasard sur toute la carte (toits, dessus des murs…).
    /// Rejouable, n'ajoute que ce qui manque :
    /// - pose MapGameplay s'il n'y a pas déjà de MatchManager (Bar et Map_Greybox ont le leur, montés à la main) ;
    /// - référence les zones dans l'ObjectSpawner et met sur SpawnSurface ce qui est sous chaque zone ;
    /// - sols épais et NavMesh (MapNavigationSetup) : joueurs et PNJ apparaissent au hasard dessus, aucun point à placer ;
    /// - ajoute la scène aux Build Settings et aux cartes du lobby (MapSelection de Boot).
    /// </summary>
    public static class MapGameplaySetup
    {
        private const string PrefabPath = "Assets/_Project/Prefabs/Network/MapGameplay.prefab";
        private const string ObjectSpawnerPrefabPath = "Assets/_Project/Prefabs/World/ObjectSpawner.prefab";
        private const string ZonePrefabPath = "Assets/_Project/Prefabs/World/ObjectSpawnZone.prefab";
        private const string SpawnSurfaceLayer = "SpawnSurface";

        // Réglages repris de Bar, la carte de référence : la map peut les changer sur son instance du prefab.
        private const string PresetsPath = "Assets/_Project/Data/MatchPresets/MatchPresets_Default.asset";
        private const string TuningPath = "Assets/_Project/Data/Gameplay/GameplayTuning.asset";
        private const string PlayerPrefabPath = "Assets/_Project/Prefabs/Player/Player_Base.prefab";
        private const string NpcGroupSettingsPath = "Assets/_Project/Data/Npc/NpcGroupSettings.asset";
        private const string EraPath = "Assets/_Project/Data/Eras/Era_MiddleAge.asset";
        private const string ObjectSpawnSettingsPath = "Assets/_Project/Data/World/ObjectSpawn_Greybox.asset";
        private static readonly string[] NpcProfilePaths =
        {
            "Assets/_Project/Data/Npc/NpcType0.asset",
            "Assets/_Project/Data/Npc/NpcType1.asset",
            "Assets/_Project/Data/Npc/NpcType2.asset",
            "Assets/_Project/Data/Npc/NpcType3.asset",
        };
        private const int NpcCountPerProfile = 10;

        // Points testés sous chaque zone (grille de côté N) pour trouver les surfaces qui la portent.
        private const int SurfaceSamplesPerSide = 5;

        [MenuItem("Anachro/Level Design/Rendre la scène jouable")]
        public static void Run()
        {
            Scene scene = SceneManager.GetActiveScene();
            if (string.IsNullOrEmpty(scene.path))
            {
                Debug.LogError("[MapGameplaySetup] Sauvegarde la scène avant : le NavMesh et la liste des cartes ont besoin de son chemin.");
                return;
            }

            var problems = new List<string>();
            ObjectSpawner spawner = EnsureGameplay(scene, problems);

            ObjectSpawnZone[] zones = FindInScene<ObjectSpawnZone>(scene);
            int surfaces = 0;
            if (zones.Length == 0)
            {
                problems.Add($"aucune ObjectSpawnZone : pose le prefab {ZonePrefabPath} sur les sols et tables où des objets " +
                             "peuvent apparaître (taille réglée dans le composant, pas avec l'échelle), puis relance");
            }
            else
            {
                if (spawner != null)
                    AssignZones(spawner, zones);
                surfaces = MarkSpawnSurfaces(zones, problems);
            }

            // Après les layers : le NavMesh doit inclure les surfaces passées sur SpawnSurface.
            MapNavigationSetup.Run();
            if (FindInScene<NavMeshSurface>(scene).Length == 0)
                problems.Add("aucun NavMeshSurface : joueurs et PNJ n'ont nulle part où apparaître");

            if (spawner != null)
                CheckSpawner(spawner, problems);
            RegisterMap(scene.path, problems);

            EditorSceneManager.MarkSceneDirty(scene);
            string summary = $"[MapGameplaySetup] {scene.name} : {zones.Length} zone(s), {surfaces} surface(s) passée(s) sur {SpawnSurfaceLayer}. Sauvegarde la scène.";
            if (problems.Count == 0)
                Debug.Log(summary);
            else
                Debug.LogWarning(summary + "\nÀ régler :\n- " + string.Join("\n- ", problems));
        }

        /// <summary>
        /// Construit le prefab MapGameplay : un seul objet à poser pour avoir partie, joueurs, PNJ, objets et NavMesh.
        /// Remplace le prefab existant : à ne relancer que si sa structure doit changer.
        /// </summary>
        [MenuItem("Anachro/Setup/Construire le prefab MapGameplay")]
        public static void BuildPrefab()
        {
            if (File.Exists(PrefabPath) && !Application.isBatchMode
                && !EditorUtility.DisplayDialog("MapGameplay", $"{PrefabPath} existe déjà et sera remplacé (réglages faits à la main perdus).", "Remplacer", "Annuler"))
                return;

            var objectSpawnerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(ObjectSpawnerPrefabPath);
            if (objectSpawnerPrefab == null)
            {
                Debug.LogError($"[MapGameplaySetup] {ObjectSpawnerPrefabPath} introuvable.");
                return;
            }

            var root = new GameObject("MapGameplay");
            try
            {
                MapSpawnPoints spawnPoints = AddChild(root, "SpawnPoints").AddComponent<MapSpawnPoints>();

                NpcDestinationManager npcs = AddChild(root, "Npcs").AddComponent<NpcDestinationManager>();
                var npcSettings = new SerializedObject(npcs);
                SerializedProperty entries = npcSettings.FindProperty("_spawnEntries");
                entries.arraySize = NpcProfilePaths.Length;
                for (int i = 0; i < NpcProfilePaths.Length; i++)
                {
                    SerializedProperty entry = entries.GetArrayElementAtIndex(i);
                    entry.FindPropertyRelative("_profile").objectReferenceValue = Load<Object>(NpcProfilePaths[i]);
                    entry.FindPropertyRelative("_count").intValue = NpcCountPerProfile;
                }
                npcSettings.FindProperty("_groupSettings").objectReferenceValue = Load<Object>(NpcGroupSettingsPath);
                npcSettings.ApplyModifiedPropertiesWithoutUndo();

                // Cuit par MapNavigationSetup sur chaque map : ici seulement les réglages de Bar.
                NavMeshSurface navMesh = AddChild(root, "NavMesh").AddComponent<NavMeshSurface>();
                navMesh.collectObjects = CollectObjects.Volume;
                navMesh.useGeometry = NavMeshCollectGeometry.PhysicsColliders;
                navMesh.layerMask = ~0;

                GameObject matchObject = AddChild(root, "MatchManager");
                matchObject.AddComponent<NetworkObject>();
                Set(matchObject.AddComponent<MatchManager>(), "_presets", Load<Object>(PresetsPath));
                MatchPlayerSpawner players = matchObject.AddComponent<MatchPlayerSpawner>();
                var playerSettings = new SerializedObject(players);
                playerSettings.FindProperty("_playerPrefab").objectReferenceValue = Load<NetworkObject>(PlayerPrefabPath);
                playerSettings.FindProperty("_npcs").objectReferenceValue = npcs;
                playerSettings.FindProperty("_spawnPoints").objectReferenceValue = spawnPoints;
                playerSettings.ApplyModifiedPropertiesWithoutUndo();
                Set(matchObject.AddComponent<LiveTuning>(), "_tuning", Load<Object>(TuningPath));

                // Prefab imbriqué : les changements d'Olivier sur ObjectSpawner arrivent dans toutes les maps.
                var spawnerObject = (GameObject)PrefabUtility.InstantiatePrefab(objectSpawnerPrefab, root.transform);
                ObjectSpawner spawner = spawnerObject.GetComponent<ObjectSpawner>();
                var spawnerSettings = new SerializedObject(spawner);
                spawnerSettings.FindProperty("_era").objectReferenceValue = Load<Object>(EraPath);
                spawnerSettings.FindProperty("_settings").objectReferenceValue = Load<Object>(ObjectSpawnSettingsPath);
                spawnerSettings.ApplyModifiedPropertiesWithoutUndo();

                Directory.CreateDirectory(Path.GetDirectoryName(PrefabPath));
                PrefabUtility.SaveAsPrefabAsset(root, PrefabPath, out bool saved);
                if (saved)
                    Debug.Log($"[MapGameplaySetup] {PrefabPath} construit.");
                else
                    Debug.LogError($"[MapGameplaySetup] Échec de l'enregistrement de {PrefabPath}.");
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        private static ObjectSpawner EnsureGameplay(Scene scene, List<string> problems)
        {
            if (FindInScene<MatchManager>(scene).Length == 0)
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
                if (prefab == null)
                {
                    problems.Add($"{PrefabPath} introuvable : lance Anachro > Setup > Construire le prefab MapGameplay");
                    return null;
                }

                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                Undo.RegisterCreatedObjectUndo(instance, "Rendre la scène jouable");
            }

            ObjectSpawner[] spawners = FindInScene<ObjectSpawner>(scene);
            if (spawners.Length == 0)
                problems.Add("aucun ObjectSpawner : la scène a un MatchManager monté à la main sans spawner d'objets");
            else if (spawners.Length > 1)
                problems.Add($"{spawners.Length} ObjectSpawner : chacun ferait apparaître ses objets, n'en garder qu'un");
            return spawners.Length > 0 ? spawners[0] : null;
        }

        private static void AssignZones(ObjectSpawner spawner, ObjectSpawnZone[] zones)
        {
            var settings = new SerializedObject(spawner);
            SerializedProperty list = settings.FindProperty("_zones");
            list.arraySize = zones.Length;
            for (int i = 0; i < zones.Length; i++)
                list.GetArrayElementAtIndex(i).objectReferenceValue = zones[i];
            settings.ApplyModifiedProperties();
        }

        // L'ObjectSpawner ne pose que sur SpawnSurface : on y met ce que touche un rayon lancé du haut de chaque zone,
        // comme le fera le spawner. Les objets réseau (joueurs, PNJ) sont ignorés, comme au spawn.
        private static int MarkSpawnSurfaces(ObjectSpawnZone[] zones, List<string> problems)
        {
            int layer = LayerMask.NameToLayer(SpawnSurfaceLayer);
            if (layer < 0)
            {
                problems.Add($"layer {SpawnSurfaceLayer} absent des Tags and Layers");
                return 0;
            }

            Physics.SyncTransforms();
            var marked = new HashSet<GameObject>();
            foreach (ObjectSpawnZone zone in zones)
            {
                if (!zone.isActiveAndEnabled)
                    continue;

                Vector3 size = new SerializedObject(zone).FindProperty("_size").vector3Value;
                bool hitSomething = false;
                for (int x = 0; x < SurfaceSamplesPerSide; x++)
                {
                    for (int z = 0; z < SurfaceSamplesPerSide; z++)
                    {
                        // Centres des cases de la grille : jamais pile sur le bord de la zone.
                        float u = (x + 0.5f) / SurfaceSamplesPerSide - 0.5f;
                        float v = (z + 0.5f) / SurfaceSamplesPerSide - 0.5f;
                        Vector3 top = zone.transform.position + zone.transform.rotation * new Vector3(u * size.x, size.y * 0.5f, v * size.z);
                        if (!Physics.Raycast(top, Vector3.down, out RaycastHit hit, size.y, ~0, QueryTriggerInteraction.Ignore)
                            || hit.collider.GetComponentInParent<NetworkObject>() != null)
                            continue;

                        hitSomething = true;
                        GameObject surface = hit.collider.gameObject;
                        if (surface.layer != layer && marked.Add(surface))
                        {
                            Undo.RecordObject(surface, "Rendre la scène jouable");
                            surface.layer = layer;
                        }
                    }
                }

                if (!hitSomething)
                    problems.Add($"zone « {zone.name} » : aucune surface dessous (zone trop haute ou trop basse, ou décor sans collider)");
            }

            return marked.Count;
        }

        private static void CheckSpawner(ObjectSpawner spawner, List<string> problems)
        {
            var settings = new SerializedObject(spawner);
            foreach (string field in new[] { "_era", "_settings", "_tuning", "_prefab" })
            {
                if (settings.FindProperty(field).objectReferenceValue == null)
                    problems.Add($"ObjectSpawner : {field} vide");
            }
        }

        // Cartes du lobby = entrées de MapSelection sur le NetworkManager de Boot ; FishNet ne charge que les scènes des Build Settings.
        private static void RegisterMap(string scenePath, List<string> problems)
        {
            string bootPath = AssetDatabase.FindAssets("Boot t:Scene")
                .Select(AssetDatabase.GUIDToAssetPath)
                .FirstOrDefault(path => Path.GetFileName(path) == "Boot.unity");

            List<EditorBuildSettingsScene> buildScenes = EditorBuildSettings.scenes.ToList();
            int index = buildScenes.FindIndex(buildScene => buildScene.path == scenePath);
            if (index < 0)
                buildScenes.Add(new EditorBuildSettingsScene(scenePath, true));
            else
                buildScenes[index].enabled = true;

            // Le build démarre sur la 1re scène : une map en tête se lance sans réseau ni UI (pas d'objets, pas de F1).
            int bootIndex = bootPath == null ? -1 : buildScenes.FindIndex(buildScene => buildScene.path == bootPath);
            if (bootIndex > 0 || (bootIndex == 0 && !buildScenes[0].enabled))
            {
                EditorBuildSettingsScene bootEntry = buildScenes[bootIndex];
                bootEntry.enabled = true;
                buildScenes.RemoveAt(bootIndex);
                buildScenes.Insert(0, bootEntry);
                problems.Add("Boot n'était pas la 1re scène des Build Settings : remise en tête (le build démarre dessus)");
            }
            EditorBuildSettings.scenes = buildScenes.ToArray();

            if (bootPath == null)
            {
                problems.Add("Boot.unity introuvable : carte absente de la liste du lobby");
                return;
            }

            Scene boot = SceneManager.GetSceneByPath(bootPath);
            bool openedHere = !boot.isLoaded;
            if (openedHere)
                boot = EditorSceneManager.OpenScene(bootPath, OpenSceneMode.Additive);

            try
            {
                MapSelection maps = FindInScene<MapSelection>(boot).FirstOrDefault();
                if (maps == null)
                {
                    problems.Add("pas de MapSelection dans Boot : lance Anachro > Setup > Brancher visibilité, objet tenu, cartes et panel F5");
                    return;
                }

                var settings = new SerializedObject(maps);
                SerializedProperty entries = settings.FindProperty("_maps");
                for (int i = 0; i < entries.arraySize; i++)
                {
                    if (entries.GetArrayElementAtIndex(i).FindPropertyRelative("ScenePath").stringValue == scenePath)
                        return;
                }

                entries.arraySize++;
                SerializedProperty entry = entries.GetArrayElementAtIndex(entries.arraySize - 1);
                entry.FindPropertyRelative("DisplayName").stringValue = Path.GetFileNameWithoutExtension(scenePath);
                entry.FindPropertyRelative("ScenePath").stringValue = scenePath;
                settings.ApplyModifiedProperties();
                EditorSceneManager.MarkSceneDirty(boot);
                // Boot déjà ouvert : l'utilisateur le sauvegarde avec le reste ; ouvert ici : on le sauvegarde pour lui.
                if (openedHere)
                    EditorSceneManager.SaveScene(boot);
            }
            finally
            {
                if (openedHere)
                    EditorSceneManager.CloseScene(boot, true);
            }
        }

        private static T[] FindInScene<T>(Scene scene) where T : Component =>
            scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<T>(true)).ToArray();

        private static GameObject AddChild(GameObject parent, string name)
        {
            var child = new GameObject(name);
            child.transform.SetParent(parent.transform, false);
            return child;
        }

        private static T Load<T>(string path) where T : Object
        {
            var asset = AssetDatabase.LoadAssetAtPath<T>(path);
            if (asset == null)
                Debug.LogError($"[MapGameplaySetup] {path} introuvable : champ laissé vide dans le prefab.");
            return asset;
        }

        private static void Set(Object target, string field, Object value)
        {
            var settings = new SerializedObject(target);
            settings.FindProperty(field).objectReferenceValue = value;
            settings.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
