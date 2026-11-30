using System;
using System.Collections.Generic;

namespace LevelTools.MeshCutting
{
    /// <summary>Sommet avec tous les attributs qu'on sait interpoler.</summary>
    public struct CutVertex
    {
        public Vec3d p, n;
        public double tx, ty, tz, tw;
        public double u0, v0, u1, v1;
        public double r, g, b, a;

        public static CutVertex Bary(in CutVertex A, in CutVertex B, in CutVertex C, double wa, double wb, double wc)
        {
            var v = new CutVertex
            {
                p = A.p * wa + B.p * wb + C.p * wc,
                n = (A.n * wa + B.n * wb + C.n * wc).Normalized,
                tx = A.tx * wa + B.tx * wb + C.tx * wc,
                ty = A.ty * wa + B.ty * wb + C.ty * wc,
                tz = A.tz * wa + B.tz * wb + C.tz * wc,
                tw = A.tw,
                u0 = A.u0 * wa + B.u0 * wb + C.u0 * wc,
                v0 = A.v0 * wa + B.v0 * wb + C.v0 * wc,
                u1 = A.u1 * wa + B.u1 * wb + C.u1 * wc,
                v1 = A.v1 * wa + B.v1 * wb + C.v1 * wc,
                r = A.r * wa + B.r * wb + C.r * wc,
                g = A.g * wa + B.g * wb + C.g * wc,
                b = A.b * wa + B.b * wb + C.b * wc,
                a = A.a * wa + B.a * wb + C.a * wc,
            };
            double tl = Math.Sqrt(v.tx * v.tx + v.ty * v.ty + v.tz * v.tz);
            if (tl > 1e-12) { v.tx /= tl; v.ty /= tl; v.tz /= tl; }
            return v;
        }
    }

    /// <summary>Triangle avec ses trois sommets et son sous-mesh. Face avant : cross(b−a, c−a) (convention Unity).</summary>
    public struct CutTri
    {
        public CutVertex a, b, c;
        public int sub;
    }

    /// <summary>
    /// Volume de découpe dans le repère du cutter : point (x, y, z) = origin + x·ax + y·ay + z·az (espace du mesh).
    /// Sans <see cref="backPolygon"/> : extrusion droite de <see cref="polygon"/> de z0 à z1.
    /// Avec : avant = polygon jusqu'à zFront, évasement linéaire jusqu'au fond = backPolygon à zBack (même nombre de
    /// points, mis en correspondance par indice), puis fond droit jusqu'à z1. Les côtés non plans sont coupés en deux
    /// triangles : le volume reste un polyèdre fermé exact.
    /// </summary>
    public sealed class CutPrism
    {
        public Vec3d origin, ax, ay, az;
        public List<Vec2d> polygon = new List<Vec2d>();
        public List<Vec2d> backPolygon;
        public double z0, z1;
        public double zFront, zBack;

        internal sealed class Face
        {
            public Vec3d[] pts;
            public Vec3d n;          // normale sortante du volume
            public Vec3d uAxis, vAxis, uvOrigin;
            public double uOffset;
            public Vec3d min, max;
        }

        internal readonly List<Face> faces = new List<Face>();
        internal Vec3d min, max;
        double i00, i01, i02, i10, i11, i12, i20, i21, i22; // inverse de [ax ay az]
        readonly List<(Vec3d a, Vec3d b, Vec3d c)> solidTris = new List<(Vec3d, Vec3d, Vec3d)>(); // pour Contains

        public bool IsValid { get; private set; }
        /// <summary>Vrai si le fond est réellement différent de l'avant (volume évasé construit).</summary>
        public bool IsTapered { get; private set; }

        public Vec3d Point(double x, double y, double z) => origin + ax * x + ay * y + az * z;
        Vec3d Point(Vec2d p, double z) => Point(p.x, p.y, z);

        public void Build()
        {
            faces.Clear();
            solidTris.Clear();
            IsValid = IsTapered = false;
            if (polygon == null || polygon.Count < 3 || !(z1 > z0)) return;

            double det = Vec3d.Dot(ax, Vec3d.Cross(ay, az));
            if (Math.Abs(det) < 1e-18) return;
            Vec3d c0 = Vec3d.Cross(ay, az) * (1 / det), c1 = Vec3d.Cross(az, ax) * (1 / det), c2 = Vec3d.Cross(ax, ay) * (1 / det);
            i00 = c0.x; i01 = c0.y; i02 = c0.z;
            i10 = c1.x; i11 = c1.y; i12 = c1.z;
            i20 = c2.x; i21 = c2.y; i22 = c2.z;

            // Avant et fond en sens trigo, correspondance par indice conservée.
            var front = new List<Vec2d>(polygon);
            List<Vec2d> back = backPolygon != null && backPolygon.Count == polygon.Count ? new List<Vec2d>(backPolygon) : null;
            if (PlanarBoolean.SignedArea(front) < 0) { front.Reverse(); back?.Reverse(); }
            if (back != null && PlanarBoolean.SignedArea(back) <= 0) back = null; // fond retourné : volume impossible

            // Anneaux (polygone, z) le long de l'axe.
            var rings = new List<(List<Vec2d> poly, double z)>();
            double tolZ = (z1 - z0) * 1e-9;
            if (back == null) { rings.Add((front, z0)); rings.Add((front, z1)); }
            else
            {
                double zf = Math.Min(Math.Max(zFront, z0), z1), zb = Math.Min(Math.Max(zBack, zf), z1);
                if (zb - zf <= tolZ) { rings.Add((front, z0)); rings.Add((front, z1)); }
                else
                {
                    IsTapered = true;
                    rings.Add((front, z0));
                    if (zf - z0 > tolZ) rings.Add((front, zf));
                    rings.Add((back, zb));
                    if (z1 - zb > tolZ) rings.Add((back, z1));
                }
            }

            // Orientation : polygone trigo + repère direct ⇒ [B0, B1, T1, T0] a sa normale vers l'extérieur.
            bool flip = det < 0;
            Vec3d azN = az.Normalized, axN = ax.Normalized, ayN = ay.Normalized;
            int n = front.Count;
            double scale = Math.Max(Math.Max(ax.Length, ay.Length), az.Length) * (z1 - z0 + 1);
            for (int k = 0; k + 1 < rings.Count; k++)
            {
                var (pa, za) = rings[k];
                var (pb, zb) = rings[k + 1];
                double perimeter = 0;
                for (int i = 0; i < n; i++)
                {
                    int j = (i + 1) % n;
                    Vec3d b0 = Point(pa[i], za), b1 = Point(pa[j], za), t1 = Point(pb[j], zb), t0 = Point(pb[i], zb);
                    double len = (b1 - b0).Length;
                    Vec3d nq = Vec3d.Cross(b1 - b0, t1 - b0);
                    bool planar = nq.Length > 1e-18 && Math.Abs(Vec3d.Dot(t0 - b0, nq.Normalized)) <= scale * 1e-9;
                    var parts = planar ? new[] { new[] { b0, b1, t1, t0 } } : new[] { new[] { b0, b1, t1 }, new[] { b0, t1, t0 } };
                    foreach (var pts in parts)
                    {
                        if (flip) Array.Reverse(pts);
                        var f = MakeFace(pts);
                        if (f == null) continue;
                        Vec3d u = (len > 1e-12 ? b1 - b0 : t1 - t0).Normalized;
                        Vec3d v = (azN - f.n * Vec3d.Dot(azN, f.n));
                        f.uAxis = u;
                        f.vAxis = v.Length > 1e-9 ? v.Normalized : Vec3d.Cross(f.n, u);
                        f.uvOrigin = b0;
                        f.uOffset = perimeter;
                        faces.Add(f);
                        solidTris.Add((pts[0], pts[1], pts[2]));
                        if (pts.Length == 4) solidTris.Add((pts[0], pts[2], pts[3]));
                    }
                    perimeter += len;
                }
            }
            // Bouchons : premier anneau (normale −Z) et dernier (normale +Z).
            var capTris = new List<int>();
            for (int end = 0; end < 2; end++)
            {
                var (pr, z) = end == 0 ? rings[0] : rings[rings.Count - 1];
                var pts = new Vec3d[n];
                for (int i = 0; i < n; i++) pts[i] = Point(pr[i], z);
                if ((end == 0) != flip) Array.Reverse(pts);
                var f = MakeFace(pts);
                if (f == null) continue;
                f.uAxis = axN; f.vAxis = ayN; f.uvOrigin = origin;
                faces.Add(f);
                capTris.Clear();
                Earcut.Triangulate(pr, null, capTris);
                for (int t = 0; t + 2 < capTris.Count; t += 3)
                    solidTris.Add((Point(pr[capTris[t]], z), Point(pr[capTris[t + 1]], z), Point(pr[capTris[t + 2]], z)));
            }
            min = new Vec3d(double.MaxValue, double.MaxValue, double.MaxValue);
            max = new Vec3d(double.MinValue, double.MinValue, double.MinValue);
            foreach (var f in faces) { min = Vec3d.Min(min, f.min); max = Vec3d.Max(max, f.max); }
            IsValid = faces.Count > 0;
        }

        static Face MakeFace(Vec3d[] pts)
        {
            // Normale de Newell (robuste pour les polygones concaves), dans l'ordre donné.
            var nrm = new Vec3d();
            for (int i = 0; i < pts.Length; i++)
            {
                Vec3d p = pts[i], q = pts[(i + 1) % pts.Length];
                nrm.x += (p.y - q.y) * (p.z + q.z);
                nrm.y += (p.z - q.z) * (p.x + q.x);
                nrm.z += (p.x - q.x) * (p.y + q.y);
            }
            if (nrm.Length < 1e-18) return null;
            var f = new Face { pts = pts, n = nrm.Normalized };
            f.min = f.max = pts[0];
            foreach (var p in pts) { f.min = Vec3d.Min(f.min, p); f.max = Vec3d.Max(f.max, p); }
            return f;
        }

        public Vec3d ToLocal(Vec3d p)
        {
            Vec3d d = p - origin;
            return new Vec3d(i00 * d.x + i01 * d.y + i02 * d.z, i10 * d.x + i11 * d.y + i12 * d.z, i20 * d.x + i21 * d.y + i22 * d.z);
        }

        /// <summary>Point dans le volume : parité des intersections d'un rayon avec les triangles du polyèdre.</summary>
        public bool Contains(Vec3d p)
        {
            Vec3d l = ToLocal(p);
            if (!(l.z > z0 && l.z < z1)) return false;
            var d = new Vec3d(0.5381, 0.6201, 0.5711); // direction quelconque : évite arêtes et faces alignées
            bool inside = false;
            foreach (var (a, b, c) in solidTris)
            {
                Vec3d e1 = b - a, e2 = c - a, pv = Vec3d.Cross(d, e2);
                double det = Vec3d.Dot(e1, pv);
                if (Math.Abs(det) < 1e-300) continue;
                double inv = 1 / det;
                Vec3d tv = p - a;
                double u = Vec3d.Dot(tv, pv) * inv;
                if (u < 0 || u >= 1) continue;
                Vec3d q = Vec3d.Cross(tv, e1);
                double v = Vec3d.Dot(d, q) * inv;
                if (v < 0 || u + v >= 1) continue;
                if (Vec3d.Dot(e2, q) * inv > 0) inside = !inside;
            }
            return inside;
        }

        /// <summary>Coupe du volume (fermé) par un plan : segments 3D. d ≥ 0 compte comme "au-dessus" partout,
        /// ce qui garde la coupe cohérente même quand le plan passe par un sommet.</summary>
        internal void Section(Vec3d n, Vec3d p0, List<(Vec3d, Vec3d)> output)
        {
            var hits = new List<Vec3d>();
            foreach (var f in faces)
            {
                Vec3d dir = Vec3d.Cross(n, f.n);
                if (dir.Length < 1e-12) continue; // face parallèle au plan
                hits.Clear();
                int m = f.pts.Length;
                for (int i = 0; i < m; i++)
                {
                    Vec3d a = f.pts[i], b = f.pts[(i + 1) % m];
                    double da = Vec3d.Dot(a - p0, n), db = Vec3d.Dot(b - p0, n);
                    if ((da >= 0) == (db >= 0)) continue;
                    hits.Add(MeshCutCore.EdgeHit(a, da, b, db));
                }
                if (hits.Count < 2) continue;
                hits.Sort((l, r) => Vec3d.Dot(l, dir).CompareTo(Vec3d.Dot(r, dir)));
                for (int i = 0; i + 1 < hits.Count; i += 2) output.Add((hits[i], hits[i + 1]));
            }
        }
    }

    /// <summary>Triangles coplanaires d'une même face, aux attributs continus (une seule application affine
    /// position → normale, UV, couleur, tangente), découpés ensemble.</summary>
    sealed class FaceGroup
    {
        public readonly List<CutTri> tris = new List<CutTri>();
        public Vec3d n, e1, e2;
        public readonly Vec3d o;
        public readonly int sub;
        readonly CutTri first;
        Vec2d t1, t2;
        double det;

        public FaceGroup(CutTri t, Vec3d normal)
        {
            first = t; n = normal; sub = t.sub; o = t.a.p;
            e1 = (t.b.p - t.a.p).Normalized;
            e2 = Vec3d.Cross(n, e1);
            t1 = To2D(t.b.p); t2 = To2D(t.c.p);
            det = t1.x * t2.y - t2.x * t1.y;
            tris.Add(t);
        }

        public Vec2d To2D(Vec3d q) { Vec3d d = q - o; return new Vec2d(Vec3d.Dot(d, e1), Vec3d.Dot(d, e2)); }

        /// <summary>Plan recalculé sur tous les triangles (normales pondérées par l'aire) : un premier triangle
        /// très fin donne une normale imprécise, qui écarte le plan de la face sur sa longueur.</summary>
        public void Refit()
        {
            if (tris.Count < 2) return;
            var sum = new Vec3d(0, 0, 0);
            foreach (var t in tris) sum = sum + Vec3d.Cross(t.b.p - t.a.p, t.c.p - t.a.p);
            if (sum.Length < 1e-30 || Vec3d.Dot(sum, n) <= 0) return;
            n = sum.Normalized;
            Vec3d d = first.b.p - first.a.p;
            e1 = (d - n * Vec3d.Dot(d, n)).Normalized;
            e2 = Vec3d.Cross(n, e1);
            t1 = To2D(first.b.p); t2 = To2D(first.c.p);
            det = t1.x * t2.y - t2.x * t1.y;
        }

        public Vec3d min, max;
        public void ComputeBounds()
        {
            min = new Vec3d(double.MaxValue, double.MaxValue, double.MaxValue);
            max = new Vec3d(double.MinValue, double.MinValue, double.MinValue);
            foreach (var t in tris)
            {
                min = Vec3d.Min(min, Vec3d.Min(t.a.p, Vec3d.Min(t.b.p, t.c.p)));
                max = Vec3d.Max(max, Vec3d.Max(t.a.p, Vec3d.Max(t.b.p, t.c.p)));
            }
        }

        /// <summary>Attributs en un point du plan : barycentriques (prolongées) du premier triangle.</summary>
        public CutVertex Eval(Vec2d q)
        {
            double wb = (q.x * t2.y - t2.x * q.y) / det;
            double wc = (t1.x * q.y - q.x * t1.y) / det;
            var v = CutVertex.Bary(first.a, first.b, first.c, 1 - wb - wc, wb, wc);
            v.p = o + e1 * q.x + e2 * q.y;
            return v;
        }

        public bool Accepts(in CutTri t, Vec3d normal, double planeTol)
        {
            if (t.sub != sub || Vec3d.Dot(normal, n) < 1 - 1e-9) return false;
            if (Math.Abs(Vec3d.Dot(t.a.p - o, n)) > planeTol || Math.Abs(Vec3d.Dot(t.b.p - o, n)) > planeTol ||
                Math.Abs(Vec3d.Dot(t.c.p - o, n)) > planeTol) return false;
            return Same(Eval(To2D(t.a.p)), t.a) && Same(Eval(To2D(t.b.p)), t.b) && Same(Eval(To2D(t.c.p)), t.c);
        }

        static bool Same(in CutVertex p, in CutVertex q)
        {
            const double uvTol = 1e-4, colTol = 2e-3;
            if (Math.Abs(p.u0 - q.u0) > uvTol || Math.Abs(p.v0 - q.v0) > uvTol) return false;
            if (Math.Abs(p.u1 - q.u1) > uvTol || Math.Abs(p.v1 - q.v1) > uvTol) return false;
            if (Math.Abs(p.r - q.r) > colTol || Math.Abs(p.g - q.g) > colTol || Math.Abs(p.b - q.b) > colTol || Math.Abs(p.a - q.a) > colTol) return false;
            if (q.n.Length > 0.5 && Vec3d.Dot(p.n, q.n) < 0.9999) return false;
            double tq = q.tx * q.tx + q.ty * q.ty + q.tz * q.tz;
            if (tq > 0.25 && (p.tx * q.tx + p.ty * q.ty + p.tz * q.tz < 0.999 || Math.Sign(p.tw) != Math.Sign(q.tw))) return false;
            return true;
        }
    }

    /// <summary>
    /// Soustraction mesh − volume extrudé, sur n'importe quel mesh (soupe de triangles).
    /// • Surface : chaque triangle touché est découpé dans son propre plan (booléen 2D robuste), puis retriangulé
    ///   en earcut ; attributs (normales, UV, couleurs, tangentes) interpolés depuis le triangle d'origine.
    /// • Faces internes (si le mesh est fermé) : chaque face du volume est intersectée avec la coupe du mesh par
    ///   son plan (pair/impair) ; on garde ce qui est dans la matière, normale retournée vers le trou.
    /// • Faces coplanaires : chaque test se fait à ε derrière la face (côté matière), ce qui donne la règle
    ///   classique du CSG (normales de même sens = retirée, opposées = gardée) sans cas particulier.
    /// </summary>
    public static class MeshCutCore
    {
        internal static Vec3d EdgeHit(Vec3d a, double da, Vec3d b, double db)
        {
            // Toujours dans le même sens pour qu'une arête partagée donne exactement le même point.
            if (Vec3d.Less(b, a)) { var t = a; a = b; b = t; var td = da; da = db; db = td; }
            return a + (b - a) * (da / (da - db));
        }

        public static void Bounds(List<CutTri> mesh, out Vec3d min, out Vec3d max)
        {
            min = new Vec3d(double.MaxValue, double.MaxValue, double.MaxValue);
            max = new Vec3d(double.MinValue, double.MinValue, double.MinValue);
            foreach (var t in mesh)
            {
                min = Vec3d.Min(min, Vec3d.Min(t.a.p, Vec3d.Min(t.b.p, t.c.p)));
                max = Vec3d.Max(max, Vec3d.Max(t.a.p, Vec3d.Max(t.b.p, t.c.p)));
            }
        }

        static bool Overlap(Vec3d amin, Vec3d amax, Vec3d bmin, Vec3d bmax, double pad) =>
            amin.x <= bmax.x + pad && amax.x >= bmin.x - pad &&
            amin.y <= bmax.y + pad && amax.y >= bmin.y - pad &&
            amin.z <= bmax.z + pad && amax.z >= bmin.z - pad;

        /// <summary>Une seule découpe (raccourci de <see cref="SubtractAll"/>).</summary>
        public static List<CutTri> Subtract(List<CutTri> mesh, CutPrism prism, bool caps, int capSub, double uvScale) =>
            SubtractAll(mesh, new List<CutPrism> { prism }, caps, capSub, uvScale);

        /// <summary>
        /// Soustrait TOUTES les découpes en une seule passe, depuis le mesh d'origine (pas de redécoupe des morceaux
        /// produits par la découpe précédente) :
        /// • chaque face plane du mesh est découpée une fois par l'union des volumes qui la touchent ;
        /// • chaque plan de face interne est traité une fois (faces coplanaires de plusieurs volumes réunies), et ne
        ///   garde que ce qui a de la matière dehors (dans le mesh, hors de tout volume) et dedans (dans le mesh).
        /// </summary>
        /// <param name="caps">Générer les faces internes (n'a de sens que si le mesh est fermé).</param>
        /// <param name="capSub">Sous-mesh (matériau) des faces internes.</param>
        /// <param name="uvScale">Répétitions de texture par unité sur les faces internes.</param>
        internal static Action<string> DebugLog;

        public static List<CutTri> SubtractAll(List<CutTri> mesh, List<CutPrism> prisms, bool caps, int capSub, double uvScale)
        {
            if (mesh.Count == 0) return mesh;
            Bounds(mesh, out Vec3d mmin, out Vec3d mmax);
            double scale = Math.Max((mmax - mmin).Length, 1e-6);
            // Décalage "côté matière" pour départager les faces coplanaires. Très petit devant la tolérance de
            // soudure (1e-6) : sur une face en biais il déplace la coupe de eps / sin(angle).
            double eps = scale * 1e-9;
            double pad = scale * 1e-5;
            // Faces parallèles plus proches que ça : confondues (même échelle que la soudure de Finish).
            double snapTol = scale * 1e-6;
            var active = new List<CutPrism>();
            foreach (var p in prisms)
                if (p != null && p.IsValid && Overlap(mmin, mmax, p.min, p.max, pad)) active.Add(p);
            if (active.Count == 0) return mesh;

            var result = new List<CutTri>(mesh.Count + 64 * active.Count);
            var section = new List<(Vec3d, Vec3d)>();
            var segs = new List<Seg2>();
            var pts2 = new List<Vec2d>();
            var tris2 = new List<int>();
            var near = new List<CutPrism>();

            // 1. Surface du mesh : triangles touchés regroupés par face plane (même plan, même sous-mesh, attributs
            //    continus), chaque face découpée d'un coup par l'union des volumes qui la touchent.
            var groups = new List<FaceGroup>();
            // Même échelle que la soudure : des triangles qu'elle considère dans le même plan sont une seule face.
            double planeTol = snapTol * 0.5;
            foreach (var T in mesh)
            {
                Vec3d tmin = Vec3d.Min(T.a.p, Vec3d.Min(T.b.p, T.c.p)), tmax = Vec3d.Max(T.a.p, Vec3d.Max(T.b.p, T.c.p));
                bool touched = false;
                foreach (var p in active) if (Overlap(tmin, tmax, p.min, p.max, pad)) { touched = true; break; }
                if (!touched) { result.Add(T); continue; }

                Vec3d nrm = Vec3d.Cross(T.b.p - T.a.p, T.c.p - T.a.p);
                if (nrm.Length < 1e-20 || (T.b.p - T.a.p).Length < 1e-20) continue; // triangle dégénéré : retiré
                nrm = nrm.Normalized;
                FaceGroup g = null;
                foreach (var cand in groups)
                    if (cand.Accepts(T, nrm, planeTol)) { g = cand; break; }
                if (g == null) { g = new FaceGroup(T, nrm); groups.Add(g); }
                else g.tris.Add(T);
            }

            foreach (var g in groups)
            {
                g.Refit();
                g.ComputeBounds();
                near.Clear();
                foreach (var p in active) if (Overlap(g.min, g.max, p.min, p.max, pad)) near.Add(p);
                // Plan de test : juste derrière la face, dans la matière.
                // Si une face de volume est confondue avec la face du mesh (à snapTol près : flottants float32 du mesh,
                // recoupe d'un trou existant, découpe à fleur), on prend SON plan, exact en double : le plan tiré des
                // triangles du mesh peut pencher (bande très fine, sommets à quelques ulp) et traverser le volume voisin.
                // On teste alors au-delà de tous les sommets de la face et de toutes les faces confondues.
                Vec3d secN = g.n, secO = g.o;
                double dist = 0;
                bool onPrismFace = false;
                foreach (var p in near)
                {
                    foreach (var F in p.faces)
                    {
                        double dn = Vec3d.Dot(F.n, g.n);
                        if (Math.Abs(dn) < 1 - 1e-6) continue;
                        Vec3d fn = dn > 0 ? F.n : -F.n;
                        Vec3d fo = onPrismFace ? secO : F.pts[0];
                        Vec3d rn = onPrismFace ? secN : fn;
                        double m = 0;
                        foreach (var T in g.tris)
                        {
                            m = Math.Max(m, Math.Abs(Vec3d.Dot(T.a.p - fo, rn)));
                            m = Math.Max(m, Math.Abs(Vec3d.Dot(T.b.p - fo, rn)));
                            m = Math.Max(m, Math.Abs(Vec3d.Dot(T.c.p - fo, rn)));
                        }
                        foreach (var q in F.pts) m = Math.Max(m, Math.Abs(Vec3d.Dot(q - fo, rn)));
                        if (m > snapTol) continue;
                        if (!onPrismFace) { onPrismFace = true; secN = fn; secO = F.pts[0]; }
                        dist = Math.Max(dist, m);
                    }
                }
                if (!onPrismFace)
                    foreach (var T in g.tris)
                    {
                        // Les triangles du groupe ne sont dans le plan de référence qu'à planeTol près.
                        dist = Math.Max(dist, Math.Abs(Vec3d.Dot(T.a.p - secO, secN)));
                        dist = Math.Max(dist, Math.Abs(Vec3d.Dot(T.b.p - secO, secN)));
                        dist = Math.Max(dist, Math.Abs(Vec3d.Dot(T.c.p - secO, secN)));
                    }
                double depth = eps + 2 * dist;
                secO = secO - secN * depth;

                segs.Clear();
                double fullArea = 0;
                foreach (var T in g.tris)
                {
                    Vec2d a = g.To2D(T.a.p), b = g.To2D(T.b.p), c = g.To2D(T.c.p);
                    // Arêtes partagées entre deux triangles du groupe : comptées deux fois, elles s'annulent en
                    // pair/impair ; il reste le contour de la face.
                    segs.Add(new Seg2(a, b, 0)); segs.Add(new Seg2(b, c, 0)); segs.Add(new Seg2(c, a, 0));
                    fullArea += 0.5 * Math.Abs((b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y));
                }
                int faceSegs = segs.Count;
                for (int k = 0; k < near.Count; k++)
                {
                    section.Clear();
                    near[k].Section(secN, secO, section);
                    foreach (var (sa, sb) in section) segs.Add(new Seg2(g.To2D(sa), g.To2D(sb), 1 + k));
                }
                DebugLog?.Invoke($"groupe tris={g.tris.Count} n=({g.n.x:F3},{g.n.y:F3},{g.n.z:F3}) o=({g.o.x:R},{g.o.y:R},{g.o.z:R}) surFace={onPrismFace} dist={dist:E2} segs={faceSegs}/{segs.Count} near={near.Count}");
                if (segs.Count == faceSegs)
                {
                    // Aucun volume ne coupe le plan : chaque triangle est soit entièrement dedans, soit dehors.
                    foreach (var T in g.tris)
                    {
                        Vec3d c = (T.a.p + T.b.p + T.c.p) * (1.0 / 3);
                        c = c - secN * Vec3d.Dot(c - secO, secN); // projeté sur le plan de test
                        bool inside = false;
                        foreach (var p in near) if (p.Contains(c)) { inside = true; break; }
                        if (!inside) result.Add(T);
                    }
                    continue;
                }

                var loops = PlanarBoolean.Loops(segs, 1 + near.Count, OutsideAll, snapTol * 0.5);
                if (DebugLog != null)
                {
                    foreach (var sg in segs) DebugLog($"   seg g{sg.group} ({sg.a.x:R},{sg.a.y:R})->({sg.b.x:R},{sg.b.y:R})");
                    foreach (var l in loops) DebugLog("   boucle " + string.Join(" ", l.ConvertAll(q => $"({q.x:F5},{q.y:F5})")));
                }
                if (loops.Count == 0) continue; // face entièrement retirée
                double loopsArea = 0;
                foreach (var l in loops) loopsArea += PlanarBoolean.SignedArea(l);
                if (Math.Abs(loopsArea - fullArea) <= fullArea * 1e-9) { result.AddRange(g.tris); continue; } // intacte

                pts2.Clear(); tris2.Clear();
                PlanarBoolean.Triangulate(loops, pts2, tris2);
                for (int i = 0; i < tris2.Count; i += 3)
                    AddOriented(result, g.Eval(pts2[tris2[i]]), g.Eval(pts2[tris2[i + 1]]), g.Eval(pts2[tris2[i + 2]]), g.n, g.sub);
            }

            if (!caps) return result;

            // 2. Faces internes, par plan : les faces de volumes coplanaires et de même sens sont réunies (pas de
            //    doublon entre deux découpes alignées). On garde ce qui a de la matière dehors (dans le mesh et hors
            //    de tout volume) et dedans (dans le mesh d'origine).
            var planes = new List<CapPlane>();
            for (int pi = 0; pi < active.Count; pi++)
                foreach (var F in active[pi].faces)
                {
                    if (!Overlap(F.min, F.max, mmin, mmax, pad)) continue;
                    CapPlane cp = null;
                    foreach (var c in planes)
                        if (Vec3d.Dot(c.n, F.n) > 1 - 1e-9 && Math.Abs(Vec3d.Dot(F.pts[0] - c.o, c.n)) <= planeTol) { cp = c; break; }
                    if (cp == null) { cp = new CapPlane(F); planes.Add(cp); }
                    cp.faces.Add(F);
                }

            var sectionIn = new List<(Vec3d, Vec3d)>();
            foreach (var cp in planes)
            {
                // Les faces réunies ne sont coplanaires qu'à planeTol près (bruit flottant des transforms : une
                // face légèrement inclinée s'écarte du plan sur sa longueur). Les plans de test doivent passer
                // au-delà de toutes, sinon un volume du plan se voit lui-même "dehors" et efface sa propre face.
                double dev = 0;
                foreach (var F in cp.faces)
                    foreach (var q in F.pts) dev = Math.Max(dev, Math.Abs(Vec3d.Dot(q - cp.o, cp.n)));
                // Idem pour une face du mesh confondue avec le plan (recoupe d'un trou déjà là, découpe à fleur) : un
                // triangle dont les trois sommets sont à moins de snapTol du plan (sans test de normale, imprécise sur
                // un triangle très fin).
                foreach (var T in mesh)
                {
                    double da = Math.Abs(Vec3d.Dot(T.a.p - cp.o, cp.n));
                    if (da > snapTol) continue;
                    double db = Math.Abs(Vec3d.Dot(T.b.p - cp.o, cp.n));
                    if (db > snapTol) continue;
                    double dc = Math.Abs(Vec3d.Dot(T.c.p - cp.o, cp.n));
                    if (dc > snapTol) continue;
                    dev = Math.Max(dev, Math.Max(da, Math.Max(db, dc)));
                }
                double off = eps + 2 * dev;
                Vec3d pOut = cp.o + cp.n * off, pIn = cp.o - cp.n * off;
                section.Clear();
                sectionIn.Clear();
                // Pas de filtre par boîte englobante : le pair/impair a besoin de toute la coupe.
                foreach (var T in mesh)
                {
                    TriangleSection(T, cp.n, pOut, section);
                    TriangleSection(T, cp.n, pIn, sectionIn);
                }
                if (section.Count == 0 || sectionIn.Count == 0) continue;

                // Groupes : 0..F-1 = faces du plan, F = matière dehors, F+1 = matière dedans, F+2.. = volumes (dehors).
                int nf = cp.faces.Count;
                segs.Clear();
                for (int f = 0; f < nf; f++)
                {
                    var pts = cp.faces[f].pts;
                    for (int i = 0; i < pts.Length; i++) segs.Add(new Seg2(cp.To2D(pts[i]), cp.To2D(pts[(i + 1) % pts.Length]), f));
                }
                foreach (var (sa, sb) in section) segs.Add(new Seg2(cp.To2D(sa), cp.To2D(sb), nf));
                foreach (var (sa, sb) in sectionIn) segs.Add(new Seg2(cp.To2D(sa), cp.To2D(sb), nf + 1));
                cp.ComputeBounds();
                int ng = nf + 2;
                foreach (var p in active)
                {
                    if (!Overlap(cp.min, cp.max, p.min, p.max, pad)) continue;
                    var outSec = new List<(Vec3d, Vec3d)>();
                    p.Section(cp.n, pOut, outSec);
                    if (outSec.Count == 0) continue;
                    foreach (var (sa, sb) in outSec) segs.Add(new Seg2(cp.To2D(sa), cp.To2D(sb), ng));
                    ng++;
                }
                int faceCount = nf;
                PlanarBoolean.FillRule rule = ins =>
                {
                    bool onFace = false;
                    for (int f = 0; f < faceCount; f++) if (ins[f]) { onFace = true; break; }
                    if (!onFace || !ins[faceCount] || !ins[faceCount + 1]) return false;
                    for (int k = faceCount + 2; k < ins.Length; k++) if (ins[k]) return false;
                    return true;
                };

                var loops = PlanarBoolean.Loops(segs, ng, rule, snapTol * 0.5);
                if (loops.Count == 0) continue;
                pts2.Clear(); tris2.Clear();
                PlanarBoolean.Triangulate(loops, pts2, tris2);

                var F0 = cp.faces[0];
                Vec3d capN = -cp.n;
                Vec3d bit = Vec3d.Cross(capN, F0.uAxis);
                double w = Vec3d.Dot(bit, F0.vAxis) >= 0 ? 1 : -1;
                for (int i = 0; i < tris2.Count; i += 3)
                {
                    var v = new CutVertex[3];
                    for (int k = 0; k < 3; k++)
                    {
                        Vec3d pos = cp.To3D(pts2[tris2[i + k]]);
                        Vec3d rel = pos - F0.uvOrigin;
                        double u = (Vec3d.Dot(rel, F0.uAxis) + F0.uOffset) * uvScale, vv = Vec3d.Dot(rel, F0.vAxis) * uvScale;
                        v[k] = new CutVertex
                        {
                            p = pos, n = capN,
                            tx = F0.uAxis.x, ty = F0.uAxis.y, tz = F0.uAxis.z, tw = w,
                            u0 = u, v0 = vv, u1 = u, v1 = vv,
                            r = 1, g = 1, b = 1, a = 1
                        };
                    }
                    AddOriented(result, v[0], v[1], v[2], capN, capSub);
                }
            }
            return result;
        }

        /// <summary>Dans la face (groupe 0) et dans aucun volume (groupes 1..n).</summary>
        static bool OutsideAll(bool[] ins)
        {
            if (!ins[0]) return false;
            for (int k = 1; k < ins.Length; k++) if (ins[k]) return false;
            return true;
        }

        /// <summary>Plan de faces internes : faces de volumes coplanaires et de même sens.</summary>
        sealed class CapPlane
        {
            public readonly List<CutPrism.Face> faces = new List<CutPrism.Face>();
            public readonly Vec3d n, o, e1, e2;
            public Vec3d min, max;

            public CapPlane(CutPrism.Face f)
            {
                n = f.n; o = f.pts[0];
                e1 = (f.pts[1] - f.pts[0]).Normalized;
                if (e1.Length < 0.5) e1 = Vec3d.Cross(n, Math.Abs(n.x) < 0.9 ? new Vec3d(1, 0, 0) : new Vec3d(0, 1, 0)).Normalized;
                e2 = Vec3d.Cross(n, e1);
            }

            public Vec2d To2D(Vec3d q) { Vec3d d = q - o; return new Vec2d(Vec3d.Dot(d, e1), Vec3d.Dot(d, e2)); }
            public Vec3d To3D(Vec2d q) => o + e1 * q.x + e2 * q.y;

            public void ComputeBounds()
            {
                min = new Vec3d(double.MaxValue, double.MaxValue, double.MaxValue);
                max = new Vec3d(double.MinValue, double.MinValue, double.MinValue);
                foreach (var f in faces) { min = Vec3d.Min(min, f.min); max = Vec3d.Max(max, f.max); }
            }
        }

        internal static void TriangleSection(in CutTri T, Vec3d n, Vec3d p0, List<(Vec3d, Vec3d)> output)
        {
            Vec3d a = T.a.p, b = T.b.p, c = T.c.p;
            double da = Vec3d.Dot(a - p0, n), db = Vec3d.Dot(b - p0, n), dc = Vec3d.Dot(c - p0, n);
            bool sa = da >= 0, sb = db >= 0, sc = dc >= 0;
            if (sa == sb && sb == sc) return;
            Vec3d h0, h1;
            if (sa == sb) { h0 = EdgeHit(b, db, c, dc); h1 = EdgeHit(c, dc, a, da); }
            else if (sb == sc) { h0 = EdgeHit(a, da, b, db); h1 = EdgeHit(c, dc, a, da); }
            else { h0 = EdgeHit(a, da, b, db); h1 = EdgeHit(b, db, c, dc); }
            output.Add((h0, h1));
        }

        static void AddOriented(List<CutTri> output, CutVertex a, CutVertex b, CutVertex c, Vec3d normal, int sub)
        {
            Vec3d cr = Vec3d.Cross(b.p - a.p, c.p - a.p);
            double d = Vec3d.Dot(cr, normal);
            if (cr.Length < 1e-24) return;
            output.Add(d >= 0 ? new CutTri { a = a, b = b, c = c, sub = sub } : new CutTri { a = a, b = c, c = b, sub = sub });
        }

        /// <summary>Vrai si chaque arête (positions soudées) est partagée par un nombre pair de triangles.</summary>
        public static bool IsClosed(List<CutTri> mesh)
        {
            if (mesh.Count == 0) return false;
            Bounds(mesh, out Vec3d mn, out Vec3d mx);
            double q = 1.0 / Math.Max((mx - mn).Length * 1e-6, 1e-9);
            (long, long, long) K(Vec3d p) => ((long)Math.Round(p.x * q), (long)Math.Round(p.y * q), (long)Math.Round(p.z * q));
            var count = new Dictionary<((long, long, long), (long, long, long)), int>();
            void Add((long, long, long) u, (long, long, long) v)
            {
                if (u.Equals(v)) return;
                var key = u.CompareTo(v) < 0 ? (u, v) : (v, u);
                count[key] = count.TryGetValue(key, out int c) ? c + 1 : 1;
            }
            foreach (var t in mesh)
            {
                var a = K(t.a.p); var b = K(t.b.p); var c = K(t.c.p);
                Add(a, b); Add(b, c); Add(c, a);
            }
            foreach (var kv in count)
                if ((kv.Value & 1) != 0) return false;
            return true;
        }

        /// <summary>Arêtes sans vis-à-vis (positions exactes, après <see cref="Finish"/>) : 0 = mesh fermé, sans trou.</summary>
        public static int CountOpenEdges(List<CutTri> mesh)
        {
            var d = new Dictionary<((double, double, double), (double, double, double)), int>();
            (double, double, double) K(Vec3d p) => (p.x, p.y, p.z);
            void Add((double, double, double) u, (double, double, double) v)
            {
                if (u.Equals(v)) return;
                d[(u, v)] = d.TryGetValue((u, v), out int c) ? c + 1 : 1;
            }
            foreach (var t in mesh)
            {
                var a = K(t.a.p); var b = K(t.b.p); var c = K(t.c.p);
                Add(a, b); Add(b, c); Add(c, a);
            }
            int open = 0;
            foreach (var kv in d)
            {
                d.TryGetValue((kv.Key.Item2, kv.Key.Item1), out int back);
                if (back != kv.Value) open++;
            }
            return open;
        }

        /// <summary>Nettoyage final après toutes les découpes : soudure des positions puis suppression des jonctions en T.</summary>
        public static void Finish(List<CutTri> mesh)
        {
            if (mesh.Count == 0) return;
            Bounds(mesh, out Vec3d mn, out Vec3d mx);
            double tol = Math.Max((mx - mn).Length * 1e-6, 1e-9);
            SnapPositions(mesh, tol);
            // Triangles devenus plats après soudure : invisibles, on les retire AVANT de réparer les jonctions en T
            // (un triangle plat retiré laisse justement un sommet au milieu de l'arête du voisin).
            RemoveFlat(mesh, tol);
            FixTJunctions(mesh, tol);
            SnapPositions(mesh, tol);
            RemoveFlat(mesh, tol * 1e-3);
        }

        static void RemoveFlat(List<CutTri> mesh, double tol)
        {
            mesh.RemoveAll(t =>
            {
                Vec3d ab = t.b.p - t.a.p, ac = t.c.p - t.a.p, bc = t.c.p - t.b.p;
                double longest = Math.Max(ab.Length, Math.Max(ac.Length, bc.Length));
                return Vec3d.Cross(ab, ac).Length <= tol * longest;
            });
        }

        /// <summary>
        /// Supprime les jonctions en T : un sommet posé au milieu de l'arête d'un autre triangle (faces découpées
        /// et faces internes calculées séparément) coupe ce triangle en deux. Sans ça, fissures d'un pixel.
        /// </summary>
        public static void FixTJunctions(List<CutTri> mesh, double tol)
        {
            if (mesh.Count == 0) return;
            Bounds(mesh, out Vec3d mn, out Vec3d mx);
            double cell = Math.Max((mx - mn).Length / 64, tol * 10);
            var grid = new Dictionary<(long, long, long), List<Vec3d>>();
            var seen = new HashSet<(double, double, double)>();
            (long, long, long) C(Vec3d p) => ((long)Math.Floor(p.x / cell), (long)Math.Floor(p.y / cell), (long)Math.Floor(p.z / cell));
            foreach (var t in mesh)
                foreach (var p in new[] { t.a.p, t.b.p, t.c.p })
                {
                    if (!seen.Add((p.x, p.y, p.z))) continue;
                    var k = C(p);
                    if (!grid.TryGetValue(k, out var l)) grid[k] = l = new List<Vec3d>();
                    l.Add(p);
                }

            // Premier sommet strictement à l'intérieur de l'arête a→b (à moins de tol de la droite), sinon null.
            bool FindOnEdge(Vec3d a, Vec3d b, out double tBest)
            {
                tBest = 0;
                Vec3d ab = b - a;
                double len2 = Vec3d.Dot(ab, ab);
                if (len2 <= tol * tol) return false;
                double len = Math.Sqrt(len2), tTol = tol / len;
                var lo = C(Vec3d.Min(a, b)); var hi = C(Vec3d.Max(a, b));
                bool found = false;
                double best = 2;
                for (long x = lo.Item1 - 1; x <= hi.Item1 + 1; x++)
                    for (long y = lo.Item2 - 1; y <= hi.Item2 + 1; y++)
                        for (long z = lo.Item3 - 1; z <= hi.Item3 + 1; z++)
                        {
                            if (!grid.TryGetValue((x, y, z), out var list)) continue;
                            foreach (var p in list)
                            {
                                double t = Vec3d.Dot(p - a, ab) / len2;
                                if (t <= tTol || t >= 1 - tTol) continue;
                                if ((a + ab * t - p).Length > tol) continue;
                                if (t < best) { best = t; found = true; }
                            }
                        }
                tBest = best;
                return found;
            }

            var work = new Stack<CutTri>(mesh);
            mesh.Clear();
            int guard = 0;
            while (work.Count > 0)
            {
                var t = work.Pop();
                if (++guard > 1_000_000) { mesh.Add(t); continue; }
                // Arêtes a→b, b→c, c→a : on coupe sur la première qui porte un sommet.
                if (FindOnEdge(t.a.p, t.b.p, out double s))
                {
                    var m = Lerp(t.a, t.b, s);
                    work.Push(new CutTri { a = t.a, b = m, c = t.c, sub = t.sub });
                    work.Push(new CutTri { a = m, b = t.b, c = t.c, sub = t.sub });
                }
                else if (FindOnEdge(t.b.p, t.c.p, out s))
                {
                    var m = Lerp(t.b, t.c, s);
                    work.Push(new CutTri { a = t.a, b = t.b, c = m, sub = t.sub });
                    work.Push(new CutTri { a = t.a, b = m, c = t.c, sub = t.sub });
                }
                else if (FindOnEdge(t.c.p, t.a.p, out s))
                {
                    var m = Lerp(t.c, t.a, s);
                    work.Push(new CutTri { a = t.a, b = t.b, c = m, sub = t.sub });
                    work.Push(new CutTri { a = m, b = t.b, c = t.c, sub = t.sub });
                }
                else mesh.Add(t);
            }
        }

        static CutVertex Lerp(in CutVertex a, in CutVertex b, double t)
        {
            // On garde la position exacte du sommet trouvé, à tol près : recalée par SnapPositions ensuite.
            return CutVertex.Bary(a, b, a, 1 - t, t, 0);
        }

        /// <summary>Rapproche les positions à moins de <paramref name="tol"/> (ferme les micro-fissures entre
        /// les faces découpées et les faces internes, calculées par deux chemins différents).</summary>
        public static void SnapPositions(List<CutTri> mesh, double tol)
        {
            var grid = new Dictionary<(long, long, long), List<Vec3d>>();
            double inv = 1 / tol;
            Vec3d Snap(Vec3d p)
            {
                long cx = (long)Math.Floor(p.x * inv), cy = (long)Math.Floor(p.y * inv), cz = (long)Math.Floor(p.z * inv);
                for (long x = cx - 1; x <= cx + 1; x++)
                    for (long y = cy - 1; y <= cy + 1; y++)
                        for (long z = cz - 1; z <= cz + 1; z++)
                            if (grid.TryGetValue((x, y, z), out var list))
                                foreach (var r in list)
                                    if ((r - p).Length <= tol) return r;
                var key = (cx, cy, cz);
                if (!grid.TryGetValue(key, out var l)) grid[key] = l = new List<Vec3d>();
                l.Add(p);
                return p;
            }
            for (int i = 0; i < mesh.Count; i++)
            {
                var t = mesh[i];
                t.a.p = Snap(t.a.p); t.b.p = Snap(t.b.p); t.c.p = Snap(t.c.p);
                mesh[i] = t;
            }
        }
    }
}
