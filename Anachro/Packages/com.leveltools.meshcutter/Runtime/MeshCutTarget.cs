using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;

namespace LevelTools.MeshCutting
{
    /// <summary>
    /// Rend n'importe quel mesh découpable, sans le modifier : garde le mesh d'origine et affiche un mesh
    /// recalculé à partir des <see cref="MeshCutVolume"/> enfants. Désactiver ou retirer le composant
    /// remet le mesh d'origine. Ajouté par la fenêtre Tools > Mesh Cutter.
    /// </summary>
    [ExecuteAlways, DisallowMultipleComponent]
    [RequireComponent(typeof(MeshFilter))]
    public sealed class MeshCutTarget : MonoBehaviour
    {
        public enum CapMode { Auto, Always, Never }

        [SerializeField, Tooltip("Mesh d'origine, jamais modifié.")]
        Mesh sourceMesh;

        [Tooltip("Faces internes de la découpe. Auto : seulement si le mesh est fermé.")]
        public CapMode caps = CapMode.Auto;
        [Tooltip("Sous-mesh (donc matériau) utilisé pour les faces internes.")]
        [Min(0)] public int capSubmesh;
        [Tooltip("Répétitions de texture par unité sur les faces internes.")]
        public float capUvScale = 1f;
        [Tooltip("Met à jour le MeshCollider du même objet s'il existe.")]
        public bool updateCollider = true;

        const string ResultName = "MeshCut (généré)";

        [NonSerialized] Mesh result;
        [NonSerialized] int lastHash;
        readonly List<MeshCutVolume> cuts = new List<MeshCutVolume>();

        // Cache du mesh source converti (relu seulement s'il change).
        [NonSerialized] Mesh cachedSource;
        [NonSerialized] int cachedSourceVersion;
        [NonSerialized] List<CutTri> sourceTris;
        [NonSerialized] bool sourceClosed;
        [NonSerialized] bool hasNormals, hasTangents, hasUv1, hasColors;
        [NonSerialized] Bounds sourceBounds;

        public Mesh SourceMesh => sourceMesh;
        public Mesh ResultMesh => result;
        public bool SourceIsClosed => sourceClosed;
        public int SourceTriangleCount => sourceTris?.Count ?? 0;
        public int ResultTriangleCount { get; private set; }
        public float LastBuildMs { get; private set; }
        public string LastError { get; private set; }
        public int MeshVersion { get; private set; }
        /// <summary>Arêtes ouvertes du dernier résultat (0 attendu quand le mesh d'origine est fermé).</summary>
        public int OpenEdgeCount { get; private set; }
        /// <summary>Triangles du mesh d'origine tels que lus par l'outil (diagnostic).</summary>
        public List<CutTri> SourceTrianglesForDiagnostic => sourceTris;
        public bool CapsActive => caps == CapMode.Always || (caps == CapMode.Auto && sourceClosed);
        public Bounds SourceBounds => sourceBounds;

        public IReadOnlyList<MeshCutVolume> Cuts
        {
            get { CollectCuts(); return cuts; }
        }

        void OnEnable()
        {
            AdoptSource();
            Rebuild();
        }

        void OnDisable() => ShowSource(true);

        void Update()
        {
            if (Application.isPlaying) return;
            RefreshIfChanged();
        }

        void OnValidate() => lastHash = 0;

        /// <summary>Prend le mesh du MeshFilter comme source s'il n'y en a pas, ou s'il a été changé à la main.</summary>
        void AdoptSource()
        {
            var mf = GetComponent<MeshFilter>();
            Mesh current = mf.sharedMesh;
            if (current != null && current != result && current != sourceMesh && !current.name.StartsWith(ResultName))
                sourceMesh = current;
        }

        /// <summary>
        /// Remplace le mesh d'origine (pour les outils qui modifient le mesh d'un objet découpé : recentrage de
        /// pivot, etc.). Le MeshFilter affiche le résultat : un outil qui copierait <c>MeshFilter.sharedMesh</c>
        /// copierait le trou. Il doit lire <see cref="SourceMesh"/> et rendre sa version ici.
        /// </summary>
        public void SetSourceMesh(Mesh mesh)
        {
            sourceMesh = mesh;
            cachedSource = null;
            lastHash = 0;
            if (isActiveAndEnabled) Rebuild();
            else if (TryGetComponent(out MeshFilter mf)) mf.sharedMesh = mesh;
        }

        public void RefreshIfChanged()
        {
            AdoptSource();
            CollectCuts();
            if (result == null || ComputeHash() != lastHash) Rebuild();
        }

        public void Rebuild()
        {
            LastError = null;
            CollectCuts();
            lastHash = ComputeHash();
            if (sourceMesh == null) { LastError = "Aucun mesh d'origine."; return; }

            var sw = Stopwatch.StartNew();
            try
            {
                LoadSource();
                if (sourceTris == null) return;

                // Anciennes découpes "traversantes" : converties en boîte qui va jusqu'à l'autre côté du mesh
                // (même trou qu'avant), puis réglables comme les autres.
                bool migrated = false;
                foreach (var cut in cuts)
                {
                    if (!cut.throughAll) continue;
                    cut.depth = Mathf.Max(cut.depth, DepthThroughMesh(cut));
                    cut.throughAll = false;
                    migrated = true;
#if UNITY_EDITOR
                    UnityEditor.EditorUtility.SetDirty(cut);
#endif
                }
                if (migrated) lastHash = ComputeHash();

                // Toutes les découpes en une seule passe, depuis le mesh d'origine.
                Matrix4x4 toTarget = transform.worldToLocalMatrix;
                var prisms = new List<CutPrism>();
                foreach (var cut in cuts) prisms.AddRange(BuildPrisms(cut, toTarget * cut.transform.localToWorldMatrix));
                List<CutTri> tris = MeshCutCore.SubtractAll(sourceTris, prisms, CapsActive, capSubmesh, capUvScale);

                if (!ReferenceEquals(tris, sourceTris)) MeshCutCore.Finish(tris);
                int open = CapsActive && !ReferenceEquals(tris, sourceTris) ? MeshCutCore.CountOpenEdges(tris) : 0;
                if (open > 0 && open != OpenEdgeCount)
                {
                    string file = WriteDiagnosticFile(prisms, open);
                    UnityEngine.Debug.LogWarning($"Mesh Cutter : {open} arête(s) ouverte(s) sur « {name} » (trou visible possible). " +
                        $"Diagnostic écrit : {file}", this);
                }
                OpenEdgeCount = open;
                Upload(tris);
            }
            catch (Exception e)
            {
                LastError = e.Message;
                UnityEngine.Debug.LogException(e, this);
            }
            LastBuildMs = (float)sw.Elapsed.TotalMilliseconds;
        }

        /// <summary>Données exactes de la découpe (mesh d'origine + volumes), rejouables hors Unity.</summary>
        public string DiagnosticText(List<CutPrism> prisms, int open)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"# {name} · source {(sourceMesh != null ? sourceMesh.name : "?")} · ouvert={!sourceClosed} · aretesOuvertes={open} · caps={CapsActive}");
            foreach (var pr in prisms)
            {
                sb.AppendLine(string.Format(inv, "P {0:R} {1:R} {2:R} | {3:R} {4:R} {5:R} | {6:R} {7:R} {8:R} | {9:R} {10:R} {11:R} | {12:R} {13:R} | {14:R} {15:R}",
                    pr.origin.x, pr.origin.y, pr.origin.z, pr.ax.x, pr.ax.y, pr.ax.z, pr.ay.x, pr.ay.y, pr.ay.z,
                    pr.az.x, pr.az.y, pr.az.z, pr.z0, pr.z1, pr.zFront, pr.zBack));
                foreach (var q in pr.polygon) sb.AppendLine(string.Format(inv, "V {0:R} {1:R}", q.x, q.y));
                if (pr.backPolygon != null) foreach (var q in pr.backPolygon) sb.AppendLine(string.Format(inv, "B {0:R} {1:R}", q.x, q.y));
            }
            if (sourceTris != null)
                foreach (var t in sourceTris)
                    sb.AppendLine(string.Format(inv, "T {0:R} {1:R} {2:R} {3:R} {4:R} {5:R} {6:R} {7:R} {8:R} | {9:R} {10:R} {11:R} | {12:R} {13:R} {14:R} {15:R} {16:R} {17:R} | {18}",
                        t.a.p.x, t.a.p.y, t.a.p.z, t.b.p.x, t.b.p.y, t.b.p.z, t.c.p.x, t.c.p.y, t.c.p.z,
                        t.a.n.x, t.a.n.y, t.a.n.z, t.a.u0, t.a.v0, t.b.u0, t.b.v0, t.c.u0, t.c.v0, t.sub));
            return sb.ToString();
        }

        /// <summary>Volumes de toutes les découpes actives (dans l'espace du mesh).</summary>
        public List<CutPrism> AllPrisms()
        {
            CollectCuts();
            var prisms = new List<CutPrism>();
            Matrix4x4 toTarget = transform.worldToLocalMatrix;
            foreach (var cut in cuts) prisms.AddRange(BuildPrisms(cut, toTarget * cut.transform.localToWorldMatrix));
            return prisms;
        }

        string WriteDiagnosticFile(List<CutPrism> prisms, int open)
        {
#if UNITY_EDITOR
            try
            {
                string dir = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..", "Library", "MeshCutter"));
                System.IO.Directory.CreateDirectory(dir);
                string safe = string.Join("_", name.Split(System.IO.Path.GetInvalidFileNameChars())).Trim().Replace(' ', '_');
                string file = System.IO.Path.Combine(dir, $"{safe}_{GetHashCode():X8}.txt");
                System.IO.File.WriteAllText(file, DiagnosticText(prisms, open));
                return file;
            }
            catch (Exception e) { return "(échec : " + e.Message + ")"; }
#else
            return "";
#endif
        }

        /// <summary>Volumes (dans l'espace du mesh) d'une découpe. Un polygone croisé donne plusieurs volumes simples.</summary>
        static Vector3 CleanAxis(Vector3 v)
        {
            float tol = v.magnitude * 1e-6f;
            if (Mathf.Abs(v.x) < tol) v.x = 0;
            if (Mathf.Abs(v.y) < tol) v.y = 0;
            if (Mathf.Abs(v.z) < tol) v.z = 0;
            return v;
        }

        public List<CutPrism> BuildPrisms(MeshCutVolume cut, Matrix4x4 cutToTarget)
        {
            var list = new List<CutPrism>();
            if (cut.points == null || cut.points.Count < 3 || sourceTris == null) return list;
            if (!TryGetCutRange(cutToTarget, cut, out float z0, out float z1)) return list;

            var poly = ToVec2d(cut.points);
            Vector3 o = cutToTarget.MultiplyPoint3x4(Vector3.zero);
            Vector3 ax = cutToTarget.MultiplyVector(Vector3.right);
            Vector3 ay = cutToTarget.MultiplyVector(Vector3.up);
            Vector3 az = cutToTarget.MultiplyVector(Vector3.forward);
            // Bruit flottant des rotations (1e-8) : une découpe "droite" devient très légèrement inclinée et ses
            // faces ne sont plus exactement parallèles à celles du mesh ou des autres découpes. On le retire.
            ax = CleanAxis(ax); ay = CleanAxis(ay); az = CleanAxis(az);

            // Évasé : un seul volume avant → fond, si les deux contours sont simples (sinon extrusion droite).
            if (IsTaperUsable(cut))
            {
                var prism = new CutPrism
                {
                    origin = V(o), ax = V(ax), ay = V(ay), az = V(az),
                    polygon = poly, backPolygon = ToVec2d(cut.backPoints),
                    z0 = z0, z1 = z1, zFront = 0, zBack = cut.depth
                };
                prism.Build();
                if (prism.IsValid) { list.Add(prism); return list; }
            }

            var outlines = PlanarBoolean.SelfIntersects(poly) ? PlanarBoolean.SimpleOutlines(poly) : new List<List<Vec2d>> { poly };
            foreach (var outline in outlines)
            {
                var prism = new CutPrism
                {
                    origin = V(o), ax = V(ax), ay = V(ay), az = V(az),
                    polygon = outline, z0 = z0, z1 = z1
                };
                prism.Build();
                if (prism.IsValid) list.Add(prism);
            }
            return list;
        }

        /// <summary>Étendue en Z (repère de la découpe) : depuis l'avant du mesh jusqu'à la profondeur ou au-delà.</summary>
        public bool TryGetCutRange(Matrix4x4 cutToTarget, MeshCutVolume cut, out float z0, out float z1)
        {
            Matrix4x4 targetToCut = cutToTarget.inverse;
            Vector3 mn = sourceBounds.min, mx = sourceBounds.max;
            float zmin = float.MaxValue, zmax = float.MinValue;
            for (int i = 0; i < 8; i++)
            {
                var c = new Vector3((i & 1) == 0 ? mn.x : mx.x, (i & 2) == 0 ? mn.y : mx.y, (i & 4) == 0 ? mn.z : mx.z);
                float z = targetToCut.MultiplyPoint3x4(c).z;
                zmin = Mathf.Min(zmin, z);
                zmax = Mathf.Max(zmax, z);
            }
            // Toujours exactement la boîte affichée (avant → profondeur). L'avant est avancé d'1 mm pour qu'une
            // découpe posée sur la surface (à 1e-7 près en flottants) ne laisse pas de peau invisible.
            float lz = Mathf.Max(Mathf.Abs(cut.transform.lossyScale.z), 1e-6f);
            z0 = -Mathf.Min(0.001f / lz, cut.depth * 0.25f);
            z1 = cut.depth;
            return z1 > z0 && z1 > zmin && z0 < zmax;
        }

        /// <summary>Profondeur qui atteint l'autre côté du mesh (+ 1 %), dans le repère de la découpe.</summary>
        public float DepthThroughMesh(MeshCutVolume cut)
        {
            Matrix4x4 targetToCut = (transform.worldToLocalMatrix * cut.transform.localToWorldMatrix).inverse;
            Vector3 mn = sourceBounds.min, mx = sourceBounds.max;
            float zmin = float.MaxValue, zmax = float.MinValue;
            for (int i = 0; i < 8; i++)
            {
                var c = new Vector3((i & 1) == 0 ? mn.x : mx.x, (i & 2) == 0 ? mn.y : mx.y, (i & 4) == 0 ? mn.z : mx.z);
                float z = targetToCut.MultiplyPoint3x4(c).z;
                zmin = Mathf.Min(zmin, z);
                zmax = Mathf.Max(zmax, z);
            }
            return Mathf.Max(0.001f, zmax + (zmax - zmin) * 0.01f + 1e-3f);
        }

        /// <summary>Le fond séparé est utilisable : même nombre de points, contours simples, profondeur &gt; 0.</summary>
        public static bool IsTaperUsable(MeshCutVolume cut)
        {
            if (!cut.taper || cut.depth <= 0f || cut.backPoints == null || cut.backPoints.Count != cut.points.Count) return false;
            return !PlanarBoolean.SelfIntersects(ToVec2d(cut.points)) && !PlanarBoolean.SelfIntersects(ToVec2d(cut.backPoints));
        }

        static List<Vec2d> ToVec2d(List<Vector2> pts)
        {
            var l = new List<Vec2d>(pts.Count);
            foreach (var p in pts) l.Add(new Vec2d(p.x, p.y));
            return l;
        }

        /// <summary>Remet le mesh d'origine dans le MeshFilter (sauvegarde de scène, désactivation).</summary>
        public void ShowSource(bool releaseResult)
        {
            if (TryGetComponent(out MeshFilter mf) && (mf.sharedMesh == result || mf.sharedMesh == null)) mf.sharedMesh = sourceMesh;
            if (updateCollider && TryGetComponent(out MeshCollider col) && (col.sharedMesh == result || col.sharedMesh == null))
                col.sharedMesh = sourceMesh;
            if (!releaseResult || result == null) return;
            var old = result;
            result = null;
            if (Application.isPlaying) Destroy(old);
#if UNITY_EDITOR
            // Le GPU Resident Drawer peut encore référencer le mesh pendant une frame : destruction à la suivante.
            else UnityEditor.EditorApplication.delayCall += () => { if (old != null) DestroyImmediate(old); };
#else
            else DestroyImmediate(old);
#endif
        }

        /// <summary>Remet le mesh découpé (après une sauvegarde de scène).</summary>
        public void ShowResult()
        {
            if (result == null) { Rebuild(); return; }
            Assign();
        }

        /// <summary>Copie figée du mesh découpé (pour le build : le composant n'existe plus dans le jeu).</summary>
        public Mesh CreateBakedCopy()
        {
            if (result == null) Rebuild();
            if (result == null) return null;
            var copy = Instantiate(result);
            copy.name = (sourceMesh != null ? sourceMesh.name : name) + " (découpé)";
            copy.hideFlags = HideFlags.None;
            return copy;
        }

        void CollectCuts()
        {
            GetComponentsInChildren(false, cuts);
            cuts.RemoveAll(c => !c.enabled || c.points == null || c.points.Count < 3 || c.GetComponentInParent<MeshCutTarget>() != this);
        }

        int ComputeHash()
        {
            var hc = new HashCode();
            hc.Add(sourceMesh);
            hc.Add(sourceMesh != null ? sourceMesh.vertexCount : 0);
            hc.Add(caps); hc.Add(capSubmesh); hc.Add(capUvScale); hc.Add(cuts.Count);
            Matrix4x4 toTarget = transform.worldToLocalMatrix;
            foreach (var cut in cuts)
            {
                Matrix4x4 m = toTarget * cut.transform.localToWorldMatrix;
                for (int i = 0; i < 16; i++) hc.Add(m[i]);
                hc.Add(cut.throughAll); hc.Add(cut.depth); hc.Add(cut.points.Count);
                foreach (var p in cut.points) hc.Add(p);
                hc.Add(cut.taper);
                if (cut.taper && cut.backPoints != null) foreach (var p in cut.backPoints) hc.Add(p);
            }
            return hc.ToHashCode();
        }

        void LoadSource()
        {
            int version = sourceMesh.vertexCount * 31 + sourceMesh.subMeshCount;
            for (int s = 0; s < sourceMesh.subMeshCount; s++) version = version * 17 + (int)sourceMesh.GetIndexCount(s);
            if (cachedSource == sourceMesh && cachedSourceVersion == version && sourceTris != null) return;
            cachedSource = sourceMesh;
            cachedSourceVersion = version;
            sourceTris = null;

            if (!sourceMesh.isReadable && Application.isPlaying)
            {
                LastError = "Mesh non lisible en jeu (cochez Read/Write dans l'import).";
                return;
            }

            var pos = new List<Vector3>(); sourceMesh.GetVertices(pos);
            var nrm = new List<Vector3>(); sourceMesh.GetNormals(nrm);
            var tan = new List<Vector4>(); sourceMesh.GetTangents(tan);
            var uv0 = new List<Vector2>(); sourceMesh.GetUVs(0, uv0);
            var uv1 = new List<Vector2>(); sourceMesh.GetUVs(1, uv1);
            var col = new List<Color>(); sourceMesh.GetColors(col);
            hasNormals = nrm.Count == pos.Count;
            hasTangents = tan.Count == pos.Count;
            hasUv1 = uv1.Count == pos.Count;
            hasColors = col.Count == pos.Count;
            bool hasUv0 = uv0.Count == pos.Count;

            CutVertex Vert(int i)
            {
                var v = new CutVertex { p = V(pos[i]), r = 1, g = 1, b = 1, a = 1, tw = 1 };
                if (hasNormals) v.n = V(nrm[i]);
                if (hasTangents) { v.tx = tan[i].x; v.ty = tan[i].y; v.tz = tan[i].z; v.tw = tan[i].w; }
                if (hasUv0) { v.u0 = uv0[i].x; v.v0 = uv0[i].y; }
                if (hasUv1) { v.u1 = uv1[i].x; v.v1 = uv1[i].y; }
                if (hasColors) { v.r = col[i].r; v.g = col[i].g; v.b = col[i].b; v.a = col[i].a; }
                return v;
            }

            var tris = new List<CutTri>();
            var idx = new List<int>();
            for (int s = 0; s < sourceMesh.subMeshCount; s++)
            {
                if (sourceMesh.GetTopology(s) != MeshTopology.Triangles) continue;
                sourceMesh.GetTriangles(idx, s);
                for (int i = 0; i + 2 < idx.Count; i += 3)
                    tris.Add(new CutTri { a = Vert(idx[i]), b = Vert(idx[i + 1]), c = Vert(idx[i + 2]), sub = s });
            }
            sourceTris = tris;
            sourceClosed = MeshCutCore.IsClosed(tris);
            sourceBounds = sourceMesh.bounds;
        }

        struct VKey : IEquatable<VKey>
        {
            public long px, py, pz;
            public int nx, ny, nz, u0, v0, u1, v1, t, c, sub;
            public bool Equals(VKey o) =>
                px == o.px && py == o.py && pz == o.pz && nx == o.nx && ny == o.ny && nz == o.nz &&
                u0 == o.u0 && v0 == o.v0 && u1 == o.u1 && v1 == o.v1 && t == o.t && c == o.c;
            public override bool Equals(object obj) => obj is VKey k && Equals(k);
            public override int GetHashCode() => HashCode.Combine(HashCode.Combine(px, py, pz, nx, ny, nz), HashCode.Combine(u0, v0, u1, v1, t, c));
        }

        readonly List<Vector3> outPos = new List<Vector3>();
        readonly List<Vector3> outNrm = new List<Vector3>();
        readonly List<Vector4> outTan = new List<Vector4>();
        readonly List<Vector2> outUv0 = new List<Vector2>();
        readonly List<Vector2> outUv1 = new List<Vector2>();
        readonly List<Color> outCol = new List<Color>();

        void Upload(List<CutTri> tris)
        {
            if (result == null)
            {
                // DontSave : jamais écrit dans la scène. La scène sauvegardée garde le mesh d'origine.
                result = new Mesh { name = ResultName, hideFlags = HideFlags.DontSave };
                result.MarkDynamic();
            }

            outPos.Clear(); outNrm.Clear(); outTan.Clear(); outUv0.Clear(); outUv1.Clear(); outCol.Clear();
            int subCount = Mathf.Max(sourceMesh.subMeshCount, capSubmesh + 1);
            var indices = new List<int>[subCount];
            for (int i = 0; i < subCount; i++) indices[i] = new List<int>();
            var weld = new Dictionary<VKey, int>();
            double q = 1.0 / Math.Max(sourceBounds.size.magnitude * 1e-6, 1e-9);

            int Add(in CutVertex v)
            {
                var key = new VKey
                {
                    px = (long)Math.Round(v.p.x * q), py = (long)Math.Round(v.p.y * q), pz = (long)Math.Round(v.p.z * q),
                    nx = (int)Math.Round(v.n.x * 1e4), ny = (int)Math.Round(v.n.y * 1e4), nz = (int)Math.Round(v.n.z * 1e4),
                    u0 = (int)Math.Round(v.u0 * 1e5), v0 = (int)Math.Round(v.v0 * 1e5),
                    u1 = (int)Math.Round(v.u1 * 1e5), v1 = (int)Math.Round(v.v1 * 1e5),
                    t = HashCode.Combine((int)Math.Round(v.tx * 1e3), (int)Math.Round(v.ty * 1e3), (int)Math.Round(v.tz * 1e3), (int)v.tw),
                    c = HashCode.Combine((int)Math.Round(v.r * 255), (int)Math.Round(v.g * 255), (int)Math.Round(v.b * 255), (int)Math.Round(v.a * 255)),
                };
                if (weld.TryGetValue(key, out int index)) return index;
                index = outPos.Count;
                outPos.Add(new Vector3((float)v.p.x, (float)v.p.y, (float)v.p.z));
                outNrm.Add(new Vector3((float)v.n.x, (float)v.n.y, (float)v.n.z));
                outTan.Add(new Vector4((float)v.tx, (float)v.ty, (float)v.tz, v.tw >= 0 ? 1f : -1f));
                outUv0.Add(new Vector2((float)v.u0, (float)v.v0));
                outUv1.Add(new Vector2((float)v.u1, (float)v.v1));
                outCol.Add(new Color((float)v.r, (float)v.g, (float)v.b, (float)v.a));
                weld[key] = index;
                return index;
            }

            foreach (var t in tris)
            {
                int s = Mathf.Clamp(t.sub, 0, subCount - 1);
                indices[s].Add(Add(t.a));
                indices[s].Add(Add(t.b));
                indices[s].Add(Add(t.c));
            }

            result.Clear();
            result.indexFormat = outPos.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            result.SetVertices(outPos);
            result.SetNormals(outNrm);
            if (hasTangents) result.SetTangents(outTan);
            result.SetUVs(0, outUv0);
            if (hasUv1) result.SetUVs(1, outUv1);
            if (hasColors) result.SetColors(outCol);
            result.subMeshCount = subCount;
            for (int s = 0; s < subCount; s++) result.SetTriangles(indices[s], s, false);
            if (!hasNormals) result.RecalculateNormals();
            result.RecalculateBounds();

            ResultTriangleCount = tris.Count;
            MeshVersion++;
            Assign();
        }

        void Assign()
        {
            GetComponent<MeshFilter>().sharedMesh = result;
            if (updateCollider && TryGetComponent(out MeshCollider col))
            {
                col.sharedMesh = null; // force la reconstruction du collider
                if (ResultTriangleCount > 0) col.sharedMesh = result;
            }
        }

        static Vec3d V(Vector3 v) => new Vec3d(v.x, v.y, v.z);
    }
}
