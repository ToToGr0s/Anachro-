using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Anachronism.UI
{
    /// <summary>
    /// Branche le menu Options partagé (SettingsMenu.uxml) sur les réglages, un binder par onglet.
    /// Créé par chaque écran qui affiche ce menu, dans son OnEnable, et libéré dans son OnDisable.
    /// </summary>
    public sealed class SettingsMenuController : IDisposable
    {
        private readonly GraphicsSettingsBinder _graphics;
        private readonly VoiceSettingsBinder _voice;

        public SettingsMenuController(VisualElement menu)
        {
            _graphics = new GraphicsSettingsBinder(menu);
            _voice = new VoiceSettingsBinder(menu);
        }

        // Relu à chaque ouverture : F11 ou un micro branché entre-temps changent ce qu'il faut afficher.
        public void Refresh()
        {
            _graphics.Refresh();
            _voice.Refresh();
        }

        // Unity n'écrit les PlayerPrefs qu'à la fermeture normale du jeu : un plantage perdrait les réglages.
        public void Save() => PlayerPrefs.Save();

        public void Dispose()
        {
            _graphics.Dispose();
            _voice.Dispose();
        }
    }
}
