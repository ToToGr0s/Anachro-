using System;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Anachronism.Core
{
    /// <summary>
    /// Touches choisies par le joueur : appliquées à l'asset d'actions du joueur (Player.inputactions) et relues de
    /// bindings.json au lancement. Le PlayerInput du joueur local utilise cet asset, il voit donc les changements tout de suite.
    /// </summary>
    public static class KeyBindings
    {
        /// <summary>Une touche a changé (à sauvegarder).</summary>
        public static event Action Changed;

        /// <summary>Null tant que KeyBindingsLoader (Boot) ne l'a pas fourni.</summary>
        public static InputActionAsset Actions { get; private set; }

        public static void Initialize(InputActionAsset actions)
        {
            Actions = actions;
            string overrides = SettingsStore.LoadBindings();
            if (string.IsNullOrEmpty(overrides))
                actions.RemoveAllBindingOverrides();
            else
                LoadOverrides(actions, overrides);
        }

        // Un bindings.json abîmé ou écrit pour d'anciennes actions ne doit pas bloquer le lancement : touches par défaut.
        private static void LoadOverrides(InputActionAsset actions, string overrides)
        {
            try
            {
                actions.LoadBindingOverridesFromJson(overrides);
            }
            catch (Exception exception)
            {
                actions.RemoveAllBindingOverrides();
                Debug.LogWarning($"[KeyBindings] bindings.json ignoré, touches par défaut : {exception.Message}");
            }
        }

        // Sans rechargement de domaine, les surcharges resteraient sur l'asset après l'arrêt du Play mode.
        public static void Release()
        {
            if (Actions == null)
                return;
            Actions.RemoveAllBindingOverrides();
            Actions = null;
        }

        public static void NotifyChanged() => Changed?.Invoke();

        public static void Save()
        {
            if (Actions != null)
                SettingsStore.SaveBindings(Actions.SaveBindingOverridesAsJson());
        }
    }
}
