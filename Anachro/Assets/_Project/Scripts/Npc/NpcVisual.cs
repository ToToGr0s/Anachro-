using System;
using UnityEngine;

namespace Anachronism.Npc
{
    [Serializable]
    public class NpcVisual
    {
        [Tooltip("Name shown in the list, to recognise the visual.")]
        [SerializeField] private string _name = "Visual";
        [Tooltip("3D model instantiated under the 'Model' child of the NPC or player. Its position, rotation and scale come from the prefab.")]
        [SerializeField] private GameObject _modelPrefab;
        [Tooltip("Animator Controller of the model (idle / walk / run). Empty: the one already on the model is kept.")]
        [SerializeField] private RuntimeAnimatorController _animatorController;
        [Tooltip("Name of the Animator float parameter driven by speed: 0 = idle, 1 = walk, 2 = run.")]
        [SerializeField] private string _speedParameter = "Speed";
        [Tooltip("Animation playback speed (1 = normal). Used to match the steps to the movement speed.")]
        [SerializeField, Min(0f)] private float _animPlaybackSpeed = 1f;

        public string Name => _name;
        public GameObject ModelPrefab => _modelPrefab;
        public RuntimeAnimatorController AnimatorController => _animatorController;
        public string SpeedParameter => _speedParameter;
        public float AnimPlaybackSpeed => _animPlaybackSpeed;
    }
}
