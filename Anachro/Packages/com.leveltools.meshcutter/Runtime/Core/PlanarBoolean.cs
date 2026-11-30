using System;
using System.Collections.Generic;

namespace LevelTools.MeshCutting
{
    /// <summary>Segment 2D appartenant à un groupe (un polygone ou une coupe de mesh fermé).</summary>
    public struct Seg2
    {
        public Vec2d a, b;
        public int group;
        public Seg2(Vec2d a, Vec2d b, int group) { this.a = a; this.b = b; this.group = group; }
    }

    /// <summary>
    /// Booléen 2D robuste par bandes verticales sur une "soupe" de segments.
    /// Chaque groupe est lu en pair/impair (un groupe = des boucles fermées, dans n'importe quel ordre/sens) ;
    /// une règle combine les groupes (ex. "dans 0 et pas dans 1"). Le plan est découpé aux x de toutes les
    /// extrémités et intersections : dans une bande, rien ne se croise, l'état plein/vide se lit de bas en haut.
    /// Supporte chevauchements, débordements, bords confondus, contacts en un point.
    /// Sortie : boucles fermées du plein (contours en sens trigo, trous en sens horaire), sans points alignés.
    /// </summary>
    public static class PlanarBoolean
    {
        public delegate bool FillRule(bool[] insideByGroup);
        internal static bool DebugNoSnap;
        internal static Action<string> DebugLog;

        struct Edge
        {
            public double x0, y0, x1, y1;
            public int group;
            public double YAt(double x) => y0 + (x - x0) * (y1 - y0) / (x1 - x0);
        }

        struct ActiveEdge
        {
            public double ya, yb, ym, slope;
            public int group;
        }

        struct Crossing
        {
            public double ya, yb;
            public bool solidBelow, solidAbove;
        }

        sealed class Slab
        {
            public double xa, xb;
            public readonly List<Crossing> crossings = new List<Crossing>();
        }

        /// <param name="snapTol">Écart sous lequel deux sommets / un sommet et une arête sont confondus (au moins 20 eps).
        /// L'appelant y met l'échelle de sa soudure finale : ce qu'elle fusionnera de toute façon doit l'être ici
        /// aussi, sinon deux arêtes presque confondues se croisent sous un angle infime et découpent n'importe quoi.</param>
        public static List<List<Vec2d>> Loops(IReadOnlyList<Seg2> segs, int groupCount, FillRule rule, double snapTol = 0)
        {
            var loops = new List<List<Vec2d>>();
            if (segs == null || segs.Count == 0) return loops;
            double eps = ComputeEps(segs);
            double tol = Math.Max(eps * 20, snapTol);
            if (!DebugNoSnap) segs = SnapNearCoincident(segs, tol);

            // 1. Abscisses des extrémités regroupées à eps près, et chaque extrémité recalée sur l'abscisse commune.
            //    Une arête est verticale SI ET SEULEMENT SI ses deux extrémités tombent sur la même abscisse : plus de
            //    zone grise où une arête presque verticale (|dx| ≈ eps) crée une bande plus fine que la tolérance,
            //    dans laquelle ses croisements, fusionnés, ne découpent plus rien.
            var xsEnd = new List<double>(segs.Count * 2);
            foreach (var s in segs) { xsEnd.Add(s.a.x); xsEnd.Add(s.b.x); }
            xsEnd.Sort();
            // Même tolérance que le recalage des quasi-coïncidences (20 eps) : les bandes issues des extrémités font
            // au moins 20 eps de large, donc un croisement intérieur (gardé dès qu'il est à plus d'eps d'un bord)
            // découpe toujours sa bande.
            xsEnd = Dedupe(xsEnd, tol);
            var edges = new List<Edge>(segs.Count);
            foreach (var s in segs)
            {
                var a = new Vec2d(Snap(xsEnd, s.a.x), s.a.y);
                var b = new Vec2d(Snap(xsEnd, s.b.x), s.b.y);
                if (a.x == b.x) continue; // verticale
                if (a.x > b.x) { var t = a; a = b; b = t; }
                edges.Add(new Edge { x0 = a.x, y0 = a.y, x1 = b.x, y1 = b.y, group = s.group });
            }
            // Intersections : ajoutées sauf si elles tombent sur une abscisse d'extrémité (à eps près).
            var xs = new List<double>(xsEnd);
            for (int i = 0; i < edges.Count; i++)
                for (int j = i + 1; j < edges.Count; j++)
                    if (TryIntersectX(edges[i], edges[j], out double ix) && Math.Abs(Snap(xsEnd, ix) - ix) > eps) xs.Add(ix);

            xs.Sort();
            xs = Dedupe(xs, eps);
            if (xs.Count < 2) return loops;
            DebugLog?.Invoke($"eps={eps:E3} xs=" + string.Join(" ", xs.ConvertAll(v => v.ToString("R"))));

            // 2. Pour chaque bande : arêtes triées, confondues regroupées, état plein/vide via la règle.
            var slabs = new Slab[xs.Count - 1];
            var active = new List<ActiveEdge>();
            var inside = new bool[groupCount];
            for (int s = 0; s < slabs.Length; s++)
            {
                var slab = slabs[s] = new Slab { xa = xs[s], xb = xs[s + 1] };
                double xm = 0.5 * (slab.xa + slab.xb);
                active.Clear();
                foreach (var e in edges)
                {
                    if (e.x0 > slab.xa + eps || e.x1 < slab.xb - eps) continue;
                    active.Add(new ActiveEdge
                    {
                        ya = e.YAt(slab.xa), yb = e.YAt(slab.xb), ym = e.YAt(xm),
                        slope = (e.y1 - e.y0) / (e.x1 - e.x0), group = e.group
                    });
                }
                active.Sort((l, r) => l.ym != r.ym ? l.ym.CompareTo(r.ym) : l.slope.CompareTo(r.slope));

                Array.Clear(inside, 0, inside.Length);
                bool solid = false;
                for (int k = 0; k < active.Count;)
                {
                    var c = new Crossing { ya = active[k].ya, yb = active[k].yb, solidBelow = solid };
                    // Arêtes confondues = un seul passage (pas de face fantôme d'épaisseur nulle).
                    while (k < active.Count && Math.Abs(active[k].ya - c.ya) < eps && Math.Abs(active[k].yb - c.yb) < eps)
                    {
                        inside[active[k].group] = !inside[active[k].group];
                        k++;
                    }
                    solid = rule(inside);
                    c.solidAbove = solid;
                    DebugLog?.Invoke($"  bande[{slab.xa:R},{slab.xb:R}] ya={c.ya:R} yb={c.yb:R} plein: {c.solidBelow}->{c.solidAbove}");
                    if (c.solidAbove != c.solidBelow) slab.crossings.Add(c); // seules les frontières comptent
                }
            }

            // 3. Points de coupure sur chaque verticale, partagés par les deux bandes voisines.
            var bp = new List<double>[xs.Count];
            for (int i = 0; i < bp.Length; i++) bp[i] = new List<double>();
            for (int s = 0; s < slabs.Length; s++)
                foreach (var c in slabs[s].crossings) { bp[s].Add(c.ya); bp[s + 1].Add(c.yb); }
            for (int i = 0; i < bp.Length; i++) { bp[i].Sort(); bp[i] = Dedupe(bp[i], eps); }
            for (int s = 0; s < slabs.Length; s++)
            {
                var cs = slabs[s].crossings;
                for (int k = 0; k < cs.Count; k++)
                {
                    var c = cs[k];
                    c.ya = Snap(bp[s], c.ya);
                    c.yb = Snap(bp[s + 1], c.yb);
                    cs[k] = c;
                }
            }

            // 4. Frontière orientée, plein à gauche : segments des bandes + segments verticaux.
            var bsegs = new List<(Vec2d a, Vec2d b)>();
            var leftSides = new List<(double lo, double hi)>[slabs.Length];
            var rightSides = new List<(double lo, double hi)>[slabs.Length];
            for (int s = 0; s < slabs.Length; s++)
            {
                var slab = slabs[s];
                leftSides[s] = new List<(double, double)>();
                rightSides[s] = new List<(double, double)>();
                for (int k = 0; k < slab.crossings.Count; k++)
                {
                    var c = slab.crossings[k];
                    var pa = new Vec2d(slab.xa, c.ya);
                    var pb = new Vec2d(slab.xb, c.yb);
                    bsegs.Add(c.solidAbove ? (pa, pb) : (pb, pa));
                    if (c.solidAbove && k + 1 < slab.crossings.Count)
                    {
                        leftSides[s].Add((c.ya, Math.Max(c.ya, slab.crossings[k + 1].ya)));
                        rightSides[s].Add((c.yb, Math.Max(c.yb, slab.crossings[k + 1].yb)));
                    }
                }
            }
            for (int i = 0; i < xs.Count; i++)
            {
                var left = i > 0 ? rightSides[i - 1] : null;
                var right = i < slabs.Length ? leftSides[i] : null;
                var pts = bp[i];
                for (int k = 0; k + 1 < pts.Count; k++)
                {
                    double m = 0.5 * (pts[k] + pts[k + 1]);
                    bool ls = Covers(left, m), rs = Covers(right, m);
                    if (ls == rs) continue;
                    var lo = new Vec2d(xs[i], pts[k]);
                    var hi = new Vec2d(xs[i], pts[k + 1]);
                    bsegs.Add(ls ? (lo, hi) : (hi, lo)); // en montant, la gauche est côté -x
                }
            }
            if (bsegs.Count == 0) return loops;

            // 5. Boucles fermées, sans points alignés.
            loops = ChainLoops(bsegs);
            for (int i = loops.Count - 1; i >= 0; i--)
            {
                RemoveCollinear(loops[i], eps);
                if (loops[i].Count < 3) loops.RemoveAt(i);
            }
            return loops;
        }

        /// <summary>Triangule des boucles issues de <see cref="Loops"/> (contours + trous), en earcut.
        /// Ajoute les points à <paramref name="points"/> et les indices (par trois) à <paramref name="triangles"/>.</summary>
        public static void Triangulate(List<List<Vec2d>> loops, List<Vec2d> points, List<int> triangles)
        {
            var outers = new List<int>();
            var holesOf = new Dictionary<int, List<int>>();
            var areas = new double[loops.Count];
            for (int i = 0; i < loops.Count; i++)
            {
                areas[i] = SignedArea(loops[i]);
                if (areas[i] > 0) { outers.Add(i); holesOf[i] = new List<int>(); }
            }
            for (int i = 0; i < loops.Count; i++)
            {
                if (areas[i] > 0) continue;
                Vec2d probe = ProbeLeftOfLongestEdge(loops[i]);
                int best = -1;
                foreach (int o in outers)
                    if (PointInLoop(loops[o], probe) && (best < 0 || areas[o] < areas[best])) best = o;
                if (best >= 0) holesOf[best].Add(i);
            }

            var flat = new List<Vec2d>();
            var holeStarts = new List<int>();
            var tris = new List<int>();
            foreach (int o in outers)
            {
                flat.Clear(); holeStarts.Clear();
                flat.AddRange(loops[o]);
                foreach (int h in holesOf[o]) { holeStarts.Add(flat.Count); flat.AddRange(loops[h]); }
                Earcut.Triangulate(flat, holeStarts, tris);
                DelaunayFlips(flat, holeStarts, tris);
                int baseIndex = points.Count;
                points.AddRange(flat);
                foreach (int t in tris) triangles.Add(baseIndex + t);
            }
        }

        /// <summary>
        /// Améliore une triangulation sans changer ses sommets ni son nombre de triangles : chaque diagonale
        /// intérieure est retournée si le quadrilatère qu'elle coupe est convexe et que l'autre diagonale donne des
        /// triangles plus "ronds" (critère de Delaunay). Les arêtes du contour et des trous ne bougent jamais.
        /// Supprime les éventails de triangles très fins produits par earcut.
        /// </summary>
        static void DelaunayFlips(List<Vec2d> pts, List<int> holeStarts, List<int> tris)
        {
            int triCount = tris.Count / 3;
            if (triCount < 2) return;

            // Arêtes contraintes : celles des anneaux (contour puis trous).
            var fixedEdges = new HashSet<long>();
            var ringStarts = new List<int> { 0 };
            ringStarts.AddRange(holeStarts);
            for (int r = 0; r < ringStarts.Count; r++)
            {
                int s = ringStarts[r], e = r + 1 < ringStarts.Count ? ringStarts[r + 1] : pts.Count;
                for (int i = s; i < e; i++) fixedEdges.Add(Key(i, i + 1 < e ? i + 1 : s));
            }

            // Triangles en sens trigo.
            for (int t = 0; t < triCount; t++)
            {
                Vec2d a = pts[tris[3 * t]], b = pts[tris[3 * t + 1]], c = pts[tris[3 * t + 2]];
                if ((b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y) < 0)
                { int tmp = tris[3 * t + 1]; tris[3 * t + 1] = tris[3 * t + 2]; tris[3 * t + 2] = tmp; }
            }

            double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
            foreach (var p in pts) { minX = Math.Min(minX, p.x); maxX = Math.Max(maxX, p.x); minY = Math.Min(minY, p.y); maxY = Math.Max(maxY, p.y); }
            double ext = Math.Max(maxX - minX, maxY - minY), tol = 1e-10 * ext * ext * ext * ext;

            // Arête orientée → (triangle, rang de l'arête dans le triangle).
            var edgeOwner = new Dictionary<long, (int tri, int k)>();
            void Register(int t)
            {
                for (int k = 0; k < 3; k++) edgeOwner[Directed(tris[3 * t + k], tris[3 * t + (k + 1) % 3])] = (t, k);
            }
            for (int t = 0; t < triCount; t++) Register(t);

            var stack = new Stack<long>();
            for (int t = 0; t < triCount; t++)
                for (int k = 0; k < 3; k++) stack.Push(Directed(tris[3 * t + k], tris[3 * t + (k + 1) % 3]));

            int guard = triCount * 50;
            while (stack.Count > 0 && guard-- > 0)
            {
                long de = stack.Pop();
                int ia = (int)(de >> 32), ib = (int)(de & 0xffffffff);
                if (fixedEdges.Contains(Key(ia, ib))) continue;
                if (!edgeOwner.TryGetValue(Directed(ia, ib), out var t1) || !edgeOwner.TryGetValue(Directed(ib, ia), out var t2)) continue;
                int ic = tris[3 * t1.tri + (t1.k + 2) % 3]; // triangle (a, b, c)
                int id = tris[3 * t2.tri + (t2.k + 2) % 3]; // triangle (b, a, d)
                if (ic == id) continue;
                Vec2d A = pts[ia], B = pts[ib], C = pts[ic], Dp = pts[id];
                // Quadrilatère a, d, b, c strictement convexe : la nouvelle diagonale c–d doit couper a–b.
                if (Orient(C, Dp, A) >= 0 || Orient(C, Dp, B) <= 0) continue; // A à droite de c→d, B à gauche
                if (InCircle(A, B, C, Dp) <= tol) continue; // déjà Delaunay (ou cocyclique : on ne boucle pas)

                foreach (var t in new[] { t1.tri, t2.tri })
                    for (int k = 0; k < 3; k++) edgeOwner.Remove(Directed(tris[3 * t + k], tris[3 * t + (k + 1) % 3]));
                // Nouveaux triangles (a, d, c) et (d, b, c), sens trigo conservé.
                tris[3 * t1.tri] = ia; tris[3 * t1.tri + 1] = id; tris[3 * t1.tri + 2] = ic;
                tris[3 * t2.tri] = id; tris[3 * t2.tri + 1] = ib; tris[3 * t2.tri + 2] = ic;
                Register(t1.tri); Register(t2.tri);
                stack.Push(Directed(ia, id)); stack.Push(Directed(id, ib)); stack.Push(Directed(ib, ic)); stack.Push(Directed(ic, ia));
            }
        }

        static long Key(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
        static long Directed(int a, int b) => ((long)a << 32) | (uint)b;
        static double Orient(Vec2d a, Vec2d b, Vec2d c) => (b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y);

        /// <summary>&gt; 0 si d est dans le cercle circonscrit du triangle trigo (a, b, c).</summary>
        static double InCircle(Vec2d a, Vec2d b, Vec2d c, Vec2d d)
        {
            double ax = a.x - d.x, ay = a.y - d.y, bx = b.x - d.x, by = b.y - d.y, cx = c.x - d.x, cy = c.y - d.y;
            return (ax * ax + ay * ay) * (bx * cy - cx * by) - (bx * bx + by * by) * (ax * cy - cx * ay) + (cx * cx + cy * cy) * (ax * by - bx * ay);
        }

        /// <summary>Polygone quelconque (même croisé) → contours simples en sens trigo (règle pair/impair).
        /// Les trous éventuels sont ignorés : un contour = un volume plein.</summary>
        public static List<List<Vec2d>> SimpleOutlines(IReadOnlyList<Vec2d> poly)
        {
            var segs = new List<Seg2>(poly.Count);
            for (int i = 0; i < poly.Count; i++) segs.Add(new Seg2(poly[i], poly[(i + 1) % poly.Count], 0));
            var loops = Loops(segs, 1, ins => ins[0]);
            loops.RemoveAll(l => SignedArea(l) <= 0);
            return loops;
        }

        /// <summary>Vrai si deux arêtes non voisines du polygone se coupent.</summary>
        public static bool SelfIntersects(IReadOnlyList<Vec2d> poly)
        {
            int m = poly.Count;
            for (int i = 0; i < m; i++)
                for (int j = i + 2; j < m; j++)
                {
                    if (i == 0 && j == m - 1) continue;
                    Vec2d a = poly[i], b = poly[(i + 1) % m], c = poly[j], d = poly[(j + 1) % m];
                    double o1 = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
                    double o2 = (b.x - a.x) * (d.y - a.y) - (b.y - a.y) * (d.x - a.x);
                    double o3 = (d.x - c.x) * (a.y - c.y) - (d.y - c.y) * (a.x - c.x);
                    double o4 = (d.x - c.x) * (b.y - c.y) - (d.y - c.y) * (b.x - c.x);
                    if (o1 * o2 < 0 && o3 * o4 < 0) return true;
                }
            return false;
        }

        /// <summary>
        /// Rend franchement confondu ce qui est presque confondu, avant tout calcul : une extrémité à moins de
        /// <paramref name="tol"/> d'une autre extrémité la rejoint, puis une extrémité à moins de tol d'un autre
        /// segment est projetée dessus. Sans ça, deux arêtes séparées de ~eps (ex. une porte posée "au sol" à 1e-8
        /// près en flottants) sont regroupées à certaines étapes et pas à d'autres : résultat incohérent.
        /// </summary>
        static IReadOnlyList<Seg2> SnapNearCoincident(IReadOnlyList<Seg2> segs, double tol)
        {
            var pts = new List<Vec2d>(segs.Count * 2);
            foreach (var s in segs) { pts.Add(s.a); pts.Add(s.b); }

            // Sommet → sommet.
            for (int i = 0; i < pts.Count; i++)
                for (int j = 0; j < i; j++)
                {
                    double dx = pts[i].x - pts[j].x, dy = pts[i].y - pts[j].y;
                    if (dx * dx + dy * dy <= tol * tol) { pts[i] = pts[j]; break; }
                }

            // Sommet → segment (projection), segments pris avec leurs extrémités déjà regroupées.
            var snapped = new List<Vec2d>(pts);
            for (int i = 0; i < pts.Count; i++)
            {
                Vec2d p = pts[i];
                for (int k = 0; k < segs.Count; k++)
                {
                    if (k == i / 2) continue; // son propre segment
                    Vec2d a = pts[2 * k], b = pts[2 * k + 1];
                    double ex = b.x - a.x, ey = b.y - a.y, len2 = ex * ex + ey * ey;
                    if (len2 <= tol * tol) continue;
                    double t = ((p.x - a.x) * ex + (p.y - a.y) * ey) / len2;
                    double len = Math.Sqrt(len2);
                    if (t * len <= tol || (1 - t) * len <= tol) continue; // près d'une extrémité : déjà traité
                    var q = new Vec2d(a.x + ex * t, a.y + ey * t);
                    double dx = p.x - q.x, dy = p.y - q.y;
                    if (dx * dx + dy * dy <= tol * tol) { snapped[i] = q; break; }
                }
            }

            var result = new List<Seg2>(segs.Count);
            for (int k = 0; k < segs.Count; k++)
            {
                Vec2d a = snapped[2 * k], b = snapped[2 * k + 1];
                if (a.x == b.x && a.y == b.y) continue; // segment écrasé
                result.Add(new Seg2(a, b, segs[k].group));
            }
            return result;
        }

        static double ComputeEps(IReadOnlyList<Seg2> segs)
        {
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (var s in segs)
            {
                minX = Math.Min(minX, Math.Min(s.a.x, s.b.x)); maxX = Math.Max(maxX, Math.Max(s.a.x, s.b.x));
                minY = Math.Min(minY, Math.Min(s.a.y, s.b.y)); maxY = Math.Max(maxY, Math.Max(s.a.y, s.b.y));
            }
            double extent = Math.Max(maxX - minX, maxY - minY);
            return Math.Max(extent * 1e-8, 1e-12);
        }

        static bool TryIntersectX(in Edge e, in Edge f, out double x)
        {
            x = 0;
            if (e.x1 <= f.x0 || f.x1 <= e.x0) return false;
            double ex = e.x1 - e.x0, ey = e.y1 - e.y0, fx = f.x1 - f.x0, fy = f.y1 - f.y0;
            double d = ex * fy - ey * fx;
            if (Math.Abs(d) < 1e-300) return false;
            double qx = f.x0 - e.x0, qy = f.y0 - e.y0;
            double t = (qx * fy - qy * fx) / d;
            double u = (qx * ey - qy * ex) / d;
            if (t <= 0 || t >= 1 || u <= 0 || u >= 1) return false;
            x = e.x0 + t * ex;
            return true;
        }

        static List<double> Dedupe(List<double> sorted, double eps)
        {
            var r = new List<double>(sorted.Count);
            foreach (var v in sorted)
                if (r.Count == 0 || v > r[r.Count - 1] + eps) r.Add(v);
            return r;
        }

        static double Snap(List<double> sorted, double v)
        {
            int idx = sorted.BinarySearch(v);
            if (idx >= 0) return sorted[idx];
            idx = ~idx;
            double best = v, bestD = double.MaxValue;
            if (idx < sorted.Count && sorted[idx] - v < bestD) { best = sorted[idx]; bestD = sorted[idx] - v; }
            if (idx > 0 && v - sorted[idx - 1] < bestD) best = sorted[idx - 1];
            return best;
        }

        static bool Covers(List<(double lo, double hi)> sides, double y)
        {
            if (sides == null) return false;
            foreach (var s in sides)
                if (y > s.lo && y < s.hi) return true;
            return false;
        }

        /// <summary>Relie les segments orientés en boucles ; à un sommet partagé, virage le plus à gauche
        /// (on reste collé au plein) : les boucles peuvent se toucher, jamais se croiser.</summary>
        static List<List<Vec2d>> ChainLoops(List<(Vec2d a, Vec2d b)> segs)
        {
            var outgoing = new Dictionary<(double, double), List<int>>();
            for (int i = 0; i < segs.Count; i++)
            {
                var key = (segs[i].a.x, segs[i].a.y);
                if (!outgoing.TryGetValue(key, out var list)) outgoing[key] = list = new List<int>();
                list.Add(i);
            }

            var used = new bool[segs.Count];
            var loops = new List<List<Vec2d>>();
            for (int start = 0; start < segs.Count; start++)
            {
                if (used[start]) continue;
                var loop = new List<Vec2d>();
                Vec2d origin = segs[start].a;
                int cur = start;
                for (int guard = 0; guard <= segs.Count; guard++)
                {
                    used[cur] = true;
                    loop.Add(segs[cur].a);
                    Vec2d end = segs[cur].b;
                    double dinx = end.x - segs[cur].a.x, diny = end.y - segs[cur].a.y;
                    int next = -1;
                    double bestAngle = double.NegativeInfinity;
                    if (outgoing.TryGetValue((end.x, end.y), out var cands))
                        foreach (int c in cands)
                        {
                            // De retour au départ, le segment initial est candidat comme les autres : on ne ferme
                            // que si la règle du virage le plus à gauche le choisit (sinon boucle croisée).
                            if (used[c] && c != start) continue;
                            double dx = segs[c].b.x - segs[c].a.x, dy = segs[c].b.y - segs[c].a.y;
                            double ang = Math.Atan2(dinx * dy - diny * dx, dinx * dx + diny * dy);
                            if (ang > bestAngle) { bestAngle = ang; next = c; }
                        }
                    if (next < 0 || next == start) break;
                    cur = next;
                }
                loops.Add(loop);
            }
            return loops;
        }

        static void RemoveCollinear(List<Vec2d> loop, double eps)
        {
            bool changed = true;
            while (changed && loop.Count >= 3)
            {
                changed = false;
                for (int i = 0; i < loop.Count && loop.Count >= 3; i++)
                {
                    Vec2d p = loop[(i + loop.Count - 1) % loop.Count], q = loop[i], r = loop[(i + 1) % loop.Count];
                    double ux = q.x - p.x, uy = q.y - p.y, vx = r.x - q.x, vy = r.y - q.y;
                    double lu = Math.Sqrt(ux * ux + uy * uy), lv = Math.Sqrt(vx * vx + vy * vy);
                    bool dup = lu < eps;
                    bool straight = !dup && lv >= eps && Math.Abs(ux * vy - uy * vx) <= 1e-9 * lu * lv && ux * vx + uy * vy > 0;
                    if (dup || straight) { loop.RemoveAt(i); changed = true; i--; }
                }
            }
        }

        public static double SignedArea(List<Vec2d> loop)
        {
            double a = 0;
            for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++)
                a += (loop[j].x - loop[i].x) * (loop[j].y + loop[i].y);
            return 0.5 * a;
        }

        static Vec2d ProbeLeftOfLongestEdge(List<Vec2d> loop)
        {
            int best = 0;
            double bestLen = -1;
            for (int i = 0; i < loop.Count; i++)
            {
                Vec2d a = loop[i], b = loop[(i + 1) % loop.Count];
                double l = (b.x - a.x) * (b.x - a.x) + (b.y - a.y) * (b.y - a.y);
                if (l > bestLen) { bestLen = l; best = i; }
            }
            Vec2d p = loop[best], q = loop[(best + 1) % loop.Count];
            double dx = q.x - p.x, dy = q.y - p.y, len = Math.Sqrt(dx * dx + dy * dy);
            double off = 1e-6 * len;
            return new Vec2d(0.5 * (p.x + q.x) - dy / len * off, 0.5 * (p.y + q.y) + dx / len * off);
        }

        public static bool PointInLoop(IReadOnlyList<Vec2d> loop, Vec2d pt)
        {
            bool inside = false;
            for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++)
            {
                Vec2d a = loop[i], b = loop[j];
                if ((a.y > pt.y) != (b.y > pt.y) && pt.x < (b.x - a.x) * (pt.y - a.y) / (b.y - a.y) + a.x)
                    inside = !inside;
            }
            return inside;
        }
    }
}
