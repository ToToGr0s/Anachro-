using UnityEngine;

namespace Anachronism.Npc
{
    [CreateAssetMenu(menuName = "Anachronism/Npc Crowd Settings", fileName = "NpcCrowdSettings")]
    public class NpcCrowdSettings : ScriptableObject
    {
        [Tooltip("Number of NPCs up to Base Players players.")]
        [SerializeField, Min(0)] private int _baseCount = 10;
        [Tooltip("Number of players covered by Base Count. Each player beyond this adds Per Extra Player NPCs.")]
        [SerializeField, Min(0)] private int _basePlayers = 2;
        [Tooltip("NPCs added for each player beyond Base Players. Example with 10 / 2 / 3: 1-2 players = 10 NPCs, 3 players = 13, 8 players = 28.")]
        [SerializeField, Min(0)] private int _perExtraPlayer = 3;

        public int GetCount(int players) => _baseCount + Mathf.Max(0, players - _basePlayers) * _perExtraPlayer;
    }
}
