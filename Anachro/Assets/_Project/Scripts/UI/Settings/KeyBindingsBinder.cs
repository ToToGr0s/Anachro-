using System;
using System.Collections.Generic;
using Anachronism.Core;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace Anachronism.UI
{
    /// <summary>
    /// Liste des touches de l'onglet Commandes (clavier et souris) : un clic puis une touche pour la changer, Échap pour
    /// annuler. Une touche déjà prise est échangée avec l'ancienne. Les touches fixes (Échap, F1 à F11) restent hors de portée.
    /// </summary>
    public sealed class KeyBindingsBinder : ISettingsBinder
    {
        private const string RowClass = "settings-menu__binding";
        private const string KeyClass = "settings-menu__binding-key";
        private const string ListeningClass = "settings-menu__binding-key--listening";
        private const string ListeningText = "Appuie sur une touche…";

        private static readonly Slot[] Slots =
        {
            new("Move", "forward", 0, "Avancer"),
            new("Move", "backward", 0, "Reculer"),
            new("Move", "left", 0, "Aller à gauche"),
            new("Move", "right", 0, "Aller à droite"),
            new("Jump", null, 0, "Sauter"),
            new("Sprint", null, 0, "Courir"),
            new("Place", null, 0, "Poser / tirer"),
            new("SelectSize", null, 0, "Anachronisme petit"),
            new("SelectSize", null, 1, "Anachronisme moyen"),
            new("SelectSize", null, 2, "Anachronisme grand"),
            new("PushToTalk", null, 0, "Parler (appuyer pour parler)")
        };

        // Lues directement par le code (menu, panneaux de dev, affichage) : les prendre déclencherait deux choses à la fois.
        private static readonly string[] ReservedPaths =
        {
            "<Keyboard>/anyKey", "<Keyboard>/escape", "<Keyboard>/f1", "<Keyboard>/f2", "<Keyboard>/f5", "<Keyboard>/f7",
            "<Keyboard>/f11", "<Mouse>/press"
        };

        private readonly List<Row> _rows = new();
        private readonly Button _resetButton;
        private InputActionRebindingExtensions.RebindingOperation _operation;
        private int _rebindEndFrame = -1;

        /// <summary>
        /// Une touche est attendue, ou la saisie vient de finir à cette image : l'Échap qui l'annule ne doit pas aussi
        /// fermer le menu (les écrans lisent Échap dans leur Update, après l'annulation).
        /// </summary>
        public bool IsCapturingKeys => _operation != null || _rebindEndFrame == Time.frameCount;

        public KeyBindingsBinder(VisualElement menu)
        {
            _resetButton = menu.Q<Button>("resetBindingsButton");
            InputActionAsset actions = KeyBindings.Actions;
            if (actions == null)
            {
                _resetButton.SetEnabled(false);
                return;
            }

            ScrollView list = menu.Q<ScrollView>("bindingsList");
            foreach (Slot slot in Slots)
            {
                InputAction action = actions.FindAction(slot.ActionName);
                int bindingIndex = action != null ? FindBindingIndex(action, slot) : -1;
                if (bindingIndex < 0)
                    continue;

                var row = new Row(action, bindingIndex, slot.Label);
                row.Key.clicked += () => StartRebind(row);
                list.Add(row.Root);
                _rows.Add(row);
            }
            _resetButton.clicked += OnResetClicked;
        }

        public void Refresh()
        {
            _operation?.Cancel();
            foreach (Row row in _rows)
                row.ShowBinding();
        }

        public void Dispose()
        {
            _operation?.Cancel();
            _resetButton.clicked -= OnResetClicked;
            foreach (Row row in _rows)
                row.Root.RemoveFromHierarchy();
            _rows.Clear();
        }

        private void StartRebind(Row row)
        {
            _operation?.Cancel();

            InputAction action = row.Action;
            bool wasEnabled = action.enabled;
            string previousPath = action.bindings[row.BindingIndex].effectivePath;
            // Une action active ne peut pas être reconfigurée (en jeu, appuyer pour parler reste active menu ouvert).
            action.Disable();
            row.Key.text = ListeningText;
            row.Key.AddToClassList(ListeningClass);

            _operation = action.PerformInteractiveRebinding(row.BindingIndex)
                .WithControlsHavingToMatchPath("<Keyboard>")
                .WithControlsHavingToMatchPath("<Mouse>")
                .WithExpectedControlType("Button")
                .WithCancelingThrough("<Keyboard>/escape")
                // Le clic qui sert de touche ne doit pas aussi cliquer dans le menu.
                .WithMatchingEventsBeingSuppressed()
                .OnComplete(_ => EndRebind(row, previousPath, wasEnabled, true))
                .OnCancel(_ => EndRebind(row, previousPath, wasEnabled, false));
            foreach (string reservedPath in ReservedPaths)
                _operation.WithControlsExcluding(reservedPath);
            _operation.Start();
        }

        private void EndRebind(Row row, string previousPath, bool wasEnabled, bool isCompleted)
        {
            _operation.Dispose();
            _operation = null;
            _rebindEndFrame = Time.frameCount;
            row.Key.RemoveFromClassList(ListeningClass);
            if (wasEnabled)
                row.Action.Enable();

            if (isCompleted)
                SwapDuplicate(row, previousPath);
            foreach (Row each in _rows)
                each.ShowBinding();
            if (isCompleted)
                KeyBindings.NotifyChanged();
        }

        private void SwapDuplicate(Row changed, string previousPath)
        {
            string newPath = changed.EffectivePath;
            foreach (Row other in _rows)
            {
                if (other != changed && other.EffectivePath == newPath)
                    other.Action.ApplyBindingOverride(other.BindingIndex, previousPath);
            }
        }

        private void OnResetClicked()
        {
            _operation?.Cancel();
            KeyBindings.Actions.RemoveAllBindingOverrides();
            foreach (Row row in _rows)
                row.ShowBinding();
            KeyBindings.NotifyChanged();
        }

        private static int FindBindingIndex(InputAction action, Slot slot)
        {
            int occurrence = 0;
            for (int i = 0; i < action.bindings.Count; i++)
            {
                InputBinding binding = action.bindings[i];
                if (slot.PartName != null)
                {
                    if (binding.isPartOfComposite && string.Equals(binding.name, slot.PartName, StringComparison.OrdinalIgnoreCase))
                        return i;
                }
                else if (!binding.isComposite && !binding.isPartOfComposite && occurrence++ == slot.Occurrence)
                {
                    return i;
                }
            }
            return -1;
        }

        private readonly struct Slot
        {
            public readonly string ActionName;
            public readonly string PartName;
            public readonly int Occurrence;
            public readonly string Label;

            public Slot(string actionName, string partName, int occurrence, string label)
            {
                ActionName = actionName;
                PartName = partName;
                Occurrence = occurrence;
                Label = label;
            }
        }

        private sealed class Row
        {
            public readonly InputAction Action;
            public readonly int BindingIndex;
            public readonly VisualElement Root = new();
            public readonly Button Key = new();

            public Row(InputAction action, int bindingIndex, string label)
            {
                Action = action;
                BindingIndex = bindingIndex;
                Root.AddToClassList(RowClass);
                Root.Add(new Label(label));
                Key.AddToClassList(KeyClass);
                Root.Add(Key);
            }

            public string EffectivePath => Action.bindings[BindingIndex].effectivePath;

            public void ShowBinding() => Key.text = Action.GetBindingDisplayString(BindingIndex);
        }
    }
}
