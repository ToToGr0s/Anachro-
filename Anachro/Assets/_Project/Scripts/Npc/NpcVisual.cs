using System;
using UnityEngine;

namespace Anachronism.Npc
{
    [Serializable]
    public class NpcVisual
    {
        [Tooltip("Nom affiché dans la liste, pour reconnaître le visuel.")]
        [SerializeField] private string _name = "Visuel";
        [Tooltip("Modèle 3D instancié sous l'enfant « Model » du PNJ ou du joueur. Sa position, sa rotation et son échelle viennent du prefab.")]
        [SerializeField] private GameObject _modelPrefab;
        [Tooltip("Animator Controller du modèle (idle / marche / course). Vide : celui déjà présent sur le modèle est gardé.")]
        [SerializeField] private RuntimeAnimatorController _animatorController;
        [Tooltip("Nom du paramètre float de l'Animator piloté par la vitesse : 0 = arrêt, 1 = marche, 2 = course.")]
        [SerializeField] private string _speedParameter = "Speed";
        [Tooltip("Vitesse de lecture des animations (1 = normale). Sert à caler les pas sur la vitesse de déplacement.")]
        [SerializeField, Min(0f)] private float _animPlaybackSpeed = 1f;

        public string Name => _name;
        public GameObject ModelPrefab => _modelPrefab;
        public RuntimeAnimatorController AnimatorController => _animatorController;
        public string SpeedParameter => _speedParameter;
        public float AnimPlaybackSpeed => _animPlaybackSpeed;
    }
}
