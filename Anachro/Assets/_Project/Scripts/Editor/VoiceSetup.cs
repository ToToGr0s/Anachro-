using Anachronism.Network;
using FishNet.Object;
using UnityEditor;
using UnityEngine;

namespace Anachronism.Editor
{
    /// <summary>
    /// Branche le vocal de proximité (T10) sur Player_Base : ProximityVoice sur la racine, source 3D sur un enfant à
    /// hauteur de tête. Rejouable : ne crée que ce qui manque.
    /// </summary>
    public static class VoiceSetup
    {
        private const string PlayerPrefabPath = "Assets/_Project/Prefabs/Player/Player_Base.prefab";
        private const string LevelDesignPlayerPath = "Assets/_Project/Prefabs/Player/Player_LD.prefab";
        private const string VoiceChildName = "Voice";
        private static readonly Vector3 HeadPosition = new Vector3(0f, 1.6f, 0f);

        [MenuItem("Anachro/Setup/Brancher le vocal de proximité")]
        public static void Run()
        {
            GameObject root = PrefabUtility.LoadPrefabContents(PlayerPrefabPath);
            try
            {
                Transform child = root.transform.Find(VoiceChildName);
                if (child == null)
                {
                    child = new GameObject(VoiceChildName).transform;
                    child.SetParent(root.transform, false);
                    child.localPosition = HeadPosition;
                }

                // TryGetComponent et pas « ?? » : un composant Unity absent n'est pas un vrai null pour C#.
                if (!child.TryGetComponent(out AudioSource source))
                    source = child.gameObject.AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.loop = true;
                source.spatialBlend = 1f;
                source.rolloffMode = AudioRolloffMode.Linear;
                source.minDistance = 1f;
                source.maxDistance = MatchPresetTable.DefaultVoiceRange;
                source.dopplerLevel = 0f;

                if (!root.TryGetComponent(out ProximityVoice voice))
                    voice = root.AddComponent<ProximityVoice>();
                var settings = new SerializedObject(voice);
                settings.FindProperty("_audioSource").objectReferenceValue = source;
                settings.ApplyModifiedPropertiesWithoutUndo();

                PrefabUtility.SaveAsPrefabAsset(root, PlayerPrefabPath);
                Debug.Log($"[VoiceSetup] {PlayerPrefabPath} : vocal de proximité branché.");
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }

            RemoveFromLevelDesignPlayer();
        }

        // Player_LD (variante sans réseau, pour tester le LD) retire déjà les composants réseau de Player_Base : la voix aussi,
        // sinon FishNet le prend pour un prefab réseau.
        private static void RemoveFromLevelDesignPlayer()
        {
            GameObject root = PrefabUtility.LoadPrefabContents(LevelDesignPlayerPath);
            try
            {
                if (root.TryGetComponent(out ProximityVoice voice))
                    Object.DestroyImmediate(voice);

                Transform child = root.transform.Find(VoiceChildName);
                if (child != null)
                    Object.DestroyImmediate(child.gameObject);

                // FishNet ajoute tout seul un NetworkObject à côté d'un NetworkBehaviour : celui de Player_Base est déjà
                // retiré de la variante, tout NetworkObject restant vient de cet ajout automatique.
                foreach (NetworkObject added in root.GetComponents<NetworkObject>())
                    Object.DestroyImmediate(added);

                PrefabUtility.SaveAsPrefabAsset(root, LevelDesignPlayerPath);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }
    }
}
