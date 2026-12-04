using Anachronism.Core;
using Anachronism.Network;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Anachronism.UI
{
    /// <summary>
    /// Affichage : F11 bascule plein écran ↔ fenêtre (le jeu démarre fenêtré pour lancer deux instances côte à côte),
    /// F2 bascule la cadence entre sans limite (par défaut, pour mesurer les perfs) et limitée.
    /// Fenêtre en arrière-plan : cadence réduite, sauf chez l'hôte, pour que deux instances côte à côte
    /// (runInBackground) ne saturent pas CPU et GPU.
    /// </summary>
    public sealed class DisplayController : MonoBehaviour
    {
        [SerializeField] private Vector2Int _windowSize = new Vector2Int(1280, 720);
        [Tooltip("Cadence quand la limite est activée (F2).")]
        [SerializeField, Min(10)] private int _cappedFrameRate = 60;
        [Tooltip("Fenêtre en arrière-plan (autre instance de test, alt-tab) : elle continue de tourner, mais au ralenti.")]
        [SerializeField, Min(10)] private int _backgroundFrameRate = 30;

        /// <summary>Limite F2 activée : lue par l'overlay de debug (F1).</summary>
        public static bool IsFrameRateCapped { get; private set; }

        /// <summary>Cadence de la limite F2, pour l'affichage.</summary>
        public static int CappedFrameRate { get; private set; }

        private bool _hasFocus;

        private void Awake()
        {
            DontDestroyOnLoad(gameObject);
            CappedFrameRate = _cappedFrameRate;
            ApplyFrameRate(Application.isFocused);
        }

        // Domain reload désactivé dans ce projet : sans ce reset, la limite resterait d'un Play à l'autre.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnPlay() => IsFrameRateCapped = false;

        private void OnApplicationFocus(bool hasFocus)
        {
            ApplyFrameRate(hasFocus);
        }

        private void ApplyFrameRate(bool hasFocus)
        {
            _hasFocus = hasFocus;
            // L'hôte n'est jamais ralenti : ses PNJ et ses ticks saccaderaient chez tous les clients.
            bool isThrottled = !hasFocus && !HostTools.IsHost;

            // targetFrameRate n'est pris en compte que synchro verticale coupée : en arrière-plan, le ralenti passe avant la VSync.
            QualitySettings.vSyncCount = PreferencesService.IsVSync && !isThrottled ? 1 : 0;
            if (isThrottled)
                Application.targetFrameRate = IsFrameRateCapped ? Mathf.Min(_backgroundFrameRate, _cappedFrameRate) : _backgroundFrameRate;
            else
                Application.targetFrameRate = IsFrameRateCapped ? _cappedFrameRate : -1;
        }

        private void Update()
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null)
                return;

            if (keyboard.f2Key.wasPressedThisFrame)
            {
                IsFrameRateCapped = !IsFrameRateCapped;
                ApplyFrameRate(_hasFocus);
            }

            if (!keyboard.f11Key.wasPressedThisFrame)
                return;

            if (Screen.fullScreenMode == FullScreenMode.Windowed)
            {
                Resolution native = Screen.currentResolution;
                Screen.SetResolution(native.width, native.height, FullScreenMode.FullScreenWindow);
            }
            else
            {
                Screen.SetResolution(_windowSize.x, _windowSize.y, FullScreenMode.Windowed);
            }
        }
    }
}
