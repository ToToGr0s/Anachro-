using UnityEngine;
using UnityEngine.InputSystem;

namespace Anachronism.Core
{
    /// <summary>Fournit l'asset d'actions du joueur à KeyBindings, qui y applique les touches sauvegardées.</summary>
    public sealed class KeyBindingsSettings : MonoBehaviour
    {
        [SerializeField] private InputActionAsset _actions;

        private void Awake() => KeyBindings.Initialize(_actions);

        private void OnDestroy() => KeyBindings.Release();
    }
}
