using UnityEngine;

namespace Anachronism.Npc
{
    [CreateAssetMenu(menuName = "Anachronism/Npc Crowd Settings", fileName = "NpcCrowdSettings")]
    public class NpcCrowdSettings : ScriptableObject
    {
        [Tooltip("Number of NPCs up to Base Players players.")]
        [SerializeField, Min(0)] private int _baseCount = 23;
        [Tooltip("Number of players covered by Base Count. Each player beyond this adds Per Extra Player NPCs.")]
        [SerializeField, Min(0)] private int _basePlayers = 2;
        [Tooltip("NPCs added for each player beyond Base Players. Example with 23 / 2 / 3: 1-2 players = 23 NPCs, 3 players = 26, 8 players = 41.")]
        [SerializeField, Min(0)] private int _perExtraPlayer = 3;
        [Tooltip("Hard cap on the number of NPCs, whatever the number of players: every NPC is a network object.")]
        [SerializeField, Min(0)] private int _maxCount = 50;

        [Header("Spawn")]
        [Tooltip("NPCs added once the match starts appear at least this far (m) from every player, so nobody sees them pop in.")]
        [SerializeField, Min(0f)] private float _minDistanceFromPlayers = 15f;

        public float MinDistanceFromPlayers => _minDistanceFromPlayers;

        public int GetCount(int players) =>
            Mathf.Min(_maxCount, _baseCount + Mathf.Max(0, players - _basePlayers) * _perExtraPlayer);
    }
}
