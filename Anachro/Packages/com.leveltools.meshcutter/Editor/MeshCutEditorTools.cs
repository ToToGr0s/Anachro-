using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEditor.Overlays;
using UnityEditor.Toolbars;
using UnityEngine;
using UnityEngine.UIElements;

namespace LevelTools.MeshCutting.EditorTools
{
    /// <summary>
    /// Contexte d'outil « Mesh Cutter » (menu Contexte en haut de la colonne d'outils, comme ProBuilder).
    /// Toujours proposé (objet découpable ou découpe sélectionnés). Une fois actif, les outils natifs Déplacer / Tourner /
    /// Échelle d'Unity agissent sur les points des découpes (ou sur toute la découpe active sans sélection de points).
    /// </summary>
    [EditorToolContext("Mesh Cutter")]
    sealed class MeshCutToolContext : EditorToolContext
    {
        protected override Type GetEditorToolType(Tool tool)
        {
            switch (tool)
            {
                case Tool.Move: return typeof(MeshCutMoveTool);
                case Tool.Rotate: return typeof(MeshCutRotateTool);
                case Tool.Scale: return typeof(MeshCutScaleTool);
                case Tool.Rect:
                case Tool.Transform: return typeof(MeshCutSelectTool);
                default: return null; // Vue (main) : navigation normale
            }
        }
    }

    abstract class MeshCutToolBase : EditorTool
    {
        protected abstract MeshCutSceneGUI.EditMode Mode { get; }
        public override void OnToolGUI(EditorWindow window) => MeshCutSceneGUI.ToolGUI(window as SceneView, Mode);
    }

    [EditorTool("Déplacer (Mesh Cutter)", null, typeof(MeshCutToolContext))]
    sealed class MeshCutMoveTool : MeshCutToolBase
    {
        protected override MeshCutSceneGUI.EditMode Mode => MeshCutSceneGUI.EditMode.Move;
        public override GUIContent toolbarIcon => new GUIContent(EditorGUIUtility.IconContent("d_MoveTool").image,
            "Déplacer : les points sélectionnés, ou toute la découpe");
    }

    [EditorTool("Tourner (Mesh Cutter)", null, typeof(MeshCutToolContext))]
    sealed class MeshCutRotateTool : MeshCutToolBase
    {
        protected override MeshCutSceneGUI.EditMode Mode => MeshCutSceneGUI.EditMode.Rotate;
        public override GUIContent toolbarIcon => new GUIContent(EditorGUIUtility.IconContent("d_RotateTool").image,
            "Tourner : les points sélectionnés dans leur plan, ou toute la découpe");
    }

    [EditorTool("Échelle (Mesh Cutter)", null, typeof(MeshCutToolContext))]
    sealed class MeshCutScaleTool : MeshCutToolBase
    {
        protected override MeshCutSceneGUI.EditMode Mode => MeshCutSceneGUI.EditMode.Scale;
        public override GUIContent toolbarIcon => new GUIContent(EditorGUIUtility.IconContent("d_ScaleTool").image,
            "Échelle : les points sélectionnés, ou toute la forme");
    }

    [EditorTool("Sélection (Mesh Cutter)", null, typeof(MeshCutToolContext))]
    sealed class MeshCutSelectTool : MeshCutToolBase
    {
        protected override MeshCutSceneGUI.EditMode Mode => MeshCutSceneGUI.EditMode.Points;
        public override GUIContent toolbarIcon => new GUIContent(EditorGUIUtility.IconContent("d_RectTool").image,
            "Sélection : clic, Maj+clic, cadre ; glisser un point déplace la sélection");
    }

    // --- Overlay natif (colonne de gauche) : Éditer, Ajouter, Forme, Évasé, Triangles, Panneau -------------

    [Overlay(typeof(SceneView), OverlayId, "Mesh Cutter", true,
        defaultDockZone = DockZone.LeftToolbar, defaultDockPosition = DockPosition.Top, defaultLayout = Layout.VerticalToolbar)]
    sealed class MeshCutOptionsOverlay : ToolbarOverlay
    {
        public const string OverlayId = "LevelTools.MeshCutter.Toolbar.v3";
        MeshCutOptionsOverlay() : base(EditToggle.Id, AddCutButton.Id, ShapeButton.Id, TaperToggle.Id, WireToggle.Id, PanelButton.Id) { }
    }

    /// <summary>Affiche l'overlay dans toutes les vues Scène dès qu'un objet découpable (ou une découpe) est
    /// sélectionné : un état "masqué" mémorisé par Unity ne doit pas cacher l'outil.</summary>
    [InitializeOnLoad]
    static class MeshCutOverlayShower
    {
        static MeshCutOverlayShower()
        {
            Selection.selectionChanged += Show;
            EditorApplication.delayCall += Show;
        }

        static void Show()
        {
            if (MeshCutSceneGUI.TargetFromSelection(out _) == null) return;
            foreach (SceneView view in SceneView.sceneViews)
                if (view.TryGetOverlay(MeshCutOptionsOverlay.OverlayId, out Overlay overlay))
                {
                    overlay.displayed = true;
                    overlay.collapsed = false;
                }
        }
    }

    static class OverlayUtil
    {
        public static MeshCutVolume FocusCut()
        {
            MeshCutSceneGUI.TargetFromSelection(out var cut);
            return cut;
        }
    }

    [EditorToolbarElement(Id, typeof(SceneView))]
    sealed class EditToggle : EditorToolbarToggle
    {
        public const string Id = "MeshCutter/Edit";
        public EditToggle()
        {
            icon = EditorGUIUtility.IconContent("d_EditCollider").image as Texture2D;
            tooltip = "Éditer les découpes (contexte Mesh Cutter) : Déplacer / Tourner / Échelle agissent sur les points";
            this.RegisterValueChangedCallback(evt =>
            {
                if (evt.newValue) MeshCutSceneGUI.EnterContext();
                else EditorApplication.delayCall += () => ToolManager.SetActiveContext<GameObjectToolContext>();
            });
            schedule.Execute(() => SetValueWithoutNotify(MeshCutSceneGUI.ContextActive)).Every(200);
        }
    }

    [EditorToolbarElement(Id, typeof(SceneView))]
    sealed class AddCutButton : EditorToolbarButton
    {
        public const string Id = "MeshCutter/Add";
        public AddCutButton()
        {
            icon = EditorGUIUtility.IconContent("d_Toolbar Plus").image as Texture2D;
            tooltip = "Ajouter une découpe : cliquer ensuite sur la surface (Échap pour annuler)";
            clicked += () =>
            {
                var target = MeshCutSceneGUI.TargetFromSelection(out _);
                if (target == null) return;
                MeshCutSceneGUI.PlacementTarget = target;
                SceneView.lastActiveSceneView?.Focus();
                SceneView.RepaintAll();
            };
        }
    }

    [EditorToolbarElement(Id, typeof(SceneView))]
    sealed class ShapeButton : EditorToolbarButton
    {
        public const string Id = "MeshCutter/Shape";
        public ShapeButton()
        {
            icon = EditorGUIUtility.IconContent("d_MeshFilter Icon").image as Texture2D;
            tooltip = "Forme : remplacer le contour de la découpe active (garde sa taille)";
            clicked += () => { var cut = OverlayUtil.FocusCut(); if (cut != null) MeshCutSceneGUI.ShowShapeMenu(cut); };
        }
    }

    /// <summary>Bascule liée à un réglage de la découpe active (grisée sans découpe active).</summary>
    abstract class CutToggle : EditorToolbarToggle
    {
        protected CutToggle(string glyph, string tip)
        {
            text = glyph;
            tooltip = tip;
            this.RegisterValueChangedCallback(evt =>
            {
                var cut = OverlayUtil.FocusCut();
                if (cut == null) { SetValueWithoutNotify(false); return; }
                Undo.RecordObject(cut, tip);
                Apply(cut, evt.newValue);
                cut.Target?.RefreshIfChanged();
                SceneView.RepaintAll();
            });
            // Rafraîchi régulièrement : la découpe active change par clic dans la scène.
            schedule.Execute(Sync).Every(250);
            Sync();
        }

        void Sync()
        {
            var cut = OverlayUtil.FocusCut();
            SetEnabled(cut != null);
            SetValueWithoutNotify(cut != null && Read(cut));
        }

        protected abstract bool Read(MeshCutVolume cut);
        protected abstract void Apply(MeshCutVolume cut, bool on);
    }

    [EditorToolbarElement(Id, typeof(SceneView))]
    sealed class TaperToggle : CutToggle
    {
        public const string Id = "MeshCutter/Taper";
        public TaperToggle() : base("◺", "Évasé : le fond a ses propres points") { }
        protected override bool Read(MeshCutVolume cut) => cut.taper;
        protected override void Apply(MeshCutVolume cut, bool on)
        {
            if (on && (cut.backPoints == null || cut.backPoints.Count != cut.points.Count)) cut.backPoints = new List<Vector2>(cut.points);
            cut.taper = on;
        }
    }

    [EditorToolbarElement(Id, typeof(SceneView))]
    sealed class WireToggle : EditorToolbarToggle
    {
        public const string Id = "MeshCutter/Wire";
        public WireToggle()
        {
            text = "△";
            tooltip = "Afficher les triangles du mesh découpé";
            SetValueWithoutNotify(MeshCutSceneGUI.ShowWireframe);
            this.RegisterValueChangedCallback(evt => MeshCutSceneGUI.ShowWireframe = evt.newValue);
        }
    }

    [EditorToolbarElement(Id, typeof(SceneView))]
    sealed class PanelButton : EditorToolbarButton
    {
        public const string Id = "MeshCutter/Panel";
        public PanelButton()
        {
            text = "⚙";
            tooltip = "Panneau Mesh Cutter : dimensions, coordonnées, réglages";
            clicked += MeshCutterWindow.Open;
        }
    }
}
