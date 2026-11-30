using System.Collections.Generic;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEngine;
using UnityEngine.Rendering;

namespace LevelTools.MeshCutting.EditorTools
{
    /// <summary>
    /// Vue Scène, active dès qu'un objet découpable ou une de ses découpes est sélectionné.
    /// • Barre d'outils en haut de la vue (modes, ajout, bascules, formes).
    /// • Une seule découpe éditable : celle sélectionnée (clic à l'intérieur d'un contour pour en choisir une).
    /// • Points façon ProBuilder : clic, Maj+clic, cadre, Ctrl+A ; glisser déplace toute la sélection ;
    ///   clic sur un bord = ses deux points ; double-clic sur un bord = nouveau point ; Suppr ; Échap.
    /// • Modes Déplacer / Tourner / Échelle : sur la sélection de points, ou sur toute la découpe sinon.
    /// </summary>
    [InitializeOnLoad]
    static class MeshCutSceneGUI
    {
        const string PrefWire = "LevelTools.MeshCutter.ShowTriangles";
        const string PrefVolumes = "LevelTools.MeshCutter.ShowVolumes";

        static readonly Color WireColor = new Color(0.15f, 0.9f, 1f, 0.7f);
        static readonly Color WireHiddenColor = new Color(0.15f, 0.9f, 1f, 0.08f);
        static readonly Color VolumeFill = new Color(1f, 0.35f, 0.2f, 0.12f);
        static readonly Color VolumeEdge = new Color(1f, 0.55f, 0.2f, 1f);
        static readonly Color VolumeEdgeDim = new Color(1f, 0.55f, 0.2f, 0.35f);
        static readonly Color PointColor = new Color(1f, 1f, 1f, 0.95f);
        static readonly Color SelectedColor = new Color(1f, 0.82f, 0.15f, 1f);
        static readonly Color HoverColor = new Color(0.35f, 0.85f, 1f, 1f);
        static readonly Color BackColor = new Color(0.65f, 0.55f, 1f, 1f);
        static readonly Color BackColorDim = new Color(0.65f, 0.55f, 1f, 0.35f);
        static readonly Color MarqueeFill = new Color(0.35f, 0.65f, 1f, 0.12f);
        static readonly Color MarqueeEdge = new Color(0.35f, 0.65f, 1f, 0.8f);

        const float PickPoint = 10f;  // pixels
        const float PickEdge = 7f;

        public static bool ShowWireframe
        {
            get => EditorPrefs.GetBool(PrefWire, true);
            set { EditorPrefs.SetBool(PrefWire, value); SceneView.RepaintAll(); }
        }

        public static bool ShowVolumes
        {
            get => EditorPrefs.GetBool(PrefVolumes, true);
            set { EditorPrefs.SetBool(PrefVolumes, value); SceneView.RepaintAll(); }
        }

        /// <summary>Objet sur lequel le prochain clic dans la scène pose une découpe (null = inactif).</summary>
        public static MeshCutTarget PlacementTarget;

        // --- Mode et sélection de points -------------------------------------------------------------

        public enum EditMode { Points, Move, Rotate, Scale }
        static EditMode mode = EditMode.Points;
        public static event System.Action ModeChanged;
        public static EditMode Mode
        {
            get => mode;
            set { if (mode == value) return; mode = value; ModeChanged?.Invoke(); SceneView.RepaintAll(); }
        }

        static MeshCutVolume selCut;
        static MeshCutVolume focusCut; // découpe en cours d'édition (l'objet découpé reste sélectionné, comme ProBuilder)

        /// <summary>Le contexte d'outil « Mesh Cutter » est actif (menu Contexte de la colonne d'outils).</summary>
        public static bool ContextActive => ToolManager.activeContextType == typeof(MeshCutToolContext);

        /// <summary>Édite cette découpe : sélectionne son objet, active le contexte Mesh Cutter.</summary>
        public static void Focus(MeshCutVolume cut)
        {
            if (cut == null || cut.Target == null) return;
            focusCut = cut;
            ClearPoints(cut);
            Selection.activeGameObject = cut.Target.gameObject;
            EnterContext();
            RepaintWindows();
        }

        /// <summary>Active le contexte Mesh Cutter à la frame suivante : juste après une sélection ou l'ajout du
        /// composant, Unity ne le propose pas encore (il lèverait une exception).</summary>
        public static void EnterContext(int retries = 3)
        {
            EditorApplication.delayCall += () =>
            {
                if (ContextActive) return;
                try { ToolManager.SetActiveContext<MeshCutToolContext>(); }
                catch (System.InvalidOperationException) { if (retries > 0) EnterContext(retries - 1); }
                SceneView.RepaintAll();
            };
        }
        static readonly HashSet<int> selFront = new HashSet<int>();
        static readonly HashSet<int> selBackSet = new HashSet<int>();

        static HashSet<int> Set(bool back) => back ? selBackSet : selFront;
        public static int SelectedCount(MeshCutVolume cut) => cut == selCut ? selFront.Count + selBackSet.Count : 0;
        public static bool IsSelected(MeshCutVolume cut, int index, bool back) => cut == selCut && Set(back).Contains(index);

        public static void Select(MeshCutVolume cut, int index, bool back)
        {
            ClearPoints(cut);
            if (index >= 0) Set(back).Add(index);
            SceneView.RepaintAll();
        }

        static void ClearPoints(MeshCutVolume cut)
        {
            selCut = cut;
            selFront.Clear();
            selBackSet.Clear();
        }

        public static void SelectAll(MeshCutVolume cut)
        {
            ClearPoints(cut);
            for (int i = 0; i < cut.points.Count; i++) selFront.Add(i);
            if (HasBack(cut)) for (int i = 0; i < cut.backPoints.Count; i++) selBackSet.Add(i);
            SceneView.RepaintAll();
        }

        static bool HasBack(MeshCutVolume cut) =>
            cut.taper && cut.backPoints != null && cut.backPoints.Count == cut.points.Count && cut.depth > 0f;

        /// <summary>Supprime de la sélection les indices devenus invalides (annulation, suppression…).</summary>
        static void ValidateSelection(MeshCutVolume cut)
        {
            if (cut != selCut) { ClearPoints(cut); return; }
            selFront.RemoveWhere(i => i < 0 || i >= cut.points.Count);
            if (!HasBack(cut)) selBackSet.Clear();
            else selBackSet.RemoveWhere(i => i < 0 || i >= cut.backPoints.Count);
        }

        // Interaction en cours.
        enum Drag { None, Points, Marquee }
        static Drag drag;
        static Vector2 dragStartMouse;
        static Vector2 dragStartPlane;
        static float dragPlaneZ;
        static int dragAnchorIndex;
        static bool dragAnchorBack;
        static List<Vector2> dragFrontStart, dragBackStart;
        static int undoGroup;
        static int hoverPoint = -1, hoverEdge = -1;
        static bool hoverBack;
        static Vector3 scaleDrag = Vector3.one;
        static Quaternion discRot = Quaternion.identity;

        static readonly int PointsHash = "MeshCutPoints".GetHashCode();

        static Mesh wireMesh;
        static int wireVersion = -1;
        static Vector3[] wireLines;
        static readonly List<int> fillTris = new List<int>();

        static MeshCutSceneGUI()
        {
            SceneView.duringSceneGui -= OnSceneView;
            SceneView.duringSceneGui += OnSceneView;
        }

        /// <summary>Objet découpable concerné par la sélection (lui-même ou parent d'une découpe).</summary>
        public static MeshCutTarget TargetFromSelection(out MeshCutVolume focus)
        {
            focus = null;
            var go = Selection.activeGameObject;
            if (go == null) return null;
            if (go.TryGetComponent(out MeshCutVolume cut)) { focus = cut; return cut.Target; }
            var target = go.GetComponentInParent<MeshCutTarget>();
            if (target != null && focusCut != null && focusCut.Target == target && focusCut.isActiveAndEnabled) focus = focusCut;
            return target;
        }

        static void OnSceneView(SceneView view)
        {
            if (HandleMaterialDrop()) return;
            if (PlacementTarget != null) { HandlePlacement(PlacementTarget); DrawHint(view, null); return; }
            if (ContextActive) return; // l'édition passe par les outils du contexte (MeshCutToolContext)

            // Hors contexte : contours des découpes en lecture seule, rien d'autre.
            var target = TargetFromSelection(out _);
            if (target == null || !target.isActiveAndEnabled || Event.current.type != EventType.Repaint) return;
            var prevZ = Handles.zTest;
            if (ShowWireframe) DrawWireframe(target);
            if (ShowVolumes) foreach (var cut in target.Cuts) DrawVolume(target, cut, false);
            Handles.zTest = prevZ;
            Handles.matrix = Matrix4x4.identity;
        }

        /// <summary>Appelé par les outils du contexte Mesh Cutter (Déplacer / Tourner / Échelle / Rect).</summary>
        public static void ToolGUI(SceneView view, EditMode m)
        {
            if (view == null || PlacementTarget != null) return; // le placement par clic a la main
            var target = TargetFromSelection(out var focus);
            if (target == null || !target.isActiveAndEnabled) return;
            mode = m;
            Draw(target, focus);
            DrawHint(view, focus);
        }

        static GUIStyle hintStyle;

        /// <summary>Ligne d'aide discrète en bas de la vue.</summary>
        static void DrawHint(SceneView view, MeshCutVolume focus)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (hintStyle == null)
                hintStyle = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(1, 1, 1, 0.9f) } };
            string hint = PlacementTarget != null ? "Cliquez sur la surface pour poser la découpe · Échap : annuler"
                : focus == null ? "Mesh Cutter · cliquez dans un contour orange pour éditer cette découpe"
                : SelectedCount(focus) > 0
                    ? $"{SelectedCount(focus)} point(s) · Maj+clic : ajouter · cadre : sélection · Ctrl+A : tout · double-clic sur un bord : insérer · Suppr"
                    : "Clic ou cadre : sélectionner des points · sans sélection, l'outil agit sur toute la découpe";
            var size = hintStyle.CalcSize(new GUIContent(hint));
            var r = new Rect((view.position.width - size.x) * 0.5f - 8f, view.position.height - 48f, size.x + 16f, 18f);
            Handles.BeginGUI();
            EditorGUI.DrawRect(r, new Color(0, 0, 0, 0.45f));
            GUI.Label(r, hint, hintStyle);
            Handles.EndGUI();
        }

        public static void ShowShapeMenu(MeshCutVolume cut)
        {
            var menu = new GenericMenu();
            for (int i = 0; i < MeshCutShapes.Labels.Length; i++)
            {
                var shape = (MeshCutShapes.Shape)i;
                menu.AddItem(new GUIContent(MeshCutShapes.Labels[i]), false, () =>
                {
                    // Même boîte englobante que la forme actuelle : on ne change que le contour.
                    Vector2 mn = cut.points[0], mx = cut.points[0];
                    foreach (var p in cut.points) { mn = Vector2.Min(mn, p); mx = Vector2.Max(mx, p); }
                    var pts = MeshCutShapes.Make(shape, mx.x - mn.x, mx.y - mn.y, 16, Mathf.Min(mx.x - mn.x, mx.y - mn.y) * 0.3f, MeshCutShapes.Origin.Bas);
                    var offset = new Vector2((mn.x + mx.x) * 0.5f, mn.y);
                    for (int k = 0; k < pts.Count; k++) pts[k] += offset;
                    Undo.RecordObject(cut, "Forme de découpe");
                    cut.points = pts;
                    if (cut.taper) cut.backPoints = new List<Vector2>(pts);
                    ClearPoints(cut);
                    cut.Target?.RefreshIfChanged();
                    SceneView.RepaintAll();
                });
            }
            menu.ShowAsContext();
        }

        // --- Dessin et édition ------------------------------------------------------------------------

        static void Draw(MeshCutTarget target, MeshCutVolume focus)
        {
            Event e = Event.current;
            // Copie : un recalcul pendant le glisser reconstruit la liste interne des découpes.
            var cuts = new List<MeshCutVolume>(target.Cuts);
            CompareFunction prevZ = Handles.zTest;

            if (e.type == EventType.Repaint)
            {
                if (ShowWireframe) DrawWireframe(target);
                if (ShowVolumes)
                    foreach (var cut in cuts) DrawVolume(target, cut, cut == focus);
            }

            // Choisir une découpe : clic à l'intérieur de son contour (côté caméra).
            if (e.type == EventType.MouseDown && e.button == 0 && !e.alt && GUIUtility.hotControl == 0 && drag == Drag.None)
            {
                bool nearFocusHandle = focus != null && (NearestPoint(focus, e.mousePosition, out _, out _) || NearestEdge(focus, e.mousePosition, out _, out _));
                if (!nearFocusHandle)
                    foreach (var cut in cuts)
                    {
                        if (cut == focus || !FacesCamera(cut) || !InsideOutline(cut, e.mousePosition)) continue;
                        focusCut = cut;
                        // Si c'est une découpe qui est sélectionnée (pas l'objet), la sélection suit.
                        var sel = Selection.activeGameObject;
                        if (sel != null && sel.GetComponent<MeshCutVolume>() != null) Selection.activeGameObject = cut.gameObject;
                        ClearPoints(cut);
                        RepaintWindows();
                        e.Use();
                        return;
                    }
            }

            if (focus == null || !cuts.Contains(focus)) { Handles.zTest = prevZ; return; }
            ValidateSelection(focus);
            Handles.zTest = CompareFunction.Always;

            // Poignée de l'outil (sélection de points, ou toute la découpe), puis sélection / glisser des points.
            if (mode != EditMode.Points)
            {
                if (SelectedCount(focus) > 0) TransformSelection(focus, target);
                else DrawTransformHandle(focus, target);
            }
            EditPoints(focus, target, e);

            DepthArrow(focus, target);
            HandleKeys(e, focus, target);
            Handles.matrix = Matrix4x4.identity;
            Handles.zTest = prevZ;
        }

        // Anneaux de la découpe : avant (z = 0) et fond séparé (z = profondeur) s'il existe.
        static List<Vector2> Ring(MeshCutVolume cut, bool back) => back ? cut.backPoints : cut.points;
        static float RingZ(MeshCutVolume cut, bool back) => back ? cut.depth : 0f;

        static Vector2 ToScreen(MeshCutVolume cut, Vector2 p, float z) =>
            HandleUtility.WorldToGUIPoint(cut.transform.TransformPoint(new Vector3(p.x, p.y, z)));

        static bool NearestPoint(MeshCutVolume cut, Vector2 mouse, out int index, out bool back)
        {
            index = -1; back = false;
            float best = PickPoint;
            for (int r = 0; r < (HasBack(cut) ? 2 : 1); r++)
            {
                var pts = Ring(cut, r == 1);
                for (int i = 0; i < pts.Count; i++)
                {
                    float d = Vector2.Distance(ToScreen(cut, pts[i], RingZ(cut, r == 1)), mouse);
                    if (d < best) { best = d; index = i; back = r == 1; }
                }
            }
            return index >= 0;
        }

        static bool NearestEdge(MeshCutVolume cut, Vector2 mouse, out int index, out bool back)
        {
            index = -1; back = false;
            float best = PickEdge;
            for (int r = 0; r < (HasBack(cut) ? 2 : 1); r++)
            {
                var pts = Ring(cut, r == 1);
                float z = RingZ(cut, r == 1);
                for (int i = 0; i < pts.Count; i++)
                {
                    float d = HandleUtility.DistancePointToLineSegment(mouse, ToScreen(cut, pts[i], z), ToScreen(cut, pts[(i + 1) % pts.Count], z));
                    if (d < best) { best = d; index = i; back = r == 1; }
                }
            }
            return index >= 0;
        }

        static bool InsideOutline(MeshCutVolume cut, Vector2 mouse)
        {
            var pts = cut.points;
            if (pts == null || pts.Count < 3) return false;
            bool inside = false;
            for (int i = 0, j = pts.Count - 1; i < pts.Count; j = i++)
            {
                Vector2 a = ToScreen(cut, pts[i], 0f), b = ToScreen(cut, pts[j], 0f);
                if ((a.y > mouse.y) != (b.y > mouse.y) && mouse.x < (b.x - a.x) * (mouse.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
            }
            return inside;
        }

        /// <summary>Mode Points : sélection (clic, Maj+clic, cadre, bord), déplacement de la sélection, insertion.</summary>
        static void EditPoints(MeshCutVolume cut, MeshCutTarget target, Event e)
        {
            int id = GUIUtility.GetControlID(PointsHash, FocusType.Passive);
            switch (e.GetTypeForControl(id))
            {
                case EventType.Layout:
                    HandleUtility.AddDefaultControl(id); // les clics dans le vide servent au cadre de sélection
                    break;

                case EventType.MouseMove:
                {
                    int hp = -1, he = -1; bool hb = false;
                    if (NearestPoint(cut, e.mousePosition, out hp, out hb)) { }
                    else if (NearestEdge(cut, e.mousePosition, out he, out hb)) { }
                    if (hp != hoverPoint || he != hoverEdge || hb != hoverBack) { hoverPoint = hp; hoverEdge = he; hoverBack = hb; SceneView.RepaintAll(); }
                    break;
                }

                case EventType.MouseDown:
                {
                    if (e.button != 0 || e.alt || HandleUtility.nearestControl != id) break;
                    if (NearestPoint(cut, e.mousePosition, out int pi, out bool pb))
                    {
                        var set = Set(pb);
                        if (e.shift) { if (!set.Remove(pi)) set.Add(pi); }
                        else if (!set.Contains(pi)) { ClearPoints(cut); set.Add(pi); }
                        if (set.Contains(pi)) BeginPointDrag(cut, pi, pb, e, id);
                        e.Use();
                    }
                    else if (NearestEdge(cut, e.mousePosition, out int ei, out bool eb))
                    {
                        var pts = Ring(cut, eb);
                        int ej = (ei + 1) % pts.Count;
                        if (e.clickCount == 2) InsertPoint(cut, target, ei, eb, e);
                        else
                        {
                            if (!e.shift) ClearPoints(cut);
                            Set(eb).Add(ei); Set(eb).Add(ej);
                            BeginPointDrag(cut, ei, eb, e, id);
                        }
                        e.Use();
                    }
                    else
                    {
                        // Vide : cadre de sélection (un simple clic sans glisser = désélection, voir MouseUp).
                        drag = Drag.Marquee;
                        dragStartMouse = e.mousePosition;
                        GUIUtility.hotControl = id;
                        e.Use();
                    }
                    break;
                }

                case EventType.MouseDrag:
                    if (GUIUtility.hotControl != id) break;
                    if (drag == Drag.Points) DragPoints(cut, target, e);
                    SceneView.RepaintAll();
                    e.Use();
                    break;

                case EventType.MouseUp:
                    if (GUIUtility.hotControl != id) break;
                    if (drag == Drag.Marquee) EndMarquee(cut, e);
                    if (drag == Drag.Points) Undo.CollapseUndoOperations(undoGroup);
                    drag = Drag.None;
                    GUIUtility.hotControl = 0;
                    e.Use();
                    break;

                case EventType.Repaint:
                    DrawPointsAndHover(cut);
                    if (drag == Drag.Marquee) DrawMarquee(e.mousePosition);
                    break;
            }
        }

        static void BeginPointDrag(MeshCutVolume cut, int index, bool back, Event e, int id)
        {
            drag = Drag.Points;
            dragAnchorIndex = index;
            dragAnchorBack = back;
            dragPlaneZ = RingZ(cut, back);
            dragStartPlane = MouseOnPlane(cut.transform, dragPlaneZ, e.mousePosition, Ring(cut, back)[index]);
            dragFrontStart = new List<Vector2>(cut.points);
            dragBackStart = cut.backPoints != null ? new List<Vector2>(cut.backPoints) : null;
            undoGroup = Undo.GetCurrentGroup();
            GUIUtility.hotControl = id;
        }

        /// <summary>Déplace toute la sélection du même vecteur ; le magnétisme cale le point saisi sur la grille.</summary>
        static void DragPoints(MeshCutVolume cut, MeshCutTarget target, Event e)
        {
            var startList = dragAnchorBack ? dragBackStart : dragFrontStart;
            if (startList == null || dragAnchorIndex >= startList.Count) return;
            Vector2 now = MouseOnPlane(cut.transform, dragPlaneZ, e.mousePosition, startList[dragAnchorIndex]);
            Vector2 anchor = startList[dragAnchorIndex];
            Vector2 delta = Snap(cut.transform, anchor + (now - dragStartPlane)) - anchor;
            Undo.RecordObject(cut, "Déplacer des points de découpe");
            foreach (int i in selFront) if (i < cut.points.Count && i < dragFrontStart.Count) cut.points[i] = dragFrontStart[i] + delta;
            if (HasBack(cut) && dragBackStart != null)
                foreach (int i in selBackSet) if (i < cut.backPoints.Count && i < dragBackStart.Count) cut.backPoints[i] = dragBackStart[i] + delta;
            target.RefreshIfChanged();
        }

        static void EndMarquee(MeshCutVolume cut, Event e)
        {
            var rect = MarqueeRect(e.mousePosition);
            if (rect.width < 4 && rect.height < 4)
            {
                // Simple clic dans le vide : vide la sélection de points, ou choisit l'objet sous la souris.
                if (SelectedCount(cut) > 0 && !e.shift) ClearPoints(cut);
                else
                {
                    var picked = HandleUtility.PickGameObject(e.mousePosition, false);
                    Selection.activeGameObject = picked;
                }
                return;
            }
            if (!e.shift) ClearPoints(cut);
            for (int r = 0; r < (HasBack(cut) ? 2 : 1); r++)
            {
                var pts = Ring(cut, r == 1);
                for (int i = 0; i < pts.Count; i++)
                    if (rect.Contains(ToScreen(cut, pts[i], RingZ(cut, r == 1)))) Set(r == 1).Add(i);
            }
        }

        static Rect MarqueeRect(Vector2 mouse) =>
            Rect.MinMaxRect(Mathf.Min(dragStartMouse.x, mouse.x), Mathf.Min(dragStartMouse.y, mouse.y),
                Mathf.Max(dragStartMouse.x, mouse.x), Mathf.Max(dragStartMouse.y, mouse.y));

        static void DrawMarquee(Vector2 mouse)
        {
            var r = MarqueeRect(mouse);
            Handles.BeginGUI();
            EditorGUI.DrawRect(r, MarqueeFill);
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1), MarqueeEdge);
            EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1, r.width, 1), MarqueeEdge);
            EditorGUI.DrawRect(new Rect(r.x, r.y, 1, r.height), MarqueeEdge);
            EditorGUI.DrawRect(new Rect(r.xMax - 1, r.y, 1, r.height), MarqueeEdge);
            Handles.EndGUI();
        }

        static void DrawPointsAndHover(MeshCutVolume cut)
        {
            Handles.matrix = cut.transform.localToWorldMatrix;
            for (int r = 0; r < (HasBack(cut) ? 2 : 1); r++)
            {
                bool back = r == 1;
                var pts = Ring(cut, back);
                float z = RingZ(cut, back);
                if (hoverEdge >= 0 && hoverBack == back && hoverEdge < pts.Count && hoverPoint < 0)
                {
                    Handles.color = HoverColor;
                    Handles.DrawAAPolyLine(5f, V3(pts[hoverEdge], z), V3(pts[(hoverEdge + 1) % pts.Count], z));
                }
                for (int i = 0; i < pts.Count; i++)
                {
                    var pos = V3(pts[i], z);
                    bool sel = Set(back).Contains(i), hov = hoverPoint == i && hoverBack == back;
                    float size = HandleUtility.GetHandleSize(pos) * (sel ? 0.05f : 0.035f);
                    Handles.color = sel ? SelectedColor : hov ? HoverColor : back ? BackColor : PointColor;
                    Handles.DotHandleCap(0, pos, Quaternion.identity, size, EventType.Repaint);
                }
            }
        }

        /// <summary>Double-clic sur un bord : nouveau point à l'endroit cliqué (avant et fond restent synchronisés).</summary>
        static void InsertPoint(MeshCutVolume cut, MeshCutTarget target, int edge, bool back, Event e)
        {
            var pts = Ring(cut, back);
            int n = pts.Count;
            Vector2 a = pts[edge], b = pts[(edge + 1) % n], ab = b - a;
            Vector2 m = MouseOnPlane(cut.transform, RingZ(cut, back), e.mousePosition, a);
            float k = ab.sqrMagnitude > 0 ? Mathf.Clamp01(Vector2.Dot(m - a, ab) / ab.sqrMagnitude) : 0.5f;
            Undo.RecordObject(cut, "Ajouter un point de découpe");
            Vector2 q = Snap(cut.transform, a + ab * k);
            if (HasBack(cut))
            {
                var other = back ? cut.points : cut.backPoints;
                other.Insert(edge + 1, Vector2.Lerp(other[edge], other[(edge + 1) % n], k));
            }
            pts.Insert(edge + 1, q);
            cut.SyncBackCount();
            ClearPoints(cut);
            Set(back).Add(edge + 1);
            target.RefreshIfChanged();
        }

        // --- Modes Déplacer / Tourner / Échelle ------------------------------------------------------

        /// <summary>Sur une sélection de points : centre = moyenne des points sélectionnés (dans le plan local).</summary>
        static void TransformSelection(MeshCutVolume cut, MeshCutTarget target)
        {
            Vector3 c = Vector3.zero;
            int count = 0;
            foreach (int i in selFront) { c += V3(cut.points[i], 0f); count++; }
            if (HasBack(cut)) foreach (int i in selBackSet) { c += V3(cut.backPoints[i], cut.depth); count++; }
            if (count == 0) return;
            c /= count;
            Transform tr = cut.transform;
            Vector3 world = tr.TransformPoint(c);
            Vector2 c2 = c;

            switch (mode)
            {
                case EditMode.Move:
                {
                    Handles.matrix = Matrix4x4.identity;
                    EditorGUI.BeginChangeCheck();
                    Vector3 p = Handles.PositionHandle(world, tr.rotation);
                    if (EditorGUI.EndChangeCheck())
                    {
                        Vector3 local = tr.InverseTransformPoint(p);
                        Vector2 delta = Snap(tr, (Vector2)local) - c2;
                        ApplyToSelection(cut, "Déplacer des points", q => q + delta);
                        target.RefreshIfChanged();
                    }
                    break;
                }
                case EditMode.Rotate:
                {
                    Handles.matrix = Matrix4x4.identity;
                    if (GUIUtility.hotControl == 0) discRot = Quaternion.identity;
                    Handles.color = Handles.zAxisColor;
                    EditorGUI.BeginChangeCheck();
                    Quaternion r = Handles.Disc(discRot, world, tr.forward, HandleUtility.GetHandleSize(world) * 0.9f, false,
                        EditorSnapSettings.rotate);
                    if (EditorGUI.EndChangeCheck())
                    {
                        (Quaternion.Inverse(discRot) * r).ToAngleAxis(out float ang, out Vector3 axis);
                        discRot = r;
                        float a = ang * Mathf.Sign(Vector3.Dot(axis, tr.forward)) * Mathf.Deg2Rad;
                        float cs = Mathf.Cos(a), sn = Mathf.Sin(a);
                        ApplyToSelection(cut, "Tourner des points", q =>
                        {
                            Vector2 d = q - c2;
                            return c2 + new Vector2(d.x * cs - d.y * sn, d.x * sn + d.y * cs);
                        });
                        target.RefreshIfChanged();
                    }
                    break;
                }
                case EditMode.Scale:
                {
                    Handles.matrix = tr.localToWorldMatrix;
                    if (GUIUtility.hotControl == 0) scaleDrag = Vector3.one;
                    EditorGUI.BeginChangeCheck();
                    Vector3 sc = Handles.ScaleHandle(scaleDrag, c, Quaternion.identity, HandleUtility.GetHandleSize(c));
                    if (EditorGUI.EndChangeCheck())
                    {
                        var f = new Vector2(Safe(sc.x / scaleDrag.x), Safe(sc.y / scaleDrag.y));
                        scaleDrag = sc;
                        ApplyToSelection(cut, "Mettre des points à l'échelle", q => c2 + Vector2.Scale(q - c2, f));
                        target.RefreshIfChanged();
                    }
                    break;
                }
            }
        }

        static void ApplyToSelection(MeshCutVolume cut, string undo, System.Func<Vector2, Vector2> f)
        {
            Undo.RecordObject(cut, undo);
            foreach (int i in selFront) cut.points[i] = f(cut.points[i]);
            if (HasBack(cut)) foreach (int i in selBackSet) cut.backPoints[i] = f(cut.backPoints[i]);
        }

        /// <summary>Sans sélection de points : poignées Unity standard sur toute la découpe.
        /// L'échelle modifie la forme (points et profondeur), pas le Transform : les unités restent des mètres.</summary>
        static void DrawTransformHandle(MeshCutVolume cut, MeshCutTarget target)
        {
            Transform tr = cut.transform;
            Handles.matrix = Matrix4x4.identity;
            switch (mode)
            {
                case EditMode.Move:
                {
                    Quaternion rot = Tools.pivotRotation == PivotRotation.Local ? tr.rotation : Quaternion.identity;
                    EditorGUI.BeginChangeCheck();
                    Vector3 p = Handles.PositionHandle(tr.position, rot);
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(tr, "Déplacer la découpe");
                        tr.position = p;
                        target.RefreshIfChanged();
                    }
                    break;
                }
                case EditMode.Rotate:
                {
                    EditorGUI.BeginChangeCheck();
                    Quaternion r = Handles.RotationHandle(tr.rotation, tr.position);
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(tr, "Tourner la découpe");
                        tr.rotation = r;
                        target.RefreshIfChanged();
                    }
                    break;
                }
                case EditMode.Scale:
                {
                    Vector2 c = Vector2.zero;
                    foreach (var p in cut.points) c += p;
                    c /= Mathf.Max(1, cut.points.Count);
                    Handles.matrix = tr.localToWorldMatrix;
                    var pos = new Vector3(c.x, c.y, 0f);
                    if (GUIUtility.hotControl == 0) scaleDrag = Vector3.one;
                    EditorGUI.BeginChangeCheck();
                    Vector3 sc = Handles.ScaleHandle(scaleDrag, pos, Quaternion.identity, HandleUtility.GetHandleSize(pos));
                    if (EditorGUI.EndChangeCheck())
                    {
                        // Facteur incrémental depuis l'événement précédent (la poignée renvoie un cumul).
                        var f = new Vector3(Safe(sc.x / scaleDrag.x), Safe(sc.y / scaleDrag.y), Safe(sc.z / scaleDrag.z));
                        scaleDrag = sc;
                        Undo.RecordObject(cut, "Mettre à l'échelle la découpe");
                        for (int i = 0; i < cut.points.Count; i++) cut.points[i] = c + Vector2.Scale(cut.points[i] - c, new Vector2(f.x, f.y));
                        if (cut.backPoints != null)
                            for (int i = 0; i < cut.backPoints.Count; i++) cut.backPoints[i] = c + Vector2.Scale(cut.backPoints[i] - c, new Vector2(f.x, f.y));
                        cut.depth = Mathf.Max(1e-3f, cut.depth * f.z);
                        target.RefreshIfChanged();
                    }
                    break;
                }
            }
            Handles.matrix = Matrix4x4.identity;
        }

        static float Safe(float f) => float.IsNaN(f) || float.IsInfinity(f) || Mathf.Abs(f) < 1e-4f ? 1f : f;

        /// <summary>Petite flèche bleue au centre du fond : tirer pour régler la profondeur.</summary>
        static void DepthArrow(MeshCutVolume cut, MeshCutTarget target)
        {
            var back = cut.EffectiveBack;
            Vector2 c = Vector2.zero;
            foreach (var p in back) c += p;
            c /= Mathf.Max(1, back.Count);
            Handles.matrix = cut.transform.localToWorldMatrix;
            var bpos = V3(c, cut.depth);
            Handles.color = Handles.zAxisColor;
            EditorGUI.BeginChangeCheck();
            Vector3 slidZ = Handles.Slider(bpos, Vector3.forward, HandleUtility.GetHandleSize(bpos) * 0.5f, Handles.ArrowHandleCap, 0f);
            if (EditorGUI.EndChangeCheck())
            {
                float lz = Mathf.Max(Mathf.Abs(cut.transform.lossyScale.z), 1e-6f), d = slidZ.z;
                if (EditorGUI.actionKey || EditorSnapSettings.gridSnapEnabled)
                {
                    float stepZ = Mathf.Max(EditorSnapSettings.move.z, 1e-4f) / lz;
                    d = Mathf.Round(d / stepZ) * stepZ;
                }
                Undo.RecordObject(cut, "Profondeur de découpe");
                cut.depth = Mathf.Max(0.001f / lz, d);
                target.RefreshIfChanged();
            }
        }

        static void HandleKeys(Event e, MeshCutVolume cut, MeshCutTarget target)
        {
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape && SelectedCount(cut) > 0) { ClearPoints(cut); e.Use(); return; }
            bool isDelete = e.commandName == "SoftDelete" || e.commandName == "Delete";
            // Ctrl+A ne prend la main qu'en mode Points sur une découpe ; sinon, c'est celui d'Unity.
            bool isSelectAll = e.commandName == "SelectAll";
            if (isSelectAll)
            {
                if (e.type == EventType.ValidateCommand) e.Use();
                else if (e.type == EventType.ExecuteCommand) { SelectAll(cut); e.Use(); }
                return;
            }
            if (!isDelete || SelectedCount(cut) == 0) return;
            if (e.type == EventType.ValidateCommand) e.Use();
            else if (e.type == EventType.ExecuteCommand)
            {
                // Indices triés du plus grand au plus petit pour supprimer sans décaler.
                var idx = new List<int>(selFront);
                foreach (int i in selBackSet) if (!idx.Contains(i)) idx.Add(i);
                idx.Sort((a, b) => b.CompareTo(a));
                Undo.RecordObject(cut, "Supprimer des points de découpe");
                foreach (int i in idx) RemovePointNoUndo(cut, i);
                ClearPoints(cut);
                target.RefreshIfChanged();
                e.Use();
            }
        }

        /// <summary>Retire un point de l'avant et du fond (au moins 3 points restent).</summary>
        public static void RemovePoint(MeshCutVolume cut, int index)
        {
            Undo.RecordObject(cut, "Supprimer un point de découpe");
            RemovePointNoUndo(cut, index);
        }

        static void RemovePointNoUndo(MeshCutVolume cut, int index)
        {
            if (cut.points.Count <= 3 || index < 0 || index >= cut.points.Count) return;
            cut.points.RemoveAt(index);
            if (cut.backPoints != null && index < cut.backPoints.Count) cut.backPoints.RemoveAt(index);
            cut.SyncBackCount();
        }

        /// <summary>La découpe part de la face que la caméra regarde (son axe +Z s'éloigne de la caméra).</summary>
        static bool FacesCamera(MeshCutVolume cut)
        {
            var view = SceneView.currentDrawingSceneView;
            if (view == null || view.camera == null) return true;
            Transform cam = view.camera.transform;
            Vector3 toCut = view.camera.orthographic ? cam.forward : cut.transform.position - cam.position;
            return Vector3.Dot(cut.transform.forward, toCut) > 0f;
        }

        /// <summary>Souris sur le plan z de la découpe (repère local) ; par la tranche, on garde le point de repli.</summary>
        static Vector2 MouseOnPlane(Transform t, float z, Vector2 mouse, Vector2 fallback)
        {
            var plane = new Plane(t.forward, t.TransformPoint(new Vector3(0f, 0f, z)));
            Ray ray = HandleUtility.GUIPointToWorldRay(mouse);
            if (Mathf.Abs(Vector3.Dot(ray.direction.normalized, t.forward.normalized)) > 0.05f && plane.Raycast(ray, out float d))
            {
                Vector3 l = t.InverseTransformPoint(ray.GetPoint(d));
                return new Vector2(l.x, l.y);
            }
            return fallback;
        }

        /// <summary>Magnétisme (Ctrl ou aimantation de grille) au pas de la grille, en unités du monde.</summary>
        static Vector2 Snap(Transform t, Vector2 q)
        {
            if (!EditorGUI.actionKey && !EditorSnapSettings.gridSnapEnabled) return q;
            float step = Mathf.Max(EditorSnapSettings.move.x, 1e-4f);
            Vector3 s = t.lossyScale;
            float sx = step / Mathf.Max(Mathf.Abs(s.x), 1e-6f), sy = step / Mathf.Max(Mathf.Abs(s.y), 1e-6f);
            return new Vector2(Mathf.Round(q.x / sx) * sx, Mathf.Round(q.y / sy) * sy);
        }

        // --- Triangles du résultat -----------------------------------------------------------------

        static void DrawWireframe(MeshCutTarget target)
        {
            Mesh mesh = target.ResultMesh;
            if (mesh == null) return;
            if (mesh != wireMesh || target.MeshVersion != wireVersion || wireLines == null)
            {
                wireMesh = mesh;
                wireVersion = target.MeshVersion;
                wireLines = BuildEdgeList(mesh);
            }
            if (wireLines.Length == 0) return;
            Handles.matrix = target.transform.localToWorldMatrix;
            Handles.zTest = CompareFunction.Greater;
            Handles.color = WireHiddenColor;
            Handles.DrawLines(wireLines);
            Handles.zTest = CompareFunction.LessEqual;
            Handles.color = WireColor;
            Handles.DrawLines(wireLines);
            Handles.matrix = Matrix4x4.identity;
        }

        static Vector3[] BuildEdgeList(Mesh mesh)
        {
            var verts = mesh.vertices;
            var seen = new HashSet<(Vector3, Vector3)>();
            var lines = new List<Vector3>();
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                var tris = mesh.GetTriangles(s);
                for (int i = 0; i < tris.Length; i += 3)
                    for (int k = 0; k < 3; k++)
                    {
                        Vector3 a = verts[tris[i + k]], b = verts[tris[i + (k + 1) % 3]];
                        var key = Less(a, b) ? (a, b) : (b, a);
                        if (!seen.Add(key)) continue;
                        lines.Add(a);
                        lines.Add(b);
                    }
            }
            return lines.ToArray();
        }

        static bool Less(Vector3 a, Vector3 b) => a.x != b.x ? a.x < b.x : a.y != b.y ? a.y < b.y : a.z < b.z;

        // --- Volume extrudé ------------------------------------------------------------------------

        /// <summary>Étendue affichée en Z : début (avant le plan), fond de l'évasement, fin.</summary>
        static void DisplayRange(MeshCutTarget target, MeshCutVolume cut, out float zStart, out float zEnd)
        {
            Matrix4x4 cutToTarget = target.transform.worldToLocalMatrix * cut.transform.localToWorldMatrix;
            zStart = 0f;
            zEnd = cut.depth;
            if (!cut.throughAll) return;
            if (target.TryGetCutRange(cutToTarget, cut, out float z0, out float z1)) { zStart = Mathf.Min(z0, 0f); zEnd = z1; }
        }

        static void DrawVolume(MeshCutTarget target, MeshCutVolume cut, bool focused)
        {
            var front = cut.points;
            var back = MeshCutTarget.IsTaperUsable(cut) ? cut.backPoints : front;
            int n = front.Count;
            DisplayRange(target, cut, out float zs, out float ze);
            float zBack = MeshCutTarget.IsTaperUsable(cut) ? cut.depth : ze;
            Handles.matrix = cut.transform.localToWorldMatrix;
            Handles.zTest = CompareFunction.Always;

            // Remplissage de la section avant (plan de la découpe).
            FillPolygon(front, 0f, focused ? VolumeFill : new Color(VolumeFill.r, VolumeFill.g, VolumeFill.b, VolumeFill.a * 0.5f));
            if (!ReferenceEquals(back, front))
                FillPolygon(back, zBack, new Color(BackColor.r, BackColor.g, BackColor.b, focused ? 0.15f : 0.07f));

            float w = focused ? 3f : 1.5f;
            Handles.color = focused ? VolumeEdge : VolumeEdgeDim;
            Handles.DrawAAPolyLine(w, Loop(front, 0f));
            if (zs < -1e-5f) Handles.DrawAAPolyLine(w * 0.5f, Loop(front, zs));
            Handles.color = ReferenceEquals(back, front) ? (focused ? VolumeEdge : VolumeEdgeDim) : (focused ? BackColor : BackColorDim);
            Handles.DrawAAPolyLine(w, Loop(back, zBack));
            if (ze > zBack + 1e-5f) Handles.DrawAAPolyLine(w * 0.5f, Loop(back, ze));

            Handles.color = focused ? VolumeEdge : VolumeEdgeDim;
            for (int i = 0; i < n; i++)
            {
                if (zs < -1e-5f) Handles.DrawLine(V3(front[i], zs), V3(front[i], 0f), w * 0.4f);
                Handles.DrawLine(V3(front[i], 0f), V3(back[i], zBack), w * 0.6f);
                if (ze > zBack + 1e-5f) Handles.DrawLine(V3(back[i], zBack), V3(back[i], ze), w * 0.4f);
            }
            Handles.matrix = Matrix4x4.identity;
        }

        static void FillPolygon(List<Vector2> pts, float z, Color color)
        {
            var poly = new List<Vec2d>(pts.Count);
            foreach (var p in pts) poly.Add(new Vec2d(p.x, p.y));
            fillTris.Clear();
            Earcut.Triangulate(poly, null, fillTris);
            Handles.color = color;
            var tri = new Vector3[3];
            for (int i = 0; i + 2 < fillTris.Count; i += 3)
            {
                for (int k = 0; k < 3; k++) tri[k] = V3(pts[fillTris[i + k]], z);
                Handles.DrawAAConvexPolygon(tri);
            }
        }

        static Vector3 V3(Vector2 p, float z) => new Vector3(p.x, p.y, z);

        static Vector3[] Loop(List<Vector2> pts, float z)
        {
            var r = new Vector3[pts.Count + 1];
            for (int i = 0; i < pts.Count; i++) r[i] = V3(pts[i], z);
            r[pts.Count] = r[0];
            return r;
        }

        // --- Placement d'une découpe par clic sur la surface -----------------------------------------

        static void HandlePlacement(MeshCutTarget target)
        {
            Event e = Event.current;
            if (target == null) { PlacementTarget = null; return; }
            int id = GUIUtility.GetControlID(FocusType.Passive);
            if (e.type == EventType.Layout) HandleUtility.AddDefaultControl(id);

            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
            {
                PlacementTarget = null;
                e.Use();
                RepaintWindows();
                return;
            }

            Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
            bool hit = Raycast(target, ray, out Vector3 point, out Vector3 normal);

            if (e.type == EventType.Repaint)
            {
                Handles.zTest = CompareFunction.Always;
                if (ShowWireframe) DrawWireframe(target);
                if (hit)
                {
                    float s = HandleUtility.GetHandleSize(point) * 0.4f;
                    Handles.color = VolumeEdge;
                    Handles.DrawWireDisc(point, normal, s, 2f);
                    Handles.DrawLine(point, point - normal * s, 2f);
                }
            }
            if (e.type == EventType.MouseMove) SceneView.RepaintAll();

            if (e.type == EventType.MouseDown && e.button == 0 && !e.alt && hit)
            {
                CreateCutAt(target, point, normal);
                PlacementTarget = null;
                e.Use();
                RepaintWindows();
            }
        }

        public static MeshCutVolume CreateCutAt(MeshCutTarget target, Vector3 point, Vector3 normal)
        {
            var go = new GameObject("Découpe");
            var cut = go.AddComponent<MeshCutVolume>();
            Vector3 forward = -normal; // la découpe s'enfonce dans la surface
            Vector3 up = Mathf.Abs(Vector3.Dot(forward, Vector3.up)) > 0.95f ? target.transform.forward : Vector3.up;
            // Orientée AVANT d'être mise en enfant : SetParent(…, true) calcule alors l'échelle locale avec la bonne
            // rotation relative, et l'échelle monde reste 1 (unités en mètres) même sous un objet tourné et étiré.
            go.transform.SetPositionAndRotation(point, Quaternion.LookRotation(forward, up));
            go.transform.SetParent(target.transform, true);

            // Taille par défaut (demi-côté) : 10 % de la dimension médiane de l'objet dans le monde.
            Vector3 ws = Vector3.Scale(target.SourceBounds.size, Abs(target.transform.lossyScale));
            float[] dims = { ws.x, ws.y, ws.z };
            System.Array.Sort(dims);
            float size = Mathf.Max(dims[1] * 0.1f, 0.02f);
            Vector3 ls = Abs(go.transform.lossyScale);
            cut.points = new List<Vector2>
            {
                new Vector2(-size / ls.x, -size / ls.y), new Vector2(size / ls.x, -size / ls.y),
                new Vector2(size / ls.x, size / ls.y), new Vector2(-size / ls.x, size / ls.y)
            };
            cut.depth = size / ls.z;
            Undo.RegisterCreatedObjectUndo(go, "Placer une découpe");
            target.RefreshIfChanged();
            Focus(cut);
            return cut;
        }

        static Vector3 Abs(Vector3 v) => new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));

        // Cache des données du mesh pour les lancers de rayon (relues seulement quand le mesh change).
        static readonly Dictionary<Mesh, (int version, Vector3[] verts, int[][] tris)> rayCache =
            new Dictionary<Mesh, (int, Vector3[], int[][])>();

        /// <summary>Lancer de rayon sur le mesh affiché (pas besoin de collider).</summary>
        public static bool Raycast(MeshCutTarget target, Ray worldRay, out Vector3 point, out Vector3 normal) =>
            Raycast(target, worldRay, out point, out normal, out _, out _);

        public static bool Raycast(MeshCutTarget target, Ray worldRay, out Vector3 point, out Vector3 normal, out int submesh, out float distance)
        {
            point = normal = default;
            submesh = -1;
            distance = float.MaxValue;
            Mesh mesh = target.ResultMesh != null ? target.ResultMesh : target.SourceMesh;
            if (mesh == null) return false;
            if (!rayCache.TryGetValue(mesh, out var cached) || cached.version != target.MeshVersion)
            {
                if (rayCache.Count > 64) rayCache.Clear();
                var subTris = new int[mesh.subMeshCount][];
                for (int s = 0; s < mesh.subMeshCount; s++) subTris[s] = mesh.GetTriangles(s);
                cached = (target.MeshVersion, mesh.vertices, subTris);
                rayCache[mesh] = cached;
            }
            var rayVerts = cached.verts;
            var rayTris = cached.tris;
            Transform t = target.transform;
            Vector3 o = t.InverseTransformPoint(worldRay.origin);
            Vector3 d = t.InverseTransformVector(worldRay.direction); // avec l'échelle, comme le point d'origine
            var v = rayVerts;
            float best = float.MaxValue;
            Vector3 bestN = default;
            for (int s = 0; s < rayTris.Length; s++)
            {
                var tris = rayTris[s];
                for (int i = 0; i < tris.Length; i += 3)
                {
                    Vector3 a = v[tris[i]], b = v[tris[i + 1]], c = v[tris[i + 2]];
                    Vector3 e1 = b - a, e2 = c - a, p = Vector3.Cross(d, e2);
                    float det = Vector3.Dot(e1, p);
                    if (Mathf.Abs(det) < 1e-12f) continue;
                    float inv = 1f / det;
                    Vector3 tv = o - a;
                    float u = Vector3.Dot(tv, p) * inv;
                    if (u < 0 || u > 1) continue;
                    Vector3 q = Vector3.Cross(tv, e1);
                    float w = Vector3.Dot(d, q) * inv;
                    if (w < 0 || u + w > 1) continue;
                    float dist = Vector3.Dot(e2, q) * inv;
                    if (dist > 0 && dist < best)
                    {
                        Vector3 n = Vector3.Cross(e1, e2);
                        if (Vector3.Dot(n, d) > 0) continue; // face arrière
                        best = dist;
                        bestN = n;
                        submesh = s;
                    }
                }
            }
            if (submesh < 0) return false;
            point = t.TransformPoint(o + d * best);
            normal = t.worldToLocalMatrix.transpose.MultiplyVector(bestN).normalized; // inverse transposée (échelle non uniforme)
            distance = Vector3.Distance(worldRay.origin, point);
            return true;
        }

        // --- Glisser-déposer de matériaux sur un objet découpé -------------------------------------
        // Le dépôt par défaut d'Unity se perd sur ces objets (l'aperçu s'affiche mais le dépôt ne s'applique pas) :
        // on le gère nous-mêmes, au sous-mesh sous le curseur (faces internes comprises), avec annulation.

        static bool HandleMaterialDrop()
        {
            Event e = Event.current;
            if (e.type != EventType.DragUpdated && e.type != EventType.DragPerform) return false;
            Material mat = null;
            foreach (var o in DragAndDrop.objectReferences) if (o is Material m) { mat = m; break; }
            if (mat == null) return false;

            Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
            MeshCutTarget hitTarget = null;
            int hitSub = -1;
            float hitDist = float.MaxValue;
#if UNITY_6000_6_OR_NEWER
            foreach (var t in Object.FindObjectsByType<MeshCutTarget>())
#else
            foreach (var t in Object.FindObjectsByType<MeshCutTarget>(FindObjectsSortMode.None))
#endif
            {
                if (!t.isActiveAndEnabled || !t.TryGetComponent(out Renderer r) || !r.bounds.IntersectRay(ray)) continue;
                if (Raycast(t, ray, out _, out _, out int sub, out float dist) && dist < hitDist)
                {
                    hitTarget = t; hitSub = sub; hitDist = dist;
                }
            }
            if (hitTarget == null) return false;

            // Un autre objet (non découpé) devant le nôtre : on laisse Unity faire.
            GameObject picked = HandleUtility.PickGameObject(e.mousePosition, false);
            if (picked != null && picked.GetComponentInParent<MeshCutTarget>() == null) return false;

            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (e.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                var rend = hitTarget.GetComponent<Renderer>();
                Undo.RecordObject(rend, "Appliquer un matériau");
                var mats = rend.sharedMaterials;
                if (hitSub >= mats.Length) System.Array.Resize(ref mats, hitSub + 1);
                mats[hitSub] = mat;
                rend.sharedMaterials = mats;
                EditorUtility.SetDirty(rend);
            }
            e.Use();
            return true;
        }

        static void RepaintWindows()
        {
            foreach (var w in Resources.FindObjectsOfTypeAll<MeshCutterWindow>()) w.Repaint();
            SceneView.RepaintAll();
        }
    }
}
