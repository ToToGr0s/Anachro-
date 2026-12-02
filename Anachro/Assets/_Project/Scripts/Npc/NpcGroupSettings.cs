using UnityEngine;

namespace Anachronism.Npc
{
    [CreateAssetMenu(menuName = "Anachronism/Npc Group Settings", fileName = "NpcGroupSettings")]
    public class NpcGroupSettings : ScriptableObject
    {
        [Header("Groupe")]
        [Tooltip("Nombre max de PNJ dans un groupe qui marche ensemble (chef compris).")]
        [SerializeField, Min(2)] private int _maxGroupSize = 4;

        [Header("Conscience des voisins")]
        [Tooltip("Distance (m) en dessous de laquelle deux PNJ qui marchent peuvent former un groupe.")]
        [SerializeField, Min(0f)] private float _awarenessRadius = 4f;
        [Tooltip("Rayon (m) autour de chaque destination : deux PNJ ne se regroupent que si leurs destinations sont aussi proches.")]
        [SerializeField, Min(0f)] private float _destinationZoneRadius = 6f;
        [Tooltip("Chance de former ou rejoindre un groupe quand les conditions sont réunies (0 = jamais, 1 = toujours).")]
        [SerializeField, Range(0f, 1f)] private float _joinChance = 0.3f;
        [Tooltip("Attente (s) avant de retenter de se regrouper après un refus.")]
        [SerializeField, Min(0f)] private float _retryDelay = 5f;

        [Header("Formation")]
        [Tooltip("Écart (m) entre les PNJ côte à côte dans un groupe qui marche.")]
        [SerializeField, Min(0.5f)] private float _formationSpacing = 1.2f;
        [Tooltip("Retard (m) sur sa place au-delà duquel un membre sprinte pour rattraper le groupe.")]
        [SerializeField, Min(0f)] private float _catchUpDistance = 1.5f;

        [Header("Arrivée")]
        [Tooltip("Chance qu'un groupe s'arrête pour discuter en cercle à l'arrivée (sinon chacun repart seul).")]
        [SerializeField, Range(0f, 1f)] private float _discussChance = 0.5f;
        [Tooltip("Durée de la discussion, tirée entre min (x) et max (y) secondes.")]
        [SerializeField] private Vector2 _discussDurationRange = new Vector2(3f, 8f);

        public int MaxGroupSize => _maxGroupSize;
        public float AwarenessRadius => _awarenessRadius;
        public float DestinationZoneRadius => _destinationZoneRadius;
        public float JoinChance => _joinChance;
        public float RetryDelay => _retryDelay;
        public float FormationSpacing => _formationSpacing;
        public float CatchUpDistance => _catchUpDistance;
        public float DiscussChance => _discussChance;
        public Vector2 DiscussDurationRange => _discussDurationRange;
    }
}
