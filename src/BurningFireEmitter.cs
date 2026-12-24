using UnityEngine;

namespace NOMansFire
{
    /// <summary>
    /// Owns one visual fire instance (looping stock fire prefab clone without DamageParticles).
    /// Flickers fire lights and optionally stops/destroys timed wreck fires.
    /// </summary>
    public sealed class BurningFireEmitter : MonoBehaviour
    {
        private Light[] _lights;
        private float[] _baseIntensity;
        private float[] _lightSeeds;
        private ParticleSystem[] _particleSystems;
        private ParticleSystemRenderer[] _renderers;
        private bool _lodActive = true;
        private float _seed;

        private float _remainingLife = -1f;
        private bool _countdownActive;
        private bool _stoppedEmitting;
        private float _cleanupAt = -1f;

        public bool IsTimed { get { return _countdownActive || _stoppedEmitting; } }

        public void Initialize(float scale, float durationSeconds)
        {
            _seed = Random.value * 100f;
            _lights = GetComponentsInChildren<Light>(true);
            _baseIntensity = new float[_lights.Length];
            _lightSeeds = new float[_lights.Length];
            float clampedScale = Mathf.Max(0.05f, scale);
            float intensityScale = Mathf.Lerp(1f, clampedScale, 0.6f);
            for (int i = 0; i < _lights.Length; i++)
            {
                var light = _lights[i];
                if (light == null) continue;
                _lightSeeds[i] = _seed + i * 17.31f;
                _baseIntensity[i] = light.intensity * intensityScale;
                light.range = light.range * clampedScale;
                light.intensity = _baseIntensity[i];
            }
            _particleSystems = GetComponentsInChildren<ParticleSystem>(true);
            _countdownActive = durationSeconds > 0f;
            _remainingLife = _countdownActive ? durationSeconds : -1f;
            // Lightless persistent emitters (wall flames, smoke columns) need no per-frame work.
            if (_lights.Length == 0 && !_countdownActive)
                enabled = false;
        }

        /// <summary>
        /// LOD visibility without deactivating the GameObject: pauses particle simulation and hides renderers,
        /// then resumes them without re-running prewarm.
        /// </summary>
        public void SetLodActive(bool active)
        {
            if (_lodActive == active)
                return;
            _lodActive = active;
            if (_particleSystems == null)
                _particleSystems = GetComponentsInChildren<ParticleSystem>(true);
            if (_renderers == null)
                _renderers = GetComponentsInChildren<ParticleSystemRenderer>(true);
            if (!active)
            {
                for (int i = 0; i < _particleSystems.Length; i++)
                {
                    var ps = _particleSystems[i];
                    if (ps != null && ps.isPlaying)
                        ps.Pause(true);
                }
                for (int i = 0; i < _renderers.Length; i++)
                {
                    if (_renderers[i] != null)
                        _renderers[i].enabled = false;
                }
            }
            else
            {
                for (int i = 0; i < _renderers.Length; i++)
                {
                    if (_renderers[i] != null)
                        _renderers[i].enabled = true;
                }
                for (int i = 0; i < _particleSystems.Length; i++)
                {
                    var ps = _particleSystems[i];
                    if (ps != null)
                        ps.Play(true);
                }
            }
        }

        private void Update()
        {
            float now = Time.timeSinceLevelLoad;
            float lifeFactor = 1f;
            if (_countdownActive)
            {
                _remainingLife -= Time.deltaTime;
                if (_remainingLife <= 0f)
                {
                    _remainingLife = 0f;
                    StopEmitting();
                }
                else
                {
                    lifeFactor = Mathf.Clamp01(_remainingLife / 2f);
                }
            }

            if (_stoppedEmitting)
            {
                if (now >= _cleanupAt)
                    Destroy(gameObject);
                return;
            }

            if (_lights == null)
                return;
            for (int i = 0; i < _lights.Length; i++)
            {
                var light = _lights[i];
                if (light == null) continue;
                float n = Mathf.PerlinNoise(_lightSeeds[i] + now * 3.1f, _seed * 0.013f);
                float flicker = Mathf.Lerp(0.72f, 1.18f, n);
                light.intensity = _baseIntensity[i] * flicker * lifeFactor;
            }
        }

        private void StopEmitting()
        {
            if (_stoppedEmitting)
                return;
            _stoppedEmitting = true;
            if (_particleSystems == null)
                _particleSystems = GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < _particleSystems.Length; i++)
            {
                var ps = _particleSystems[i];
                if (ps != null)
                    ps.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            }
            for (int i = 0; i < _lights.Length; i++)
            {
                if (_lights[i] != null)
                    _lights[i].enabled = false;
            }
            _cleanupAt = Time.timeSinceLevelLoad + 40f;
        }
    }
}
