using System;
using System.Collections.Generic;

namespace LevelTools.MeshCutting
{
    /// <summary>
    /// Triangulation de polygone avec trous par découpe d'oreilles (ear clipping).
    /// Portage C# de l'algorithme mapbox/earcut (licence ISC, © Mapbox), sans le hachage z-order :
    /// O(n²), largement suffisant pour des murs de level design.
    /// Résultat : n + 2·trous − 2 triangles, le minimum possible.
    /// </summary>
    public static class Earcut
    {
        sealed class Node
        {
            public int i;
            public double x, y;
            public Node prev, next;
            public bool steiner;
        }

        /// <param name="points">Contour extérieur puis trous, à la suite.</param>
        /// <param name="holeStarts">Indice du premier point de chaque trou dans <paramref name="points"/>.</param>
        /// <param name="triangles">Indices dans <paramref name="points"/>, par trois.</param>
        public static void Triangulate(IReadOnlyList<Vec2d> points, IReadOnlyList<int> holeStarts, List<int> triangles)
        {
            triangles.Clear();
            bool hasHoles = holeStarts != null && holeStarts.Count > 0;
            int outerLen = hasHoles ? holeStarts[0] : points.Count;
            Node outer = LinkedList(points, 0, outerLen, true);
            if (outer == null || outer.next == outer.prev) return;
            if (hasHoles) outer = EliminateHoles(points, holeStarts, outer);
            EarcutLinked(outer, triangles, 0);
        }

        static Node LinkedList(IReadOnlyList<Vec2d> pts, int start, int end, bool clockwise)
        {
            Node last = null;
            if (clockwise == (SignedArea(pts, start, end) > 0))
                for (int i = start; i < end; i++) last = InsertNode(i, pts[i], last);
            else
                for (int i = end - 1; i >= start; i--) last = InsertNode(i, pts[i], last);

            if (last != null && SamePos(last, last.next))
            {
                RemoveNode(last);
                last = last.next;
            }
            return last;
        }

        static Node FilterPoints(Node start, Node end = null)
        {
            if (start == null) return null;
            if (end == null) end = start;
            Node p = start;
            bool again;
            do
            {
                again = false;
                if (!p.steiner && (SamePos(p, p.next) || Area(p.prev, p, p.next) == 0))
                {
                    RemoveNode(p);
                    p = end = p.prev;
                    if (p == p.next) break;
                    again = true;
                }
                else p = p.next;
            } while (again || p != end);
            return end;
        }

        static void EarcutLinked(Node ear, List<int> triangles, int pass)
        {
            if (ear == null) return;
            Node stop = ear;
            while (ear.prev != ear.next)
            {
                Node prev = ear.prev, next = ear.next;
                if (IsEar(ear))
                {
                    triangles.Add(prev.i); triangles.Add(ear.i); triangles.Add(next.i);
                    RemoveNode(ear);
                    ear = next.next;
                    stop = next.next;
                    continue;
                }
                ear = next;
                if (ear == stop)
                {
                    // Plus d'oreille : on nettoie, on soigne les auto-intersections locales, puis on coupe en deux.
                    if (pass == 0) EarcutLinked(FilterPoints(ear), triangles, 1);
                    else if (pass == 1) EarcutLinked(CureLocalIntersections(FilterPoints(ear), triangles), triangles, 2);
                    else SplitEarcut(ear, triangles);
                    break;
                }
            }
        }

        static bool IsEar(Node ear)
        {
            Node a = ear.prev, b = ear, c = ear.next;
            if (Area(a, b, c) >= 0) return false; // angle rentrant

            double x0 = Math.Min(a.x, Math.Min(b.x, c.x)), y0 = Math.Min(a.y, Math.Min(b.y, c.y));
            double x1 = Math.Max(a.x, Math.Max(b.x, c.x)), y1 = Math.Max(a.y, Math.Max(b.y, c.y));
            Node p = c.next;
            while (p != a)
            {
                if (p.x >= x0 && p.x <= x1 && p.y >= y0 && p.y <= y1 &&
                    PointInTriangle(a.x, a.y, b.x, b.y, c.x, c.y, p.x, p.y) &&
                    Area(p.prev, p, p.next) >= 0) return false;
                p = p.next;
            }
            return true;
        }

        static Node CureLocalIntersections(Node start, List<int> triangles)
        {
            Node p = start;
            do
            {
                Node a = p.prev, b = p.next.next;
                if (!SamePos(a, b) && Intersects(a, p, p.next, b) && LocallyInside(a, b) && LocallyInside(b, a))
                {
                    triangles.Add(a.i); triangles.Add(p.i); triangles.Add(b.i);
                    RemoveNode(p);
                    RemoveNode(p.next);
                    p = start = b;
                }
                p = p.next;
            } while (p != start);
            return FilterPoints(p);
        }

        static void SplitEarcut(Node start, List<int> triangles)
        {
            Node a = start;
            do
            {
                Node b = a.next.next;
                while (b != a.prev)
                {
                    if (a.i != b.i && IsValidDiagonal(a, b))
                    {
                        Node c = SplitPolygon(a, b);
                        a = FilterPoints(a, a.next);
                        c = FilterPoints(c, c.next);
                        EarcutLinked(a, triangles, 0);
                        EarcutLinked(c, triangles, 0);
                        return;
                    }
                    b = b.next;
                }
                a = a.next;
            } while (a != start);
        }

        static Node EliminateHoles(IReadOnlyList<Vec2d> pts, IReadOnlyList<int> holeStarts, Node outer)
        {
            var queue = new List<Node>();
            for (int h = 0; h < holeStarts.Count; h++)
            {
                int start = holeStarts[h];
                int end = h < holeStarts.Count - 1 ? holeStarts[h + 1] : pts.Count;
                Node list = LinkedList(pts, start, end, false);
                if (list == null) continue;
                if (list == list.next) list.steiner = true;
                queue.Add(GetLeftmost(list));
            }
            queue.Sort((l, r) => l.x.CompareTo(r.x));
            foreach (Node hole in queue) outer = EliminateHole(hole, outer);
            return outer;
        }

        static Node EliminateHole(Node hole, Node outer)
        {
            Node bridge = FindHoleBridge(hole, outer);
            if (bridge == null) return outer;
            Node bridgeReverse = SplitPolygon(bridge, hole);
            FilterPoints(bridgeReverse, bridgeReverse.next);
            return FilterPoints(bridge, bridge.next);
        }

        /// <summary>Sommet du contour extérieur visible depuis le point le plus à gauche du trou.</summary>
        static Node FindHoleBridge(Node hole, Node outer)
        {
            Node p = outer, m = null;
            double hx = hole.x, hy = hole.y, qx = double.NegativeInfinity;
            do
            {
                if (hy <= p.y && hy >= p.next.y && p.next.y != p.y)
                {
                    double x = p.x + (hy - p.y) * (p.next.x - p.x) / (p.next.y - p.y);
                    if (x <= hx && x > qx)
                    {
                        qx = x;
                        m = p.x < p.next.x ? p : p.next;
                        if (x == hx) return m; // le trou touche l'arête
                    }
                }
                p = p.next;
            } while (p != outer);
            if (m == null) return null;

            Node stop = m;
            double mx = m.x, my = m.y, tanMin = double.PositiveInfinity;
            p = m;
            do
            {
                if (hx >= p.x && p.x >= mx && hx != p.x &&
                    PointInTriangle(hy < my ? hx : qx, hy, mx, my, hy < my ? qx : hx, hy, p.x, p.y))
                {
                    double tan = Math.Abs(hy - p.y) / (hx - p.x);
                    if (LocallyInside(p, hole) &&
                        (tan < tanMin || (tan == tanMin && (p.x > m.x || (p.x == m.x && SectorContainsSector(m, p))))))
                    {
                        m = p;
                        tanMin = tan;
                    }
                }
                p = p.next;
            } while (p != stop);
            return m;
        }

        static bool SectorContainsSector(Node m, Node p) =>
            Area(m.prev, m, p.prev) < 0 && Area(p.next, m, m.next) < 0;

        static Node GetLeftmost(Node start)
        {
            Node p = start, leftmost = start;
            do
            {
                if (p.x < leftmost.x || (p.x == leftmost.x && p.y < leftmost.y)) leftmost = p;
                p = p.next;
            } while (p != start);
            return leftmost;
        }

        static bool PointInTriangle(double ax, double ay, double bx, double by, double cx, double cy, double px, double py) =>
            (cx - px) * (ay - py) >= (ax - px) * (cy - py) &&
            (ax - px) * (by - py) >= (bx - px) * (ay - py) &&
            (bx - px) * (cy - py) >= (cx - px) * (by - py);

        static bool IsValidDiagonal(Node a, Node b) =>
            a.next.i != b.i && a.prev.i != b.i && !IntersectsPolygon(a, b) &&
            ((LocallyInside(a, b) && LocallyInside(b, a) && MiddleInside(a, b) &&
              (Area(a.prev, a, b.prev) != 0 || Area(a, b.prev, b) != 0)) ||
             (SamePos(a, b) && Area(a.prev, a, a.next) > 0 && Area(b.prev, b, b.next) > 0));

        static double Area(Node p, Node q, Node r) => (q.y - p.y) * (r.x - q.x) - (q.x - p.x) * (r.y - q.y);

        static bool SamePos(Node a, Node b) => a.x == b.x && a.y == b.y;

        static bool Intersects(Node p1, Node q1, Node p2, Node q2)
        {
            int o1 = Math.Sign(Area(p1, q1, p2)), o2 = Math.Sign(Area(p1, q1, q2));
            int o3 = Math.Sign(Area(p2, q2, p1)), o4 = Math.Sign(Area(p2, q2, q1));
            if (o1 != o2 && o3 != o4) return true;
            if (o1 == 0 && OnSegment(p1, p2, q1)) return true;
            if (o2 == 0 && OnSegment(p1, q2, q1)) return true;
            if (o3 == 0 && OnSegment(p2, p1, q2)) return true;
            if (o4 == 0 && OnSegment(p2, q1, q2)) return true;
            return false;
        }

        static bool OnSegment(Node p, Node q, Node r) =>
            q.x <= Math.Max(p.x, r.x) && q.x >= Math.Min(p.x, r.x) && q.y <= Math.Max(p.y, r.y) && q.y >= Math.Min(p.y, r.y);

        static bool IntersectsPolygon(Node a, Node b)
        {
            Node p = a;
            do
            {
                if (p.i != a.i && p.next.i != a.i && p.i != b.i && p.next.i != b.i && Intersects(p, p.next, a, b)) return true;
                p = p.next;
            } while (p != a);
            return false;
        }

        static bool LocallyInside(Node a, Node b) =>
            Area(a.prev, a, a.next) < 0
                ? Area(a, b, a.next) >= 0 && Area(a, a.prev, b) >= 0
                : Area(a, b, a.prev) < 0 || Area(a, a.next, b) < 0;

        static bool MiddleInside(Node a, Node b)
        {
            Node p = a;
            bool inside = false;
            double px = (a.x + b.x) / 2, py = (a.y + b.y) / 2;
            do
            {
                if ((p.y > py) != (p.next.y > py) && p.next.y != p.y &&
                    px < (p.next.x - p.x) * (py - p.y) / (p.next.y - p.y) + p.x)
                    inside = !inside;
                p = p.next;
            } while (p != a);
            return inside;
        }

        /// <summary>Relie a et b par une diagonale : coupe la boucle en deux (ou fusionne un trou au contour).</summary>
        static Node SplitPolygon(Node a, Node b)
        {
            var a2 = new Node { i = a.i, x = a.x, y = a.y };
            var b2 = new Node { i = b.i, x = b.x, y = b.y };
            Node an = a.next, bp = b.prev;
            a.next = b; b.prev = a;
            a2.next = an; an.prev = a2;
            b2.next = a2; a2.prev = b2;
            bp.next = b2; b2.prev = bp;
            return b2;
        }

        static Node InsertNode(int i, Vec2d pt, Node last)
        {
            var p = new Node { i = i, x = pt.x, y = pt.y };
            if (last == null)
            {
                p.prev = p;
                p.next = p;
            }
            else
            {
                p.next = last.next;
                p.prev = last;
                last.next.prev = p;
                last.next = p;
            }
            return p;
        }

        static void RemoveNode(Node p)
        {
            p.next.prev = p.prev;
            p.prev.next = p.next;
        }

        static double SignedArea(IReadOnlyList<Vec2d> pts, int start, int end)
        {
            double sum = 0;
            for (int i = start, j = end - 1; i < end; j = i, i++)
                sum += (pts[j].x - pts[i].x) * (pts[i].y + pts[j].y);
            return sum;
        }
    }
}
