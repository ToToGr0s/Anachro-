using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace Anachronism.UI
{
    /// <summary>
    /// Bulle d'aide du menu Options : affiche l'attribut tooltip de l'option survolée ou sélectionnée au clavier.
    /// Les tooltips natifs de UI Toolkit ne s'affichent que dans l'Editor, pas en jeu.
    /// </summary>
    public sealed class TooltipPresenter : IDisposable
    {
        private const long ShowDelayMs = 400;
        private const float Gap = 6f;
        // Au-delà, la bulle passe au-dessus de l'option pour ne pas sortir de l'écran.
        private const float FlipAboveRatio = 0.7f;
        private const string BubbleClass = "settings-menu__tooltip";
        private const string VisibleClass = "settings-menu__tooltip--visible";

        private readonly VisualElement _container;
        private readonly Label _bubble;
        private readonly List<VisualElement> _targets = new();
        private readonly IVisualElementScheduledItem _showLater;
        private VisualElement _current;

        public TooltipPresenter(VisualElement menu)
        {
            _container = menu.Q<VisualElement>("settingsRoot");
            _bubble = new Label { pickingMode = PickingMode.Ignore };
            _bubble.AddToClassList(BubbleClass);
            _container.Add(_bubble);

            _showLater = _container.schedule.Execute(Show);
            _showLater.Pause();

            menu.Query<VisualElement>().Where(element => !string.IsNullOrEmpty(element.tooltip)).ForEach(_targets.Add);
            foreach (VisualElement target in _targets)
            {
                target.RegisterCallback<PointerEnterEvent>(OnPointerEnter);
                target.RegisterCallback<PointerLeaveEvent>(OnPointerLeave);
                target.RegisterCallback<FocusInEvent>(OnFocusIn);
                target.RegisterCallback<FocusOutEvent>(OnFocusOut);
            }
        }

        public void Dispose()
        {
            foreach (VisualElement target in _targets)
            {
                target.UnregisterCallback<PointerEnterEvent>(OnPointerEnter);
                target.UnregisterCallback<PointerLeaveEvent>(OnPointerLeave);
                target.UnregisterCallback<FocusInEvent>(OnFocusIn);
                target.UnregisterCallback<FocusOutEvent>(OnFocusOut);
            }
            _bubble.RemoveFromHierarchy();
        }

        private void OnPointerEnter(PointerEnterEvent entered) => Target((VisualElement)entered.currentTarget);

        private void OnPointerLeave(PointerLeaveEvent left) => Hide((VisualElement)left.currentTarget);

        private void OnFocusIn(FocusInEvent focused) => Target((VisualElement)focused.currentTarget);

        private void OnFocusOut(FocusOutEvent unfocused) => Hide((VisualElement)unfocused.currentTarget);

        private void Target(VisualElement target)
        {
            _current = target;
            _bubble.RemoveFromClassList(VisibleClass);
            _showLater.ExecuteLater(ShowDelayMs);
        }

        private void Hide(VisualElement target)
        {
            if (_current != target)
                return;
            _current = null;
            _showLater.Pause();
            _bubble.RemoveFromClassList(VisibleClass);
        }

        private void Show()
        {
            if (_current == null)
                return;

            _bubble.text = _current.tooltip;
            Rect target = _current.worldBound;
            Vector2 topLeft = _container.WorldToLocal(new Vector2(target.xMin, target.yMin));
            Vector2 bottomLeft = _container.WorldToLocal(new Vector2(target.xMin, target.yMax));
            float containerHeight = _container.layout.height;

            _bubble.style.left = topLeft.x;
            if (bottomLeft.y > containerHeight * FlipAboveRatio)
            {
                _bubble.style.top = StyleKeyword.Auto;
                _bubble.style.bottom = containerHeight - topLeft.y + Gap;
            }
            else
            {
                _bubble.style.bottom = StyleKeyword.Auto;
                _bubble.style.top = bottomLeft.y + Gap;
            }
            _bubble.BringToFront();
            _bubble.AddToClassList(VisibleClass);
        }
    }
}
