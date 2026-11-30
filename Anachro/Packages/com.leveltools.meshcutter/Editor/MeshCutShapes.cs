using System.Collections.Generic;
using UnityEngine;

namespace LevelTools.MeshCutting.EditorTools
{
    /// <summary>Formes toutes faites (contours en sens trigo, dans le plan XY de la découpe).</summary>
    static class MeshCutShapes
    {
        public enum Shape { Rectangle, Porte, Arche, Ogive, Cercle, Triangle, Losange, Croix, Hexagone }
        public enum Origin { Centre, Bas }

        public static readonly string[] Labels =
            { "Rectangle", "Porte", "Arche (porte cintrée)", "Ogive (arc brisé)", "Cercle / ellipse", "Triangle", "Losange", "Croix", "Hexagone" };

        public static bool UsesSegments(Shape s) => s == Shape.Arche || s == Shape.Ogive || s == Shape.Cercle;
        public static bool UsesThickness(Shape s) => s == Shape.Croix;
        /// <summary>Les portes et arches partent du sol : origine en bas par défaut.</summary>
        public static Origin DefaultOrigin(Shape s) => s == Shape.Porte || s == Shape.Arche || s == Shape.Ogive ? Origin.Bas : Origin.Centre;

        public static List<Vector2> Make(Shape shape, float w, float h, int segments, float thickness, Origin origin)
        {
            w = Mathf.Max(w, 1e-3f);
            h = Mathf.Max(h, 1e-3f);
            segments = Mathf.Clamp(segments, 3, 128);
            float hw = w * 0.5f;
            var p = new List<Vector2>();
            switch (shape)
            {
                case Shape.Rectangle:
                case Shape.Porte:
                    p.Add(new Vector2(-hw, 0)); p.Add(new Vector2(hw, 0)); p.Add(new Vector2(hw, h)); p.Add(new Vector2(-hw, h));
                    break;

                case Shape.Arche:
                {
                    // Montants droits + demi-cercle de rayon w/2 en haut.
                    float r = hw, spring = Mathf.Max(h - r, 0f);
                    p.Add(new Vector2(-hw, 0)); p.Add(new Vector2(hw, 0));
                    for (int i = 0; i <= segments; i++)
                    {
                        float a = Mathf.PI * i / segments;
                        p.Add(new Vector2(r * Mathf.Cos(a), spring + Mathf.Min(r, h) * Mathf.Sin(a)));
                    }
                    break;
                }

                case Shape.Ogive:
                {
                    // Arc brisé équilatéral : chaque arc a pour rayon la largeur, centré sur la naissance opposée.
                    float rise = w * Mathf.Sqrt(3f) * 0.5f, spring = Mathf.Max(h - rise, 0f), k = Mathf.Min(1f, h / rise);
                    int half = Mathf.Max(2, segments / 2);
                    p.Add(new Vector2(-hw, 0)); p.Add(new Vector2(hw, 0));
                    for (int i = 0; i <= half; i++) // côté droit : centre (−w/2, naissance), angle 0 → 60°
                    {
                        float a = Mathf.PI / 3f * i / half;
                        p.Add(new Vector2(-hw + w * Mathf.Cos(a), spring + w * Mathf.Sin(a) * k));
                    }
                    for (int i = half - 1; i >= 0; i--) // côté gauche, symétrique
                    {
                        float a = Mathf.PI / 3f * i / half;
                        p.Add(new Vector2(hw - w * Mathf.Cos(a), spring + w * Mathf.Sin(a) * k));
                    }
                    break;
                }

                case Shape.Cercle:
                    for (int i = 0; i < segments; i++)
                    {
                        float a = 2f * Mathf.PI * i / segments - Mathf.PI * 0.5f;
                        p.Add(new Vector2(hw * Mathf.Cos(a), h * 0.5f + h * 0.5f * Mathf.Sin(a)));
                    }
                    break;

                case Shape.Hexagone:
                    for (int i = 0; i < 6; i++)
                    {
                        float a = Mathf.PI / 3f * i;
                        p.Add(new Vector2(hw * Mathf.Cos(a), h * 0.5f + h * 0.5f * Mathf.Sin(a)));
                    }
                    break;

                case Shape.Triangle:
                    p.Add(new Vector2(-hw, 0)); p.Add(new Vector2(hw, 0)); p.Add(new Vector2(0, h));
                    break;

                case Shape.Losange:
                    p.Add(new Vector2(0, 0)); p.Add(new Vector2(hw, h * 0.5f)); p.Add(new Vector2(0, h)); p.Add(new Vector2(-hw, h * 0.5f));
                    break;

                case Shape.Croix:
                {
                    float t = Mathf.Clamp(thickness, 1e-3f, Mathf.Min(w, h)) * 0.5f, cy = h * 0.5f;
                    p.Add(new Vector2(-t, 0)); p.Add(new Vector2(t, 0)); p.Add(new Vector2(t, cy - t)); p.Add(new Vector2(hw, cy - t));
                    p.Add(new Vector2(hw, cy + t)); p.Add(new Vector2(t, cy + t)); p.Add(new Vector2(t, h)); p.Add(new Vector2(-t, h));
                    p.Add(new Vector2(-t, cy + t)); p.Add(new Vector2(-hw, cy + t)); p.Add(new Vector2(-hw, cy - t)); p.Add(new Vector2(-t, cy - t));
                    break;
                }
            }
            if (origin == Origin.Centre)
                for (int i = 0; i < p.Count; i++) p[i] -= new Vector2(0, h * 0.5f);
            return p;
        }

        public static Vector2 Centroid(List<Vector2> pts)
        {
            // Centre de gravité de la surface (repli : moyenne des points si l'aire est nulle).
            double a = 0, cx = 0, cy = 0;
            for (int i = 0, j = pts.Count - 1; i < pts.Count; j = i++)
            {
                double c = (double)pts[j].x * pts[i].y - (double)pts[i].x * pts[j].y;
                a += c; cx += (pts[j].x + pts[i].x) * c; cy += (pts[j].y + pts[i].y) * c;
            }
            if (System.Math.Abs(a) < 1e-12)
            {
                Vector2 m = Vector2.zero;
                foreach (var q in pts) m += q;
                return pts.Count > 0 ? m / pts.Count : m;
            }
            return new Vector2((float)(cx / (3 * a)), (float)(cy / (3 * a)));
        }
    }
}
