using System.Collections.Generic;
using Anachronism.Core;
using UnityEngine;
using UnityEngine.UIElements;

namespace Anachronism.UI
{
    public sealed class GraphicsSettingsBinder : ISettingsBinder
    {
        private readonly Toggle _fullScreenToggle;
        private readonly DropdownField _resolutionDropdown;
        private readonly Toggle _vSyncToggle;
        private readonly List<Vector2Int> _resolutions = new();
        private readonly List<string> _resolutionLabels = new();

        public GraphicsSettingsBinder(VisualElement menu)
        {
            _fullScreenToggle = menu.Q<Toggle>("fullScreenToggle");
            _resolutionDropdown = menu.Q<DropdownField>("resolutionDropdown");
            _vSyncToggle = menu.Q<Toggle>("vSyncToggle");
            // TODO (Olivier) : la qualité attend les niveaux URP (validation de l'art pour le niveau Basse).
            menu.Q<DropdownField>("qualityDropdown").SetEnabled(false);

            _fullScreenToggle.RegisterValueChangedCallback(OnFullScreenChanged);
            _resolutionDropdown.RegisterValueChangedCallback(OnResolutionChanged);
            _vSyncToggle.RegisterValueChangedCallback(OnVSyncChanged);
        }

        public void Refresh()
        {
            _fullScreenToggle.SetValueWithoutNotify(Screen.fullScreenMode != FullScreenMode.Windowed);
            _vSyncToggle.SetValueWithoutNotify(PreferencesService.IsVSync);

            _resolutions.Clear();
            _resolutionLabels.Clear();
            Resolution[] available = Screen.resolutions;
            // Plusieurs fréquences par taille : on ne garde que la taille, la plus grande en premier.
            for (int i = available.Length - 1; i >= 0; i--)
            {
                var size = new Vector2Int(available[i].width, available[i].height);
                if (_resolutions.Contains(size))
                    continue;
                _resolutions.Add(size);
                _resolutionLabels.Add(Label(size));
            }

            _resolutionDropdown.choices = _resolutionLabels;
            _resolutionDropdown.SetValueWithoutNotify(Label(new Vector2Int(Screen.width, Screen.height)));
        }

        public void Dispose()
        {
            _fullScreenToggle.UnregisterValueChangedCallback(OnFullScreenChanged);
            _resolutionDropdown.UnregisterValueChangedCallback(OnResolutionChanged);
            _vSyncToggle.UnregisterValueChangedCallback(OnVSyncChanged);
        }

        private void OnVSyncChanged(ChangeEvent<bool> changed) => PreferencesService.IsVSync = changed.newValue;

        private void OnFullScreenChanged(ChangeEvent<bool> changed) => PreferencesService.IsFullScreen = changed.newValue;

        private void OnResolutionChanged(ChangeEvent<string> changed)
        {
            int index = _resolutionLabels.IndexOf(changed.newValue);
            if (index < 0)
                return;
            Vector2Int size = _resolutions[index];
            PreferencesService.SetResolution(size.x, size.y);
        }

        private static string Label(Vector2Int size) => $"{size.x} × {size.y}";
    }
}
