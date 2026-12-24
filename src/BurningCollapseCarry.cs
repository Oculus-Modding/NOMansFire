using System.Collections.Generic;
using UnityEngine;

namespace NOMansFire
{
    /// <summary>
    /// Owns flame emitters that were reparented onto a collapsing building debris hierarchy (FragmentManager
    /// mainCollapser). Lets them ride the topple/fall, then extinguishes them after the estimated collapse time.
    /// </summary>
    public sealed class BurningCollapseCarry : MonoBehaviour
    {
        private readonly List<BurningFireEmitter> _emitters = new List<BurningFireEmitter>();
        private float _remaining;

        internal void Initialize(List<BurningFireEmitter> emitters, float duration)
        {
            _remaining = Mathf.Max(0.5f, duration);
            if (emitters == null)
                return;
            for (int i = 0; i < emitters.Count; i++)
            {
                if (emitters[i] != null)
                    _emitters.Add(emitters[i]);
            }
        }

        private void Update()
        {
            if (_emitters.Count == 0)
            {
                enabled = false;
                return;
            }
            _remaining -= Time.deltaTime;
            if (_remaining > 0f)
                return;
            Extinguish();
        }

        private void Extinguish()
        {
            for (int i = 0; i < _emitters.Count; i++)
            {
                if (_emitters[i] != null)
                    Destroy(_emitters[i].gameObject);
            }
            _emitters.Clear();
            enabled = false;
        }

        private void OnDestroy()
        {
            // Emitters are children of the collapsing debris root, so Unity destroys them with it.
            _emitters.Clear();
        }
    }
}
