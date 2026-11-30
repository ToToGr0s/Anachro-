using System.Collections.Generic;
using UnityEngine;

namespace LevelTools.MeshCutting
{
    /// <summary>
    /// Volume de découpe : polygone libre dans le plan XY local, extrudé vers +Z (l'avant de l'objet).
    /// Placé en enfant d'un objet <see cref="MeshCutTarget"/>. Tout ce qui est devant le plan (côté −Z)
    /// est aussi retiré, pour que la découpe parte toujours de la surface.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MeshCutVolume : MonoBehaviour
    {
        public List<Vector2> points = new List<Vector2>
        {
            new Vector2(-0.5f, -0.5f), new Vector2(0.5f, -0.5f), new Vector2(0.5f, 0.5f), new Vector2(-0.5f, 0.5f)
        };

        // Ancien réglage (découpe traversante), gardé pour relire les scènes : converti en profondeur au chargement.
        [HideInInspector] public bool throughAll;

        [Tooltip("Profondeur de la découpe depuis le plan du volume, vers l'avant (+Z).")]
        [Min(0f)] public float depth = 0.25f;

        [Tooltip("Le fond (à la profondeur) a ses propres points : ouverture évasée / biseautée.")]
        public bool taper;

        [Tooltip("Points du fond, même nombre et même ordre que les points de l'avant.")]
        public List<Vector2> backPoints = new List<Vector2>();

        /// <summary>Points du fond effectivement utilisés (ceux de l'avant si pas d'évasement valide).</summary>
        public List<Vector2> EffectiveBack => taper && backPoints != null && backPoints.Count == points.Count ? backPoints : points;

        /// <summary>Remet le fond au même nombre de points que l'avant (après ajout/suppression d'un point).</summary>
        public void SyncBackCount()
        {
            if (backPoints == null) backPoints = new List<Vector2>();
            while (backPoints.Count > points.Count) backPoints.RemoveAt(backPoints.Count - 1);
            while (backPoints.Count < points.Count) backPoints.Add(points[backPoints.Count]);
        }

        public MeshCutTarget Target => GetComponentInParent<MeshCutTarget>();

        void OnEnable() { } // case à cocher : décocher = annuler la découpe sans la supprimer

        void OnDrawGizmos()
        {
            if (points == null || points.Count < 2) return;
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = new Color(1f, 0.45f, 0.15f, enabled ? 0.6f : 0.2f);
            for (int i = 0; i < points.Count; i++)
                Gizmos.DrawLine(points[i], points[(i + 1) % points.Count]);
            if (!taper) return;
            var back = EffectiveBack;
            for (int i = 0; i < back.Count; i++)
            {
                Gizmos.DrawLine(new Vector3(back[i].x, back[i].y, depth), new Vector3(back[(i + 1) % back.Count].x, back[(i + 1) % back.Count].y, depth));
                Gizmos.DrawLine(points[i], new Vector3(back[i].x, back[i].y, depth));
            }
        }
    }
}
