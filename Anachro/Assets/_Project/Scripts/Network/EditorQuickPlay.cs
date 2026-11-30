#if UNITY_EDITOR
using System.Collections;
using Anachronism.Gameplay;
using FishNet;
using FishNet.Component.Scenes;
using FishNet.Managing;
using FishNet.Object;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnitySceneManager = UnityEngine.SceneManagement.SceneManager;

namespace Anachronism.Network
{
    /// <summary>
    /// Play lancé dans l'éditeur depuis une map (MapQuickPlay, côté Editor, fait démarrer le Play sur Boot) :
    /// héberge en local sur cette map et lance la partie seul, rôle tiré à pile ou face.
    /// Éditeur seulement : absent des builds.
    /// </summary>
    public sealed class EditorQuickPlay : MonoBehaviour
    {
        // SessionState : survit au passage en Play, oublié à la fermeture d'Unity.
        private const string MapKey = "Anachro.QuickPlay.Map";
        // Chargement de la map, puis connexion du joueur local : au-delà, quelque chose est cassé.
        private const float StartTimeout = 30f;
        private const float RetryDelay = 0.25f;

        private string _mapPath;

        /// <summary>Demande appelée par l'éditeur juste avant le Play : la map à lancer.</summary>
        public static void Request(string mapPath) => SessionState.SetString(MapKey, mapPath);

        public static void ClearRequest() => SessionState.EraseString(MapKey);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void OnPlayStarted()
        {
            string mapPath = SessionState.GetString(MapKey, string.Empty);
            // Une demande ne sert qu'une fois : le Play suivant repasse par l'éditeur, qui la refait s'il le faut.
            ClearRequest();
            if (string.IsNullOrEmpty(mapPath))
                return;

            var runner = new GameObject(nameof(EditorQuickPlay)).AddComponent<EditorQuickPlay>();
            runner._mapPath = mapPath;
            DontDestroyOnLoad(runner.gameObject);
        }

        private void OnEnable() => UnitySceneManager.sceneLoaded += OnSceneLoaded;

        private void OnDisable() => UnitySceneManager.sceneLoaded -= OnSceneLoaded;

        private IEnumerator Start()
        {
            // Instances d'abord : InstanceFinder écrit une erreur quand il n'y a aucun NetworkManager.
            NetworkManager networkManager = NetworkManager.Instances.Count > 0 ? InstanceFinder.NetworkManager : null;
            if (networkManager == null
                || !networkManager.TryGetComponent(out LocalSession localSession)
                || !networkManager.TryGetComponent(out DefaultScene defaultScene))
            {
                Debug.LogError("[EditorQuickPlay] Pas de NetworkManager avec LocalSession et DefaultScene dans Boot : partie non lancée.");
                Destroy(gameObject);
                yield break;
            }

            defaultScene.SetOnlineScene(_mapPath);
            if (!localSession.Host())
            {
                Debug.LogError("[EditorQuickPlay] Hébergement local impossible (port déjà pris par une autre instance ?).");
                Destroy(gameObject);
                yield break;
            }

            PlayerRole role = Random.value < 0.5f ? PlayerRole.Guardian : PlayerRole.Villain;
            float deadline = Time.realtimeSinceStartup + StartTimeout;
            while (Time.realtimeSinceStartup < deadline)
            {
                yield return new WaitForSecondsRealtime(RetryDelay);

                MatchManager match = MatchManager.Instance;
                if (match == null || !match.IsServerInitialized)
                    continue;

                MatchStartResult result = match.StartMatch(role);
                if (result == MatchStartResult.Started)
                {
                    Debug.Log($"[EditorQuickPlay] Partie lancée sur {match.gameObject.scene.name}, rôle {role}.");
                    Destroy(gameObject);
                    yield break;
                }

                // Joueur local pas encore connecté ou map pas finie de charger : on réessaie.
                if (result != MatchStartResult.PlayersLoading && result != MatchStartResult.NotEnoughPlayers)
                {
                    Debug.LogError($"[EditorQuickPlay] Partie non lancée : {result}.");
                    Destroy(gameObject);
                    yield break;
                }
            }

            Debug.LogError($"[EditorQuickPlay] Partie non lancée après {StartTimeout} s : la map {_mapPath} est-elle dans les Build Settings ?");
            Destroy(gameObject);
        }

        // Joueur de LD posé dans la map (Player_LD : contrôleur sans réseau) : il ferait doublon avec le vrai joueur
        // et sa caméra passerait devant. On l'éteint seulement pendant ce Play, la scène n'est pas modifiée.
        // On éteint l'objet qui porte CharacterMovement (racine de Player_LD, caméra comprise), pas la racine de la
        // hiérarchie : rangé sous un dossier de la map, c'est toute la map qui disparaîtrait.
        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.path != _mapPath)
                return;

            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (CharacterMovement movement in root.GetComponentsInChildren<CharacterMovement>(true))
                {
                    if (movement.GetComponentInParent<NetworkObject>(true) == null)
                        movement.gameObject.SetActive(false);
                }
            }
        }
    }
}
#endif
