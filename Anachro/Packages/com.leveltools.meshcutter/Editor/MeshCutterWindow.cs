using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace LevelTools.MeshCutting.EditorTools
{
    /// <summary>Fenêtre Tools > Mesh Cutter : agit sur l'objet sélectionné, quel que soit son mesh.</summary>
    sealed class MeshCutterWindow : EditorWindow
    {
        Vector2 scroll;

        [MenuItem("Tools/Mesh Cutter")]
        public static void Open()
        {
            var w = GetWindow<MeshCutterWindow>();
            w.titleContent = new GUIContent("Mesh Cutter", EditorGUIUtility.IconContent("d_MeshFilter Icon").image);
            w.minSize = new Vector2(300, 260);
            w.Show();
        }

        void OnEnable()
        {
            Selection.selectionChanged += Repaint;
            Undo.undoRedoPerformed += Repaint;
        }

        void OnDisable()
        {
            Selection.selectionChanged -= Repaint;
            Undo.undoRedoPerformed -= Repaint;
            MeshCutSceneGUI.PlacementTarget = null;
        }

        void OnInspectorUpdate() => Repaint(); // stats à jour pendant qu'on déplace les points

        void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);
            var target = MeshCutSceneGUI.TargetFromSelection(out var focus);
            if (target == null) DrawNoTarget();
            else DrawTarget(target, focus);
            EditorGUILayout.EndScrollView();
        }

        static void DrawNoTarget()
        {
            var go = Selection.activeGameObject;
            if (go == null)
            {
                EditorGUILayout.HelpBox("Sélectionnez un objet avec un mesh.", MessageType.Info);
                return;
            }
            if (go.GetComponent<SkinnedMeshRenderer>() != null)
            {
                EditorGUILayout.HelpBox("Les meshes skinnés (animés) ne sont pas pris en charge.", MessageType.Warning);
                return;
            }
            var mf = go.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null)
            {
                EditorGUILayout.HelpBox($"« {go.name} » n'a pas de MeshFilter avec un mesh.", MessageType.Info);
                return;
            }

            EditorGUILayout.LabelField(go.name, EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Mesh", $"{mf.sharedMesh.name} · {mf.sharedMesh.triangles.Length / 3} triangles");
            EditorGUILayout.Space();
            if (GUILayout.Button("Rendre découpable", GUILayout.Height(28)))
            {
                var t = Undo.AddComponent<MeshCutTarget>(go);
                t.Rebuild();
                MeshCutSceneGUI.EnterContext();
            }
            EditorGUILayout.HelpBox("Le mesh d'origine n'est jamais modifié : un composant garde la référence et les découpes. " +
                                    "Le retirer remet le mesh d'origine.", MessageType.None);
        }

        int tab;
        static readonly string[] Tabs = { "Découpe", "Points", "Objet" };

        static void Section(string title)
        {
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
            var r = GUILayoutUtility.GetRect(1, 1, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(r, new Color(1, 1, 1, 0.12f));
            EditorGUILayout.Space(2);
        }

        void DrawTarget(MeshCutTarget target, MeshCutVolume focus)
        {
            // En-tête compact : objet + statistiques.
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(target.name, EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                GUILayout.Label($"{target.SourceTriangleCount} → {target.ResultTriangleCount} tris · {target.LastBuildMs:F1} ms", EditorStyles.miniLabel);
            }
            if (!MeshCutSceneGUI.ContextActive)
            {
                if (GUILayout.Button(new GUIContent("Éditer les découpes", "Active le contexte d'outil Mesh Cutter : les outils Déplacer / Tourner / Échelle agissent sur les points"), GUILayout.Height(24)))
                    MeshCutSceneGUI.EnterContext();
            }
            else if (GUILayout.Button(new GUIContent("Quitter l'édition", "Revenir aux outils Unity normaux (contexte GameObject)"), GUILayout.Height(24)))
                EditorApplication.delayCall += () => UnityEditor.EditorTools.ToolManager.SetActiveContext<UnityEditor.EditorTools.GameObjectToolContext>();
            if (!target.SourceIsClosed)
                EditorGUILayout.HelpBox("Mesh ouvert : la surface est découpée, mais pas de faces internes.", MessageType.Info);
            if (!string.IsNullOrEmpty(target.LastError))
                EditorGUILayout.HelpBox(target.LastError, MessageType.Error);

            // Liste des découpes.
            Section("Découpes");
            var all = target.GetComponentsInChildren<MeshCutVolume>(true);
            if (all.Length == 0) EditorGUILayout.LabelField("Aucune découpe : « + Ajouter », puis clic sur la surface.", EditorStyles.miniLabel);
            foreach (var cut in all)
            {
                using (new EditorGUILayout.HorizontalScope(cut == focus ? EditorStyles.helpBox : GUIStyle.none))
                {
                    EditorGUI.BeginChangeCheck();
                    bool on = EditorGUILayout.Toggle(cut.enabled, GUILayout.Width(16));
                    if (EditorGUI.EndChangeCheck()) { Undo.RecordObject(cut, "Activer la découpe"); cut.enabled = on; }
                    if (GUILayout.Button(cut.name, cut == focus ? EditorStyles.boldLabel : EditorStyles.label))
                    {
                        MeshCutSceneGUI.Focus(cut); // contexte Mesh Cutter, l'objet reste sélectionné
                        SceneView.lastActiveSceneView?.Frame(new Bounds(cut.transform.position, Vector3.one * 0.5f), false);
                    }
                    GUILayout.FlexibleSpace();
                    GUILayout.Label($"prof. {cut.depth:0.##} m", EditorStyles.miniLabel);
                    if (GUILayout.Button(new GUIContent("✕", "Supprimer la découpe"), EditorStyles.miniButton, GUILayout.Width(22)))
                    {
                        Undo.DestroyObjectImmediate(cut.gameObject);
                        GUIUtility.ExitGUI();
                    }
                }
            }
            bool placing = MeshCutSceneGUI.PlacementTarget == target;
            if (GUILayout.Toggle(placing, placing ? "Cliquez sur la surface… (Échap)" : "+ Ajouter une découpe", "Button", GUILayout.Height(22)) != placing)
            {
                MeshCutSceneGUI.PlacementTarget = placing ? null : target;
                SceneView.lastActiveSceneView?.Focus();
                SceneView.RepaintAll();
            }

            // Onglets.
            EditorGUILayout.Space(8);
            tab = GUILayout.Toolbar(tab, Tabs, GUILayout.Height(22));
            switch (tab)
            {
                case 0:
                    if (focus == null) EditorGUILayout.HelpBox("Sélectionnez une découpe (dans la liste, ou clic dans son contour dans la scène).", MessageType.None);
                    else DrawCutTab(target, focus);
                    break;
                case 1:
                    if (focus == null) EditorGUILayout.HelpBox("Sélectionnez une découpe pour voir ses points.", MessageType.None);
                    else DrawPointTable(target, focus);
                    break;
                default:
                    DrawObjectTab(target);
                    break;
            }
        }

        void DrawObjectTab(MeshCutTarget target)
        {
            Section("Faces internes");
            EditorGUI.BeginChangeCheck();
            var caps = (MeshCutTarget.CapMode)EditorGUILayout.EnumPopup(new GUIContent("Générer", "Auto : seulement si le mesh est fermé."), target.caps);
            var renderer = target.GetComponent<MeshRenderer>();
            int subCount = target.SourceMesh != null ? Mathf.Max(1, target.SourceMesh.subMeshCount) : 1;
            var names = new string[subCount];
            for (int i = 0; i < subCount; i++)
            {
                var mats = renderer != null ? renderer.sharedMaterials : null;
                names[i] = $"{i} : {(mats != null && i < mats.Length && mats[i] != null ? mats[i].name : "(aucun)")}";
            }
            int capSub = EditorGUILayout.Popup("Matériau", Mathf.Clamp(target.capSubmesh, 0, subCount - 1), names);
            float uv = EditorGUILayout.FloatField(new GUIContent("Échelle UV", "Répétitions par unité"), target.capUvScale);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(target, "Réglages Mesh Cutter");
                target.caps = caps;
                target.capSubmesh = capSub;
                target.capUvScale = uv;
                target.Rebuild();
            }

            Section("Affichage");
            MeshCutSceneGUI.ShowWireframe = EditorGUILayout.Toggle("Triangles", MeshCutSceneGUI.ShowWireframe);
            MeshCutSceneGUI.ShowVolumes = EditorGUILayout.Toggle("Volumes de découpe", MeshCutSceneGUI.ShowVolumes);

            Section("Outil");
            EditorGUILayout.LabelField("Mesh d'origine", target.SourceMesh != null ? target.SourceMesh.name : "—");
            if (GUILayout.Button("Retirer l'outil (remettre le mesh d'origine)"))
            {
                foreach (var cut in target.GetComponentsInChildren<MeshCutVolume>(true))
                    Undo.DestroyObjectImmediate(cut.gameObject);
                Undo.DestroyObjectImmediate(target);
                GUIUtility.ExitGUI();
            }
        }

        // Réglages des formes toutes faites (gardés pendant la session de la fenêtre).
        MeshCutShapes.Shape shape = MeshCutShapes.Shape.Porte;
        float shapeW = 1f, shapeH = 2f, shapeThickness = 0.3f, backScale = 0.7f;
        int shapeSegments = 12;
        MeshCutShapes.Origin shapeOrigin = MeshCutShapes.Origin.Bas;
        Vector2 backOffset;
        float sizeW = 1f, sizeH = 2f, step = 0.1f;
        enum Anchor { Centre, Bas, Haut, Gauche, Droite }
        Anchor anchor = Anchor.Centre;

        void DrawCutTab(MeshCutTarget target, MeshCutVolume cut)
        {
            Section("Volume");
            EditorGUI.BeginChangeCheck();
            bool taper = EditorGUILayout.Toggle(new GUIContent("Évasé", "Le fond a ses propres points : embrasure, meurtrière"), cut.taper);
            float depth;
            using (new EditorGUILayout.HorizontalScope())
            {
                depth = EditorGUILayout.FloatField(new GUIContent("Profondeur (m)", "Le trou retire exactement la boîte : de l'avant jusqu'à cette profondeur"), cut.depth);
                if (GUILayout.Button(new GUIContent("Jusqu'au bout", "Profondeur qui atteint l'autre côté de l'objet"), EditorStyles.miniButton, GUILayout.Width(90)))
                    depth = target.DepthThroughMesh(cut);
            }
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(cut, "Modifier la découpe");
                if (taper && !cut.taper && (cut.backPoints == null || cut.backPoints.Count != cut.points.Count))
                    cut.backPoints = new List<Vector2>(cut.points);
                cut.taper = taper;
                cut.depth = Mathf.Max(0f, depth);
                target.RefreshIfChanged();
            }
            if (cut.taper)
            {
                if (cut.depth > 0f && !MeshCutTarget.IsTaperUsable(cut))
                    EditorGUILayout.HelpBox("Contour avant ou fond croisé : évasement ignoré.", MessageType.Warning);
                using (new EditorGUILayout.HorizontalScope())
                {
                    backScale = EditorGUILayout.FloatField("Fond : échelle", backScale);
                    if (GUILayout.Button("Appliquer", EditorStyles.miniButton, GUILayout.Width(70))) EditBack(target, cut, "Échelle du fond", b =>
                    {
                        Vector2 c = MeshCutShapes.Centroid(cut.points);
                        for (int i = 0; i < b.Count; i++) b[i] = c + (cut.points[i] - c) * backScale;
                    });
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    backOffset = EditorGUILayout.Vector2Field("Fond : décalage", backOffset);
                    if (GUILayout.Button("Appliquer", EditorStyles.miniButton, GUILayout.Width(70))) EditBack(target, cut, "Décaler le fond", b =>
                    {
                        for (int i = 0; i < b.Count; i++) b[i] += backOffset;
                    });
                }
                if (GUILayout.Button("Fond = avant", EditorStyles.miniButton)) EditBack(target, cut, "Fond = avant", b =>
                {
                    for (int i = 0; i < b.Count; i++) b[i] = cut.points[i];
                });
            }

            Section("Taille");
            DrawSizeTools(target, cut);

            Section("Forme");
            EditorGUI.BeginChangeCheck();
            shape = (MeshCutShapes.Shape)EditorGUILayout.Popup("Forme", (int)shape, MeshCutShapes.Labels);
            if (EditorGUI.EndChangeCheck()) shapeOrigin = MeshCutShapes.DefaultOrigin(shape);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUIUtility.labelWidth = 60;
                shapeW = EditorGUILayout.FloatField("Largeur", shapeW);
                shapeH = EditorGUILayout.FloatField("Hauteur", shapeH);
                EditorGUIUtility.labelWidth = 0;
            }
            if (MeshCutShapes.UsesSegments(shape)) shapeSegments = EditorGUILayout.IntSlider("Segments", shapeSegments, 3, 64);
            if (MeshCutShapes.UsesThickness(shape)) shapeThickness = EditorGUILayout.FloatField("Épaisseur des bras", shapeThickness);
            shapeOrigin = (MeshCutShapes.Origin)EditorGUILayout.EnumPopup(new GUIContent("Origine", "Bas : la forme part du pivot (portes posées au sol)"), shapeOrigin);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Appliquer la forme"))
                {
                    Undo.RecordObject(cut, "Forme de découpe");
                    // Dimensions en mètres : converties selon l'échelle réelle de la découpe (héritée de l'objet).
                    var pts = MeshCutShapes.Make(shape, shapeW, shapeH, shapeSegments, shapeThickness, shapeOrigin);
                    Vector3 ls = cut.transform.lossyScale;
                    float isx = 1f / Mathf.Max(Mathf.Abs(ls.x), 1e-6f), isy = 1f / Mathf.Max(Mathf.Abs(ls.y), 1e-6f);
                    for (int i = 0; i < pts.Count; i++) pts[i] = new Vector2(pts[i].x * isx, pts[i].y * isy);
                    cut.points = pts;
                    if (cut.taper)
                    {
                        Vector2 c = MeshCutShapes.Centroid(pts);
                        cut.backPoints = new List<Vector2>(pts.Count);
                        foreach (var p in pts) cut.backPoints.Add(c + (p - c) * backScale);
                    }
                    MeshCutSceneGUI.Select(cut, -1, false);
                    target.RefreshIfChanged();
                }
                if (GUILayout.Button(new GUIContent("↺ Taille actuelle", "Reprendre la largeur/hauteur de la découpe"), GUILayout.Width(120)))
                {
                    Vector2 mn = cut.points[0], mx = cut.points[0];
                    foreach (var p in cut.points) { mn = Vector2.Min(mn, p); mx = Vector2.Max(mx, p); }
                    Vector3 ls = cut.transform.lossyScale;
                    shapeW = (mx.x - mn.x) * Mathf.Abs(ls.x); shapeH = (mx.y - mn.y) * Mathf.Abs(ls.y);
                }
            }

            Section("Outils");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Centrer", EditorStyles.miniButtonLeft)) EditAll(target, cut, "Centrer la découpe", (l, _) =>
                {
                    Vector2 c = MeshCutShapes.Centroid(cut.points);
                    for (int i = 0; i < l.Count; i++) l[i] -= c;
                }, sharedDelta: true);
                if (GUILayout.Button("Miroir X", EditorStyles.miniButtonMid)) EditAll(target, cut, "Miroir X", (l, _) => { for (int i = 0; i < l.Count; i++) l[i] = new Vector2(-l[i].x, l[i].y); });
                if (GUILayout.Button("Miroir Y", EditorStyles.miniButtonMid)) EditAll(target, cut, "Miroir Y", (l, _) => { for (int i = 0; i < l.Count; i++) l[i] = new Vector2(l[i].x, -l[i].y); });
                if (GUILayout.Button("↻ 90°", EditorStyles.miniButtonRight)) EditAll(target, cut, "Tourner la découpe", (l, _) => { for (int i = 0; i < l.Count; i++) l[i] = new Vector2(-l[i].y, l[i].x); });
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Retourner le sens", EditorStyles.miniButtonLeft))
                {
                    Undo.RecordObject(cut.transform, "Retourner la découpe");
                    cut.transform.Rotate(0f, 180f, 0f, Space.Self);
                    EditAll(target, cut, "Retourner la découpe", (l, _) => { for (int i = 0; i < l.Count; i++) l[i] = new Vector2(-l[i].x, l[i].y); });
                }
                if (GUILayout.Button("Dupliquer", EditorStyles.miniButtonRight))
                {
                    var copy = Instantiate(cut.gameObject, cut.transform.parent);
                    copy.name = cut.name;
                    Undo.RegisterCreatedObjectUndo(copy, "Dupliquer la découpe");
                    MeshCutSceneGUI.Focus(copy.GetComponent<MeshCutVolume>());
                }
            }
            if (PlanarBoolean.SelfIntersects(ToVec2d(cut.points)))
                EditorGUILayout.HelpBox("Le contour se croise : il est découpé en contours simples.", MessageType.Info);
        }

        void DrawPointTable(MeshCutTarget target, MeshCutVolume cut)
        {
            bool back = cut.taper && cut.backPoints != null && cut.backPoints.Count == cut.points.Count;
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("#", EditorStyles.miniBoldLabel, GUILayout.Width(22));
                GUILayout.Label("Avant  X / Y", EditorStyles.miniBoldLabel);
                if (back) GUILayout.Label("Fond  X / Y", EditorStyles.miniBoldLabel);
                GUILayout.Space(48);
            }
            int insertAfter = -1, remove = -1;
            for (int i = 0; i < cut.points.Count; i++)
            {
                bool sel = MeshCutSceneGUI.IsSelected(cut, i, false) || MeshCutSceneGUI.IsSelected(cut, i, true);
                using (new EditorGUILayout.HorizontalScope(sel ? EditorStyles.helpBox : GUIStyle.none))
                {
                    if (GUILayout.Button(i.ToString(), EditorStyles.miniLabel, GUILayout.Width(22))) MeshCutSceneGUI.Select(cut, i, false);
                    EditorGUI.BeginChangeCheck();
                    float x = EditorGUILayout.FloatField(cut.points[i].x, GUILayout.MinWidth(40));
                    float y = EditorGUILayout.FloatField(cut.points[i].y, GUILayout.MinWidth(40));
                    float bx = 0, by = 0;
                    if (back)
                    {
                        GUILayout.Space(6);
                        bx = EditorGUILayout.FloatField(cut.backPoints[i].x, GUILayout.MinWidth(40));
                        by = EditorGUILayout.FloatField(cut.backPoints[i].y, GUILayout.MinWidth(40));
                    }
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(cut, "Coordonnées de découpe");
                        cut.points[i] = new Vector2(x, y);
                        if (back) cut.backPoints[i] = new Vector2(bx, by);
                        target.RefreshIfChanged();
                    }
                    if (GUILayout.Button(new GUIContent("+", "Insérer un point après"), EditorStyles.miniButtonLeft, GUILayout.Width(22))) insertAfter = i;
                    using (new EditorGUI.DisabledScope(cut.points.Count <= 3))
                        if (GUILayout.Button(new GUIContent("−", "Supprimer ce point"), EditorStyles.miniButtonRight, GUILayout.Width(22))) remove = i;
                }
            }
            if (insertAfter >= 0)
            {
                Undo.RecordObject(cut, "Ajouter un point de découpe");
                int n = cut.points.Count, j = (insertAfter + 1) % n;
                cut.points.Insert(insertAfter + 1, (cut.points[insertAfter] + cut.points[j]) * 0.5f);
                if (back) cut.backPoints.Insert(insertAfter + 1, (cut.backPoints[insertAfter] + cut.backPoints[j]) * 0.5f);
                cut.SyncBackCount();
                MeshCutSceneGUI.Select(cut, insertAfter + 1, false);
                target.RefreshIfChanged();
            }
            if (remove >= 0)
            {
                MeshCutSceneGUI.RemovePoint(cut, remove);
                target.RefreshIfChanged();
            }
        }

        void DrawSizeTools(MeshCutTarget target, MeshCutVolume cut)
        {
            Vector3 ls = cut.transform.lossyScale;
            float kx = Mathf.Max(Mathf.Abs(ls.x), 1e-6f), ky = Mathf.Max(Mathf.Abs(ls.y), 1e-6f);
            Bounds2(cut.points, out Vector2 mn, out Vector2 mx);
            float curW = (mx.x - mn.x) * kx, curH = (mx.y - mn.y) * ky;
            EditorGUILayout.LabelField("Taille actuelle", $"{curW:0.###} m × {curH:0.###} m");

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUIUtility.labelWidth = 60;
                sizeW = EditorGUILayout.FloatField("Largeur", sizeW);
                sizeH = EditorGUILayout.FloatField("Hauteur", sizeH);
                EditorGUIUtility.labelWidth = 0;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                anchor = (Anchor)EditorGUILayout.EnumPopup(new GUIContent("Fixe", "Côté qui ne bouge pas pendant le redimensionnement"), anchor);
                if (GUILayout.Button("Redimensionner", GUILayout.Width(110)))
                    Resize(target, cut, sizeW / kx, sizeH / ky, "Redimensionner la découpe");
                if (GUILayout.Button("↺", GUILayout.Width(24))) { sizeW = curW; sizeH = curH; }
            }

            step = Mathf.Max(0.001f, EditorGUILayout.FloatField(new GUIContent("Pas (m)", "Pas des boutons ci-dessous"), step));
            float w = (mx.x - mn.x), h = (mx.y - mn.y);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("Largeur", GUILayout.Width(60));
                if (GUILayout.Button("−")) Resize(target, cut, Mathf.Max(w - step / kx, 1e-3f), h, "Réduire la largeur");
                if (GUILayout.Button("+")) Resize(target, cut, w + step / kx, h, "Agrandir la largeur");
                GUILayout.Label("Hauteur", GUILayout.Width(60));
                if (GUILayout.Button("−")) Resize(target, cut, w, Mathf.Max(h - step / ky, 1e-3f), "Réduire la hauteur");
                if (GUILayout.Button("+")) Resize(target, cut, w, h + step / ky, "Agrandir la hauteur");
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(new GUIContent("Bords", "Décale tous les bords du pas, perpendiculairement (la forme grossit ou maigrit sans se déformer)"), GUILayout.Width(60));
                if (GUILayout.Button("Rentrer")) Offset(target, cut, -step / Mathf.Min(kx, ky));
                if (GUILayout.Button("Sortir")) Offset(target, cut, step / Mathf.Min(kx, ky));
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(new GUIContent("Déplacer", "Déplace la découpe du pas, dans son plan"), GUILayout.Width(60));
                if (GUILayout.Button("←")) Move(cut, Vector3.left * step);
                if (GUILayout.Button("→")) Move(cut, Vector3.right * step);
                if (GUILayout.Button("↓")) Move(cut, Vector3.down * step);
                if (GUILayout.Button("↑")) Move(cut, Vector3.up * step);
                if (GUILayout.Button(new GUIContent("Enfoncer", "Recule le plan de la découpe dans la surface"))) Move(cut, Vector3.forward * step);
                if (GUILayout.Button(new GUIContent("Sortir", "Avance le plan de la découpe hors de la surface"))) Move(cut, Vector3.back * step);
            }
        }

        static void Bounds2(List<Vector2> pts, out Vector2 mn, out Vector2 mx)
        {
            mn = mx = pts[0];
            foreach (var p in pts) { mn = Vector2.Min(mn, p); mx = Vector2.Max(mx, p); }
        }

        /// <summary>Redimensionne l'avant (et le fond, du même facteur) à la largeur/hauteur données, en unités locales.</summary>
        void Resize(MeshCutTarget target, MeshCutVolume cut, float newW, float newH, string undo)
        {
            Bounds2(cut.points, out Vector2 mn, out Vector2 mx);
            float w = mx.x - mn.x, h = mx.y - mn.y;
            if (w <= 1e-6f || h <= 1e-6f) return;
            Vector2 c = (mn + mx) * 0.5f;
            Vector2 pivot = anchor switch
            {
                Anchor.Bas => new Vector2(c.x, mn.y),
                Anchor.Haut => new Vector2(c.x, mx.y),
                Anchor.Gauche => new Vector2(mn.x, c.y),
                Anchor.Droite => new Vector2(mx.x, c.y),
                _ => c
            };
            var f = new Vector2(newW / w, newH / h);
            EditAll(target, cut, undo, (l, _) => { for (int i = 0; i < l.Count; i++) l[i] = pivot + Vector2.Scale(l[i] - pivot, f); });
        }

        /// <summary>Décale chaque bord de d le long de sa normale (onglets : les sommets suivent l'intersection des bords).</summary>
        static void Offset(MeshCutTarget target, MeshCutVolume cut, float d)
        {
            EditAll(target, cut, d > 0 ? "Agrandir la découpe" : "Réduire la découpe", (l, _) =>
            {
                int n = l.Count;
                float sign = SignedArea(l) >= 0 ? 1f : -1f; // normales vers l'extérieur quel que soit le sens
                var res = new Vector2[n];
                for (int i = 0; i < n; i++)
                {
                    Vector2 prev = l[(i + n - 1) % n], cur = l[i], next = l[(i + 1) % n];
                    Vector2 e0 = (cur - prev).normalized, e1 = (next - cur).normalized;
                    Vector2 n0 = new Vector2(e0.y, -e0.x) * sign, n1 = new Vector2(e1.y, -e1.x) * sign;
                    float k = 1f + Vector2.Dot(n0, n1);
                    res[i] = k > 0.1f ? cur + (n0 + n1) * (d / k) : cur + (n0 + n1).normalized * d; // onglet borné aux pointes
                }
                for (int i = 0; i < n; i++) l[i] = res[i];
            });
        }

        static float SignedArea(List<Vector2> l)
        {
            float a = 0;
            for (int i = 0, j = l.Count - 1; i < l.Count; j = i++) a += (l[j].x - l[i].x) * (l[j].y + l[i].y);
            return a * 0.5f;
        }

        /// <summary>Déplace la découpe dans son propre repère, en mètres monde.</summary>
        static void Move(MeshCutVolume cut, Vector3 localDirMeters)
        {
            Undo.RecordObject(cut.transform, "Déplacer la découpe");
            cut.transform.position += cut.transform.rotation * localDirMeters;
        }

        /// <summary>Modifie le fond (en le créant à partir de l'avant si besoin), avec annulation.</summary>
        static void EditBack(MeshCutTarget target, MeshCutVolume cut, string undo, System.Action<List<Vector2>> edit)
        {
            Undo.RecordObject(cut, undo);
            cut.SyncBackCount();
            edit(cut.backPoints);
            target.RefreshIfChanged();
        }

        /// <summary>Applique la même transformation à l'avant et au fond. <paramref name="sharedDelta"/> : le fond
        /// suit le déplacement de l'avant (centrer) au lieu d'être recalculé à partir de son propre centre.</summary>
        static void EditAll(MeshCutTarget target, MeshCutVolume cut, string undo, System.Action<List<Vector2>, bool> edit, bool sharedDelta = false)
        {
            Undo.RecordObject(cut, undo);
            bool hasBack = cut.taper && cut.backPoints != null && cut.backPoints.Count == cut.points.Count;
            if (sharedDelta && hasBack)
            {
                var before = cut.points[0];
                edit(cut.points, false);
                Vector2 delta = cut.points[0] - before;
                for (int i = 0; i < cut.backPoints.Count; i++) cut.backPoints[i] += delta;
            }
            else
            {
                edit(cut.points, false);
                if (hasBack) edit(cut.backPoints, true);
            }
            target.RefreshIfChanged();
        }

        static List<Vec2d> ToVec2d(List<Vector2> pts)
        {
            var l = new List<Vec2d>(pts.Count);
            foreach (var p in pts) l.Add(new Vec2d(p.x, p.y));
            return l;
        }
    }

    [CustomEditor(typeof(MeshCutTarget))]
    sealed class MeshCutTargetEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Éditer les découpes", GUILayout.Height(24)))
                    MeshCutSceneGUI.EnterContext();
                if (GUILayout.Button("Panneau", GUILayout.Height(24), GUILayout.Width(80))) MeshCutterWindow.Open();
            }
            DrawDefaultInspector();
        }
    }

    [CustomEditor(typeof(MeshCutVolume)), CanEditMultipleObjects]
    sealed class MeshCutVolumeEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            if (GUILayout.Button("Ouvrir Mesh Cutter", GUILayout.Height(24))) MeshCutterWindow.Open();
            DrawDefaultInspector();
        }
    }
}
