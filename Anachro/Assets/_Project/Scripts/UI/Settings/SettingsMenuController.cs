using System;
using Anachronism.Core;
using UnityEngine.UIElements;

namespace Anachronism.UI
{
    /// <summary>
    /// Branche le menu Options partagé (SettingsMenu.uxml) sur les réglages, un binder par onglet, et sauvegarde
    /// settings.json (et bindings.json) peu après chaque changement. Créé par chaque écran qui affiche ce menu, dans son OnEnable,
    /// et libéré dans son OnDisable.
    /// </summary>
    public sealed class SettingsMenuController : IDisposable
    {
        // Un curseur glissé change la valeur à chaque image : on n'écrit qu'une fois le geste terminé.
        private const long SaveDelayMs = 300;
        private const long SavedLabelDurationMs = 1500;
        private const string SavedLabelVisibleClass = "settings-menu__saved--visible";

        private readonly ISettingsBinder[] _binders;
        private readonly KeyBindingsBinder _keyBindings;
        private readonly Label _savedLabel;
        private readonly TooltipPresenter _tooltips;
        private readonly IVisualElementScheduledItem _pendingSave;
        private readonly IVisualElementScheduledItem _hideSavedLabel;
        private bool _hasPendingSettings;
        private bool _hasPendingBindings;

        public SettingsMenuController(VisualElement menu)
        {
            _keyBindings = new KeyBindingsBinder(menu);
            _binders = new ISettingsBinder[]
            {
                new AudioSettingsBinder(menu),
                new VoiceSettingsBinder(menu),
                new GraphicsSettingsBinder(menu),
                new ControlsSettingsBinder(menu),
                _keyBindings,
                new AccessibilitySettingsBinder(menu)
            };
            _savedLabel = menu.Q<Label>("savedLabel");
            _tooltips = new TooltipPresenter(menu);

            _pendingSave = menu.schedule.Execute(Save);
            _pendingSave.Pause();
            _hideSavedLabel = menu.schedule.Execute(() => _savedLabel.RemoveFromClassList(SavedLabelVisibleClass));
            _hideSavedLabel.Pause();

            GameSettings.Changed += OnSettingsChanged;
            KeyBindings.Changed += OnBindingsChanged;
        }

        /// <summary>Échap sert à annuler la saisie d'une touche : l'écran ne doit pas fermer le menu.</summary>
        public bool IsCapturingKeys => _keyBindings.IsCapturingKeys;

        // Relu à chaque ouverture : F11 ou un micro branché entre-temps changent ce qu'il faut afficher.
        public void Refresh()
        {
            foreach (ISettingsBinder binder in _binders)
                binder.Refresh();
        }

        /// <summary>Écrit tout de suite un changement encore en attente (menu fermé avant le délai).</summary>
        public void Save()
        {
            if (!_hasPendingSettings && !_hasPendingBindings)
                return;
            _pendingSave.Pause();
            if (_hasPendingSettings)
                GameSettings.Save();
            if (_hasPendingBindings)
                KeyBindings.Save();
            _hasPendingSettings = false;
            _hasPendingBindings = false;

            _savedLabel.AddToClassList(SavedLabelVisibleClass);
            _hideSavedLabel.ExecuteLater(SavedLabelDurationMs);
        }

        public void Dispose()
        {
            Save();
            GameSettings.Changed -= OnSettingsChanged;
            KeyBindings.Changed -= OnBindingsChanged;
            foreach (ISettingsBinder binder in _binders)
                binder.Dispose();
            _tooltips.Dispose();
        }

        private void OnSettingsChanged()
        {
            _hasPendingSettings = true;
            _pendingSave.ExecuteLater(SaveDelayMs);
        }

        private void OnBindingsChanged()
        {
            _hasPendingBindings = true;
            _pendingSave.ExecuteLater(SaveDelayMs);
        }
    }
}
