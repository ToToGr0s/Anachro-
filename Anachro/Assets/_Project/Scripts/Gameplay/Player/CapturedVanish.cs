using System.Collections;
using System.Collections.Generic;
using Anachronism.Network;
using UnityEngine;

namespace Anachronism.Gameplay
{
    // Fugitif capturé : il disparaît pour tout le monde peu après la capture (le temps de voir la stase), et sa capsule
    // ne bloque plus personne. Libéré (fin de partie, Rejouer) : il réapparaît.
    public class CapturedVanish : MonoBehaviour
    {
        [SerializeField] private PlayerNetworkSetup _setup;
        [SerializeField] private GameplayTuning _tuning;
        [SerializeField] private CapsuleCollider _capsule;

        // Seulement ceux qu'on a éteints : un rendu déjà caché (trait du tir, fantôme de pose) doit le rester après la libération.
        private readonly List<Renderer> _hiddenRenderers = new List<Renderer>();
        private Coroutine _vanish;

        private void Awake()
        {
            if (_setup == null || _tuning == null || _capsule == null)
            {
                Debug.LogError("CapturedVanish : setup, réglages ou capsule manquant.", this);
                enabled = false;
            }
        }

        private void OnEnable()
        {
            if (_setup != null)
                _setup.CapturedChanged += OnCapturedChanged;
        }

        private void OnDisable()
        {
            if (_setup != null)
                _setup.CapturedChanged -= OnCapturedChanged;
            Show();
        }

        private void OnCapturedChanged(bool isCaptured)
        {
            if (isCaptured)
            {
                if (_vanish == null)
                    _vanish = StartCoroutine(VanishAfterDelay());
            }
            else
            {
                Show();
            }
        }

        // Effet purement visuel, calculé sur chaque machine (règle réseau 4) : la capture elle-même vient de l'hôte.
        private IEnumerator VanishAfterDelay()
        {
            yield return new WaitForSeconds(_tuning.CapturedVanishDelay);
            // Lu au moment de cacher, pas dans Awake : le modèle (skin) peut avoir changé depuis le spawn.
            foreach (Renderer shown in GetComponentsInChildren<Renderer>())
            {
                if (!shown.enabled)
                    continue;
                shown.enabled = false;
                _hiddenRenderers.Add(shown);
            }
            _capsule.enabled = false;
            _vanish = null;
        }

        private void Show()
        {
            if (_vanish != null)
            {
                StopCoroutine(_vanish);
                _vanish = null;
            }

            foreach (Renderer hidden in _hiddenRenderers)
            {
                if (hidden != null)
                    hidden.enabled = true;
            }
            _hiddenRenderers.Clear();

            if (_capsule != null)
                _capsule.enabled = true;
        }
    }
}
