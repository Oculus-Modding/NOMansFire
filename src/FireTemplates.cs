using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace NOMansFire
{
    internal enum SmokeLevel
    {
        Light = 0,
        Tall = 1,
        Heavy = 2
    }

    internal enum HeightTier
    {
        Low = 0,
        Mid = 1,
        High = 2
    }

    /// <summary>
    /// Harvests stock fire prefabs from Encyclopedia unit damage effects and builds inactive, looping,
    /// visual-only templates (DamageParticles stripped) for building fires. Also derives interior
    /// core-fire, wall-side flame-sheet, wall-flame, and tall smoke-column templates for city-building fire stages.
    /// </summary>
    public static class FireTemplates
    {
        private static readonly Dictionary<FireSize, GameObject> Templates = new Dictionary<FireSize, GameObject>();
        private static readonly Dictionary<FireSize, GameObject> FullFireTemplates = new Dictionary<FireSize, GameObject>();
        private static readonly Dictionary<int, GameObject> SmokeTemplates = new Dictionary<int, GameObject>();
        private static readonly Dictionary<FireSize, GameObject> RoofFireTemplates = new Dictionary<FireSize, GameObject>();
        private static Material[] _smokeMaterials;
        private static Texture2D[] _smokeTextures;
        private static Material _emberMaterial;
        private const int SmokePuffCount = 4;
        private const int WallFireVariantCount = 5;
        private const int CoreFireVariantCount = 3;
        private const int RoofFirebedVariantCount = 3;
        private const int SmokeVariantCount = 3;

        private static GameObject _templatesRoot;
        private static GameObject _wallFlamesTemplate;
        private static readonly GameObject[] _wallFireTemplates = new GameObject[WallFireVariantCount];
        private static readonly GameObject[] _coreFireTemplates = new GameObject[CoreFireVariantCount];
        private static readonly GameObject[] _roofFirebedTemplates = new GameObject[RoofFirebedVariantCount];
        private static GameObject _embersTemplate;
        private static string _coreFireSource = "none";
        private static string _embersSource = "none";
        private static bool _harvested;
        private static bool _harvestErrorLogged;
        private static bool _derivedErrorLogged;
        private static float _nextAttemptTime;

        public static bool IsHarvested { get { return _harvested && Templates.Count > 0; } }

        public static bool EnsureHarvested()
        {
            if (_harvested && Templates.Count > 0)
                return true;
            if (Time.unscaledTime < _nextAttemptTime)
                return false;

            _nextAttemptTime = Time.unscaledTime + 2f;

            try
            {
                var encyclopedia = Encyclopedia.i;
                if (encyclopedia == null)
                    return false;

                var found = new Dictionary<FireSize, GameObject>();
                GameObject storageTankFire = null;
                GameObject storageTankExplosion = null;
                if (Encyclopedia.Lookup != null && Encyclopedia.Lookup.Values != null)
                {
                    foreach (var definition in Encyclopedia.Lookup.Values)
                    {
                        try
                        {
                            if (definition == null || definition.unitPrefab == null)
                                continue;
                            var parts = definition.unitPrefab.GetComponentsInChildren<UnitPart>(true);
                            for (int p = 0; p < parts.Length; p++)
                            {
                                var part = parts[p];
                                if (part == null) continue;
                                var effects = part.GetDamageEffects();
                                if (effects == null) continue;
                                for (int i = 0; i < effects.Count; i++)
                                {
                                    var effect = effects[i];
                                    if (effect == null || effect.prefab == null) continue;
                                    string prefabName = effect.prefab.name;
                                    string lowerName = string.IsNullOrEmpty(prefabName) ? string.Empty : prefabName.ToLowerInvariant();
                                    if (lowerName.Contains("storagetankexplosion"))
                                    {
                                        if (storageTankExplosion == null)
                                            storageTankExplosion = effect.prefab;
                                        continue;
                                    }
                                    if (lowerName == "fire_storagetank" || lowerName == "fire_storagetank_placeholder")
                                    {
                                        if (storageTankFire == null)
                                            storageTankFire = effect.prefab;
                                        continue;
                                    }
                                    FireSize size;
                                    if (!TryParseSize(prefabName, out size)) continue;
                                    if (!found.ContainsKey(size))
                                        found[size] = effect.prefab;
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            if (NOMansFirePlugin.ModConfig != null && NOMansFirePlugin.ModConfig.DebugLogging.Value)
                                NOMansFirePlugin.Log.LogWarning("NO Mans Fire: skipped definition while harvesting fires: " + ex.Message);
                        }
                    }
                }

                if (found.Count == 0)
                {
                    LogHarvestErrorOnce("NO Mans Fire: no stock fire prefabs found in Encyclopedia damage effects yet; fire visuals will retry.");
                    return false;
                }

                if (_templatesRoot == null)
                {
                    _templatesRoot = new GameObject("NOMansFire_FireTemplates");
                    UnityEngine.Object.DontDestroyOnLoad(_templatesRoot);
                    _templatesRoot.SetActive(false);
                }

                Templates.Clear();
                FullFireTemplates.Clear();
                SmokeTemplates.Clear();
                RoofFireTemplates.Clear();
                _wallFlamesTemplate = null;
                for (int i = 0; i < _wallFireTemplates.Length; i++)
                    _wallFireTemplates[i] = null;
                for (int i = 0; i < _coreFireTemplates.Length; i++)
                    _coreFireTemplates[i] = null;
                for (int i = 0; i < _roofFirebedTemplates.Length; i++)
                    _roofFirebedTemplates[i] = null;
                _embersTemplate = null;
                _coreFireSource = "none";
                _embersSource = "none";
                foreach (var pair in found)
                {
                    try
                    {
                        var template = BuildTemplate(pair.Value);
                        if (template != null)
                            Templates[pair.Key] = template;
                    }
                    catch (Exception ex)
                    {
                        NOMansFirePlugin.Log.LogWarning("NO Mans Fire: failed to build fire template from " + pair.Value.name + ": " + ex.Message);
                    }
                }

                if (Templates.Count == 0)
                {
                    LogHarvestErrorOnce("NO Mans Fire: no usable fire templates could be built; fire visuals will retry.");
                    CleanupRoot();
                    return false;
                }

                BuildDerivedTemplates(storageTankFire, storageTankExplosion);
                _harvested = true;
                if (NOMansFirePlugin.ModConfig != null && NOMansFirePlugin.ModConfig.DebugLogging.Value)
                {
                    var names = new List<string>();
                    foreach (var pair in Templates)
                        names.Add(pair.Key + "=" + pair.Value.name);
                    int wallFireVariants = 0;
                    for (int i = 0; i < _wallFireTemplates.Length; i++)
                        if (_wallFireTemplates[i] != null) wallFireVariants++;
                    int coreVariants = 0;
                    for (int i = 0; i < _coreFireTemplates.Length; i++)
                        if (_coreFireTemplates[i] != null) coreVariants++;
                    int roofFirebedVariants = 0;
                    for (int i = 0; i < _roofFirebedTemplates.Length; i++)
                        if (_roofFirebedTemplates[i] != null) roofFirebedVariants++;
                    NOMansFirePlugin.Log.LogInfo("NO Mans Fire: harvested fire templates: " + string.Join(", ", names.ToArray()) +
                                                       "; derived wall=" + (_wallFlamesTemplate != null) +
                                                       ", wallFireVariants=" + wallFireVariants + "/" + WallFireVariantCount +
                                                       ", coreVariants=" + coreVariants + "/" + CoreFireVariantCount + "(" + _coreFireSource + ")" +
                                                       ", roofFirebedVariants=" + roofFirebedVariants + "/" + RoofFirebedVariantCount +
                                                       ", embers=" + (_embersTemplate != null ? _embersSource : "none") +
                                                       ", storageTankSource=" + (storageTankFire != null) +
                                                       ", smoke=" + SmokeTemplates.Count + "(" + SmokeVariantCount + " variants/level-tier)");
                }
                return true;
            }
            catch (Exception ex)
            {
                LogHarvestErrorOnce("NO Mans Fire: fire template harvest failed; will retry: " + ex);
                CleanupRoot();
                return false;
            }
        }

        private static void LogHarvestErrorOnce(string message)
        {
            if (_harvestErrorLogged)
                return;
            _harvestErrorLogged = true;
            if (NOMansFirePlugin.Log != null)
                NOMansFirePlugin.Log.LogWarning(message);
        }

        private static void LogDerivedErrorOnce(string message)
        {
            if (_derivedErrorLogged)
                return;
            _derivedErrorLogged = true;
            if (NOMansFirePlugin.Log != null)
                NOMansFirePlugin.Log.LogWarning(message);
        }

        private static void CleanupRoot()
        {
            Templates.Clear();
            FullFireTemplates.Clear();
            SmokeTemplates.Clear();
            RoofFireTemplates.Clear();
            if (_smokeMaterials != null)
            {
                for (int i = 0; i < _smokeMaterials.Length; i++)
                    if (_smokeMaterials[i] != null) UnityEngine.Object.DestroyImmediate(_smokeMaterials[i]);
                _smokeMaterials = null;
            }
            if (_smokeTextures != null)
            {
                for (int i = 0; i < _smokeTextures.Length; i++)
                    if (_smokeTextures[i] != null) UnityEngine.Object.DestroyImmediate(_smokeTextures[i]);
                _smokeTextures = null;
            }
            if (_emberMaterial != null)
            {
                UnityEngine.Object.DestroyImmediate(_emberMaterial);
                _emberMaterial = null;
            }
            _wallFlamesTemplate = null;
            for (int i = 0; i < _wallFireTemplates.Length; i++)
                _wallFireTemplates[i] = null;
            for (int i = 0; i < _coreFireTemplates.Length; i++)
                _coreFireTemplates[i] = null;
            for (int i = 0; i < _roofFirebedTemplates.Length; i++)
                _roofFirebedTemplates[i] = null;
            _embersTemplate = null;
            _coreFireSource = "none";
            _embersSource = "none";
            _harvested = false;
            if (_templatesRoot != null)
            {
                UnityEngine.Object.Destroy(_templatesRoot);
                _templatesRoot = null;
            }
        }

        /// <summary>Releases template objects when the plugin is unloaded.</summary>
        public static void Cleanup()
        {
            CleanupRoot();
            _nextAttemptTime = 0f;
        }

        private static bool TryParseSize(string prefabName, out FireSize size)
        {
            if (string.IsNullOrEmpty(prefabName))
            {
                size = FireSize.Small;
                return false;
            }
            string n = prefabName.ToLowerInvariant();
            if (n == "fire_tiny" || n == "fire_tiny_placeholder") { size = FireSize.Tiny; return true; }
            if (n == "fire_small" || n == "fire_small_placeholder") { size = FireSize.Small; return true; }
            if (n == "fire_uppermed" || n == "fire_uppermed_placeholder") { size = FireSize.UpperMedium; return true; }
            if (n == "fire_med" || n == "fire_med_placeholder") { size = FireSize.Medium; return true; }
            if (n == "fire_large" || n == "fire_large_placeholder") { size = FireSize.Large; return true; }
            size = FireSize.Small;
            return false;
        }

        private static GameObject BuildTemplate(GameObject sourcePrefab)
        {
            if (_templatesRoot == null)
                return null;

            GameObject clone = null;
            try
            {
                // Parent is inactive, so DamageParticles.Awake has not run yet and can be stripped cleanly.
                clone = UnityEngine.Object.Instantiate(sourcePrefab, _templatesRoot.transform, false);
                clone.name = sourcePrefab.name + "_Visual";

                var particles = clone.GetComponentsInChildren<DamageParticles>(true);
                for (int i = 0; i < particles.Length; i++)
                {
                    if (particles[i] != null)
                        UnityEngine.Object.DestroyImmediate(particles[i]);
                }

                var systems = clone.GetComponentsInChildren<ParticleSystem>(true);
                for (int i = 0; i < systems.Length; i++)
                {
                    var ps = systems[i];
                    if (ps == null) continue;
                    var main = ps.main;
                    main.loop = true;
                    main.prewarm = true;
                    main.duration = 12f;
                    main.playOnAwake = true;
                    main.startDelay = new ParticleSystem.MinMaxCurve(0f);
                    main.simulationSpace = ParticleSystemSimulationSpace.Local;
                    main.scalingMode = ParticleSystemScalingMode.Hierarchy;
                    main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
                    main.stopAction = ParticleSystemStopAction.None;
                }
                return clone;
            }
            catch
            {
                if (clone != null)
                    UnityEngine.Object.DestroyImmediate(clone);
                throw;
            }
        }

        // -----------------------------------------------------------------
        // Derived templates for city-building stages
        // -----------------------------------------------------------------

        private static void BuildDerivedTemplates(GameObject storageTankFire, GameObject storageTankExplosion)
        {
            if (_templatesRoot == null)
                return;

            try
            {
                var wall = BuildFlameOnlyTemplate(FireSize.Medium, "NOMansFire_WallFlames", false, 0f) ??
                           BuildFlameOnlyTemplate(FireSize.Small, "NOMansFire_WallFlames", false, 0f) ??
                           BuildFlameOnlyTemplate(FireSize.Large, "NOMansFire_WallFlames", false, 0f);
                if (wall != null)
                    _wallFlamesTemplate = wall;
            }
            catch (Exception ex)
            {
                LogDerivedErrorOnce("NO Mans Fire: failed to build wall-flames template: " + ex.Message);
            }

            for (int i = 0; i < WallFireVariantCount; i++)
            {
                try
                {
                    var wallFire = BuildWallFireTemplate(i, storageTankFire);
                    if (wallFire != null)
                        _wallFireTemplates[i] = wallFire;
                }
                catch (Exception ex)
                {
                    LogDerivedErrorOnce("NO Mans Fire: failed to build wall-fire sheet variant " + i + ": " + ex.Message);
                }
            }

            for (int i = 0; i < CoreFireVariantCount; i++)
            {
                try
                {
                    var coreFire = BuildCoreFireTemplate(i, storageTankFire);
                    if (coreFire != null)
                        _coreFireTemplates[i] = coreFire;
                }
                catch (Exception ex)
                {
                    LogDerivedErrorOnce("NO Mans Fire: failed to build core-fire variant " + i + ": " + ex.Message);
                }
            }
            if (storageTankFire != null)
                _coreFireSource = "storageTank";
            else
                _coreFireSource = "stockFallback";

            for (int i = 0; i < RoofFirebedVariantCount; i++)
            {
                try
                {
                    var roofFirebed = BuildRoofFirebedTemplate(i, storageTankFire);
                    if (roofFirebed != null)
                        _roofFirebedTemplates[i] = roofFirebed;
                }
                catch (Exception ex)
                {
                    LogDerivedErrorOnce("NO Mans Fire: failed to build roof-firebed variant " + i + ": " + ex.Message);
                }
            }

            try
            {
                _embersTemplate = BuildEmberTemplate(storageTankExplosion);
            }
            catch (Exception ex)
            {
                LogDerivedErrorOnce("NO Mans Fire: failed to build ember template: " + ex.Message);
            }

            foreach (FireSize size in new[] { FireSize.Small, FireSize.Medium, FireSize.Large })
            {
                try
                {
                    // City roof fires are lightless for performance (hundreds of burning buildings would otherwise
                    // create hundreds of realtime point lights); the emissive flame material still reads clearly.
                    var roof = BuildFlameOnlyTemplate(size, "NOMansFire_RoofFire_" + size, false, 2f);
                    if (roof != null)
                        RoofFireTemplates[size] = roof;
                }
                catch (Exception ex)
                {
                    LogDerivedErrorOnce("NO Mans Fire: failed to build roof-fire template " + size + ": " + ex.Message);
                }
            }

            try
            {
                BuildSmokeAssets();
            }
            catch (Exception ex)
            {
                LogDerivedErrorOnce("NO Mans Fire: failed to build lightweight smoke assets: " + ex.Message);
            }

            foreach (var pair in Templates)
            {
                try
                {
                    var full = BuildFlameOnlyTemplate(pair.Key, "NOMansFire_FullFire_" + pair.Key, true, 12f);
                    if (full != null)
                        FullFireTemplates[pair.Key] = full;
                }
                catch (Exception ex)
                {
                    LogDerivedErrorOnce("NO Mans Fire: failed to build no-smoke full fire " + pair.Key + ": " + ex.Message);
                }
            }

            foreach (SmokeLevel level in new[] { SmokeLevel.Light, SmokeLevel.Tall, SmokeLevel.Heavy })
            {
                foreach (HeightTier tier in new[] { HeightTier.Low, HeightTier.Mid, HeightTier.High })
                {
                    for (int variant = 0; variant < SmokeVariantCount; variant++)
                    {
                        try
                        {
                            var template = BuildSmokeColumnTemplate(level, tier, variant);
                            if (template != null)
                                SmokeTemplates[SmokeKey(level, tier, variant)] = template;
                        }
                        catch (Exception ex)
                        {
                            LogDerivedErrorOnce("NO Mans Fire: failed to build " + level + "/" + tier +
                                " smoke variant " + variant + ": " + ex.Message);
                        }
                    }
                }
            }
        }

        private static int SmokeKey(SmokeLevel level, HeightTier tier, int variant)
        {
            int baseKey = ((int)level * 3 + (int)tier) * SmokeVariantCount;
            int v = ((variant % SmokeVariantCount) + SmokeVariantCount) % SmokeVariantCount;
            return baseKey + v;
        }

        private static GameObject GetStock(FireSize size)
        {
            GameObject template;
            return Templates.TryGetValue(size, out template) ? template : null;
        }

        private static GameObject PickSmokeSource()
        {
            return GetStock(FireSize.Large) ?? GetStock(FireSize.Medium) ?? GetStock(FireSize.UpperMedium) ?? GetStock(FireSize.Small) ?? GetStock(FireSize.Tiny);
        }

        private static bool IsFlameSystem(ParticleSystem ps)
        {
            string n = ps.gameObject.name.ToLowerInvariant();
            if (n.Contains("flame")) return true;
            if (n.Contains("smoke")) return false;
            var renderer = ps.GetComponent<ParticleSystemRenderer>();
            if (renderer != null)
            {
                var mats = renderer.sharedMaterials;
                for (int i = 0; i < mats.Length; i++)
                {
                    if (mats[i] == null) continue;
                    string mn = mats[i].name.ToLowerInvariant();
                    if (mn.Contains("fire")) return true;
                    if (mn.Contains("smoke")) return false;
                }
            }
            return true;
        }

        private static bool IsSmokeSystem(ParticleSystem ps)
        {
            string n = ps.gameObject.name.ToLowerInvariant();
            if (n.Contains("smoke")) return true;
            if (n.Contains("flame")) return false;
            var renderer = ps.GetComponent<ParticleSystemRenderer>();
            if (renderer != null)
            {
                var mats = renderer.sharedMaterials;
                for (int i = 0; i < mats.Length; i++)
                {
                    if (mats[i] == null) continue;
                    string mn = mats[i].name.ToLowerInvariant();
                    if (mn.Contains("smoke")) return true;
                    if (mn.Contains("fire")) return false;
                }
            }
            return false;
        }

        private static void DestroyLights(GameObject root)
        {
            var lights = root.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < lights.Length; i++)
            {
                var light = lights[i];
                if (light == null) continue;
                if (light.gameObject == root)
                    UnityEngine.Object.DestroyImmediate(light);
                else
                    UnityEngine.Object.DestroyImmediate(light.gameObject);
            }
        }

        private static GameObject BuildFlameOnlyTemplate(FireSize sourceSize, string name, bool keepLights, float prewarmSeconds)
        {
            return BuildFlameOnlyTemplateFromSource(GetStock(sourceSize), name, keepLights, prewarmSeconds);
        }

        private static GameObject BuildFlameOnlyTemplateFromSource(GameObject source, string name, bool keepLights, float prewarmSeconds)
        {
            if (source == null || _templatesRoot == null)
                return null;
            var clone = UnityEngine.Object.Instantiate(source, _templatesRoot.transform, false);
            clone.name = name;
            bool hasFlame = false;
            try
            {
                // Raw prefab sources (e.g. fire_storagetank) still carry DamageParticles; it must be removed
                // before activation or its Awake throws when we strip sibling smoke/particle systems.
                var damageParticles = clone.GetComponentsInChildren<DamageParticles>(true);
                for (int i = 0; i < damageParticles.Length; i++)
                {
                    if (damageParticles[i] != null)
                        UnityEngine.Object.DestroyImmediate(damageParticles[i]);
                }

                var systems = clone.GetComponentsInChildren<ParticleSystem>(true);
                for (int i = 0; i < systems.Length; i++)
                {
                    var ps = systems[i];
                    if (ps == null) continue;
                    if (IsFlameSystem(ps))
                    {
                        hasFlame = true;
                        var main = ps.main;
                        main.loop = true;
                        main.prewarm = prewarmSeconds > 0f;
                        main.duration = prewarmSeconds > 0f ? prewarmSeconds : 2f;
                        main.playOnAwake = true;
                        main.startDelay = new ParticleSystem.MinMaxCurve(0f);
                        main.simulationSpace = ParticleSystemSimulationSpace.Local;
                        main.scalingMode = ParticleSystemScalingMode.Hierarchy;
                        main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
                        main.stopAction = ParticleSystemStopAction.None;
                        continue;
                    }
                    if (ps.gameObject == clone)
                    {
                        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                        UnityEngine.Object.DestroyImmediate(ps);
                    }
                    else
                    {
                        UnityEngine.Object.DestroyImmediate(ps.gameObject);
                    }
                }
                if (!keepLights)
                    DestroyLights(clone);
            }
            catch
            {
                UnityEngine.Object.DestroyImmediate(clone);
                throw;
            }
            if (!hasFlame)
            {
                UnityEngine.Object.DestroyImmediate(clone);
                return null;
            }
            return clone;
        }

        private static ParticleSystem GetPrimaryFlameSystem(GameObject root)
        {
            if (root == null)
                return null;
            var systems = root.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < systems.Length; i++)
            {
                if (systems[i] != null && IsFlameSystem(systems[i]))
                    return systems[i];
            }
            return null;
        }

        private static void NormalizeFlameTransform(ParticleSystem ps)
        {
            if (ps == null)
                return;
            ps.transform.localPosition = Vector3.zero;
            ps.transform.localRotation = Quaternion.identity;
            ps.transform.localScale = Vector3.one;
        }

        private struct WallFireTuning
        {
            public string Name;
            public Vector3 BoxSize;
            public float LifeMin, LifeMax;
            public float SpeedMin, SpeedMax;
            public float SizeMin, SizeMax;
            public int MaxParticles;
            public float Rate;
            public float ForceYMin, ForceYMax;
            public float ForceZMin, ForceZMax;
            public float LimitMin, LimitMax;
            public float NoiseMin, NoiseMax;
            public float NoiseFrequency;
            public float[] SizeCurve;
        }

        private static GameObject BuildWallFireTemplate(int variant, GameObject storageTankFire)
        {
            WallFireTuning tune;
            GameObject source;
            // Variant 0: broad low sheet. Variant 1: tall licking tongues. Variant 2: rounded turbulent puffs.
            switch (variant)
            {
                case 1:
                    source = GetStock(FireSize.Large) ?? GetStock(FireSize.Medium) ?? GetStock(FireSize.Small);
                    tune = new WallFireTuning
                    {
                        Name = "NOMansFire_WallFire_Tall",
                        BoxSize = new Vector3(5.5f, 8f, 0.4f),
                        LifeMin = 1.4f, LifeMax = 2.8f,
                        SpeedMin = 1.4f, SpeedMax = 2.8f,
                        SizeMin = 2.8f, SizeMax = 5.5f,
                        MaxParticles = 50, Rate = 11f,
                        ForceYMin = 6f, ForceYMax = 9.5f,
                        ForceZMin = 0.35f, ForceZMax = 0.9f,
                        LimitMin = 9f, LimitMax = 13f,
                        NoiseMin = 0.5f, NoiseMax = 0.9f, NoiseFrequency = 0.15f,
                        SizeCurve = new[] { 0f, 0.6f, 0.25f, 0.9f, 0.7f, 1.05f, 1f, 0.75f }
                    };
                    break;
                case 2:
                    source = storageTankFire ?? GetStock(FireSize.Large) ?? GetStock(FireSize.Medium) ?? GetStock(FireSize.Small);
                    tune = new WallFireTuning
                    {
                        Name = "NOMansFire_WallFire_Turbulent",
                        BoxSize = new Vector3(7f, 5.5f, 0.8f),
                        LifeMin = 1.2f, LifeMax = 2.5f,
                        SpeedMin = 1.3f, SpeedMax = 2.6f,
                        SizeMin = 3.8f, SizeMax = 7.2f,
                        MaxParticles = 45, Rate = 10f,
                        ForceYMin = 4.8f, ForceYMax = 7.8f,
                        ForceZMin = 0.6f, ForceZMax = 1.4f,
                        LimitMin = 7.5f, LimitMax = 10.5f,
                        NoiseMin = 1.1f, NoiseMax = 1.7f, NoiseFrequency = 0.22f,
                        SizeCurve = new[] { 0f, 0.55f, 0.25f, 0.95f, 0.7f, 1.08f, 1f, 0.78f }
                    };
                    break;
                case 3:
                    source = GetStock(FireSize.Large) ?? GetStock(FireSize.Medium) ?? GetStock(FireSize.Small);
                    tune = new WallFireTuning
                    {
                        Name = "NOMansFire_WallFire_WindStreaks",
                        BoxSize = new Vector3(4.5f, 6.5f, 0.4f),
                        LifeMin = 1.3f, LifeMax = 2.6f,
                        SpeedMin = 1.8f, SpeedMax = 3.2f,
                        SizeMin = 2.6f, SizeMax = 5.2f,
                        MaxParticles = 45, Rate = 10f,
                        ForceYMin = 5.5f, ForceYMax = 8.5f,
                        ForceZMin = 1.0f, ForceZMax = 1.9f,
                        LimitMin = 9f, LimitMax = 13f,
                        NoiseMin = 0.7f, NoiseMax = 1.2f, NoiseFrequency = 0.16f,
                        SizeCurve = new[] { 0f, 0.55f, 0.25f, 0.9f, 0.7f, 1.05f, 1f, 0.8f }
                    };
                    break;
                case 4:
                    source = GetStock(FireSize.Medium) ?? GetStock(FireSize.Small) ?? GetStock(FireSize.Large);
                    tune = new WallFireTuning
                    {
                        Name = "NOMansFire_WallFire_LowCrackle",
                        BoxSize = new Vector3(6.5f, 3.2f, 0.5f),
                        LifeMin = 0.8f, LifeMax = 1.8f,
                        SpeedMin = 1.0f, SpeedMax = 1.8f,
                        SizeMin = 2.4f, SizeMax = 4.5f,
                        MaxParticles = 50, Rate = 14f,
                        ForceYMin = 3.2f, ForceYMax = 5.0f,
                        ForceZMin = 0.3f, ForceZMax = 0.7f,
                        LimitMin = 6f, LimitMax = 8.5f,
                        NoiseMin = 0.9f, NoiseMax = 1.4f, NoiseFrequency = 0.24f,
                        SizeCurve = new[] { 0f, 0.65f, 0.25f, 0.9f, 0.7f, 1.0f, 1f, 0.65f }
                    };
                    break;
                default:
                    source = GetStock(FireSize.Large) ?? GetStock(FireSize.Medium) ?? GetStock(FireSize.Small);
                    tune = new WallFireTuning
                    {
                        Name = "NOMansFire_WallFire_Wide",
                        BoxSize = new Vector3(10f, 4.5f, 0.4f),
                        LifeMin = 1.0f, LifeMax = 2.2f,
                        SpeedMin = 1.1f, SpeedMax = 2.2f,
                        SizeMin = 3.0f, SizeMax = 5.8f,
                        MaxParticles = 55, Rate = 13f,
                        ForceYMin = 4.2f, ForceYMax = 6.5f,
                        ForceZMin = 0.4f, ForceZMax = 1.0f,
                        LimitMin = 7f, LimitMax = 10f,
                        NoiseMin = 0.6f, NoiseMax = 1.1f, NoiseFrequency = 0.18f,
                        SizeCurve = new[] { 0f, 0.6f, 0.25f, 0.9f, 0.7f, 1.05f, 1f, 0.75f }
                    };
                    break;
            }
            if (source == null)
                return null;
            GameObject clone = BuildFlameOnlyTemplateFromSource(source, tune.Name, false, 2.5f);
            if (clone == null)
                return null;
            try
            {
                var ps = GetPrimaryFlameSystem(clone);
                if (ps == null)
                {
                    UnityEngine.Object.DestroyImmediate(clone);
                    return null;
                }
                NormalizeFlameTransform(ps);
                TuneWallFireSystem(ps, tune);
                return clone;
            }
            catch
            {
                UnityEngine.Object.DestroyImmediate(clone);
                throw;
            }
        }

        private static void TuneWallFireSystem(ParticleSystem ps, WallFireTuning tune)
        {
            var main = ps.main;
            main.duration = 5f;
            main.loop = true;
            main.prewarm = true;
            main.playOnAwake = true;
            main.startDelay = new ParticleSystem.MinMaxCurve(0f);
            main.startLifetime = new ParticleSystem.MinMaxCurve(tune.LifeMin, tune.LifeMax);
            main.startSpeed = new ParticleSystem.MinMaxCurve(tune.SpeedMin, tune.SpeedMax);
            main.startSize3D = false;
            main.startSize = new ParticleSystem.MinMaxCurve(tune.SizeMin, tune.SizeMax);
            main.startRotation3D = false;
            main.startRotation = new ParticleSystem.MinMaxCurve(-Mathf.PI, Mathf.PI);
            main.startColor = new ParticleSystem.MinMaxGradient(Color.white, Color.white);
            main.gravityModifier = new ParticleSystem.MinMaxCurve(0f);
            main.maxParticles = tune.MaxParticles;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
            main.stopAction = ParticleSystemStopAction.None;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = new ParticleSystem.MinMaxCurve(tune.Rate);
            emission.rateOverDistance = new ParticleSystem.MinMaxCurve(0f);
            emission.SetBursts(new ParticleSystem.Burst[0]);

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = tune.BoxSize;
            shape.position = Vector3.zero;
            shape.rotation = Vector3.zero;
            shape.randomDirectionAmount = 0f;
            shape.alignToDirection = false;

            // VelocityOverLifetime is intentionally disabled: Unity requires every curve in that module to
            // share one MinMaxCurve mode, and mixed modes were the source of the error flood in 0.3.3.
            // Outward lean is done with a Local-space force (local +Z = wall normal).
            var velocity = ps.velocityOverLifetime;
            velocity.enabled = false;

            var force = ps.forceOverLifetime;
            force.enabled = true;
            force.space = ParticleSystemSimulationSpace.Local;
            force.x = new ParticleSystem.MinMaxCurve(0f, 0f);
            force.y = new ParticleSystem.MinMaxCurve(tune.ForceYMin, tune.ForceYMax);
            force.z = new ParticleSystem.MinMaxCurve(tune.ForceZMin, tune.ForceZMax);

            var lim = ps.limitVelocityOverLifetime;
            lim.enabled = true;
            lim.separateAxes = false;
            lim.space = ParticleSystemSimulationSpace.World;
            lim.limit = new ParticleSystem.MinMaxCurve(tune.LimitMin, tune.LimitMax);
            lim.dampen = 0.8f;
            lim.drag = new ParticleSystem.MinMaxCurve(0f, 0f);
            lim.multiplyDragByParticleSize = false;
            lim.multiplyDragByParticleVelocity = false;

            var noise = ps.noise;
            noise.enabled = true;
            noise.separateAxes = false;
            noise.strength = new ParticleSystem.MinMaxCurve(tune.NoiseMin, tune.NoiseMax);
            noise.frequency = tune.NoiseFrequency;
            noise.scrollSpeed = new ParticleSystem.MinMaxCurve(0.3f);
            noise.damping = true;
            noise.octaveCount = 1;
            noise.octaveMultiplier = 0.5f;
            noise.octaveScale = 2f;
            noise.quality = ParticleSystemNoiseQuality.Medium;

            var size = ps.sizeOverLifetime;
            size.enabled = true;
            size.separateAxes = false;
            size.size = new ParticleSystem.MinMaxCurve(1f, FireTuning.Curve(tune.SizeCurve));

            var color = ps.colorOverLifetime;
            color.enabled = true;
            color.color = new ParticleSystem.MinMaxGradient(
                FireTuning.AlphaGradient(0f, 0f, 0.05f, 1f, 0.55f, 0.88f, 0.85f, 0.5f, 1f, 0f));

            var rotation = ps.rotationOverLifetime;
            rotation.enabled = true;
            rotation.separateAxes = false;
            rotation.z = new ParticleSystem.MinMaxCurve(-0.12f, 0.12f);

            var collision = ps.collision;
            collision.enabled = false;
        }

        private static ParticleSystem CloneFlameSystemFrom(GameObject source, Transform parent, string name)
        {
            if (source == null || parent == null || _templatesRoot == null)
                return null;
            // Instantiate the source under the inactive templates root (so scripts like DamageParticles do
            // not run), locate its flame system, clone only that particle system, then discard the temp copy.
            GameObject temp = null;
            try
            {
                temp = UnityEngine.Object.Instantiate(source, _templatesRoot.transform, false);
                ParticleSystem flame = null;
                var systems = temp.GetComponentsInChildren<ParticleSystem>(true);
                for (int i = 0; i < systems.Length; i++)
                {
                    var ps = systems[i];
                    if (ps != null && IsFlameSystem(ps))
                    {
                        flame = ps;
                        break;
                    }
                }
                if (flame == null)
                    return null;
                var clone = UnityEngine.Object.Instantiate(flame.gameObject, parent, false);
                clone.name = name;
                clone.transform.localPosition = Vector3.zero;
                clone.transform.localRotation = Quaternion.identity;
                clone.transform.localScale = Vector3.one;
                var damage = clone.GetComponentsInChildren<DamageParticles>(true);
                for (int i = 0; i < damage.Length; i++)
                {
                    if (damage[i] != null)
                        UnityEngine.Object.DestroyImmediate(damage[i]);
                }
                DestroyLights(clone);
                return clone.GetComponent<ParticleSystem>();
            }
            finally
            {
                if (temp != null)
                    UnityEngine.Object.DestroyImmediate(temp);
            }
        }

        private static void ResetFlameMain(ParticleSystem ps, float duration, float lifeMin, float lifeMax,
            float speedMin, float speedMax, float sizeMin, float sizeMax, int maxParticles, float gravity,
            float rate)
        {
            var main = ps.main;
            main.duration = duration;
            main.loop = true;
            main.prewarm = true;
            main.playOnAwake = true;
            main.startDelay = new ParticleSystem.MinMaxCurve(0f);
            main.startLifetime = new ParticleSystem.MinMaxCurve(lifeMin, lifeMax);
            main.startSpeed = new ParticleSystem.MinMaxCurve(speedMin, speedMax);
            main.startSize3D = false;
            main.startSize = new ParticleSystem.MinMaxCurve(sizeMin, sizeMax);
            main.startRotation3D = false;
            main.startRotation = new ParticleSystem.MinMaxCurve(-Mathf.PI, Mathf.PI);
            main.startColor = new ParticleSystem.MinMaxGradient(Color.white, Color.white);
            main.gravityModifier = new ParticleSystem.MinMaxCurve(gravity);
            main.maxParticles = maxParticles;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
            main.stopAction = ParticleSystemStopAction.None;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = new ParticleSystem.MinMaxCurve(rate);
            emission.rateOverDistance = new ParticleSystem.MinMaxCurve(0f);
            emission.SetBursts(new ParticleSystem.Burst[0]);

            // Never enable VelocityOverLifetime here: mixed MinMaxCurve modes in that module trigger
            // Unity's per-frame "Particle Velocity curves must all be in the same mode" error flood.
            var velocity = ps.velocityOverLifetime;
            velocity.enabled = false;
        }

        private static void SetUpwardConeShape(ParticleSystem ps, float angle, float radius, float radiusThickness,
            float length)
        {
            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = angle;
            shape.radius = radius;
            shape.radiusThickness = radiusThickness;
            shape.length = length;
            shape.rotation = new Vector3(-90f, 0f, 0f);
            shape.position = new Vector3(0f, 1f, 0f);
            shape.scale = Vector3.one;
            shape.randomDirectionAmount = 0f;
            shape.alignToDirection = false;
        }

        private static void SetSphereShape(ParticleSystem ps, float radius, float thickness, float yOffset)
        {
            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = radius;
            shape.radiusThickness = thickness;
            shape.rotation = Vector3.zero;
            shape.position = new Vector3(0f, yOffset, 0f);
            shape.scale = Vector3.one;
            shape.randomDirectionAmount = 0f;
            shape.alignToDirection = false;
        }

        private static void SetFlattenedSphereShape(ParticleSystem ps, float radius, float thickness, float yOffset)
        {
            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = radius;
            shape.radiusThickness = thickness;
            shape.rotation = Vector3.zero;
            shape.position = new Vector3(0f, yOffset, 0f);
            shape.scale = new Vector3(1f, 0.32f, 1f);
            shape.randomDirectionAmount = 0f;
            shape.alignToDirection = false;
        }

        private static void SetForceAndLimit(ParticleSystem ps, ParticleSystemSimulationSpace forceSpace,
            float forceXMin, float forceXMax, float forceYMin, float forceYMax, float forceZMin, float forceZMax,
            float limitMin, float limitMax, float dampen)
        {
            var force = ps.forceOverLifetime;
            force.enabled = true;
            force.space = forceSpace;
            force.x = new ParticleSystem.MinMaxCurve(forceXMin, forceXMax);
            force.y = new ParticleSystem.MinMaxCurve(forceYMin, forceYMax);
            force.z = new ParticleSystem.MinMaxCurve(forceZMin, forceZMax);

            var lim = ps.limitVelocityOverLifetime;
            lim.enabled = true;
            lim.separateAxes = false;
            lim.space = ParticleSystemSimulationSpace.World;
            lim.limit = new ParticleSystem.MinMaxCurve(limitMin, limitMax);
            lim.dampen = dampen;
            lim.drag = new ParticleSystem.MinMaxCurve(0f, 0f);
            lim.multiplyDragByParticleSize = false;
            lim.multiplyDragByParticleVelocity = false;
        }

        private static void SetFlameNoise(ParticleSystem ps, float strengthMin, float strengthMax, float frequency,
            float scrollSpeed)
        {
            var noise = ps.noise;
            noise.enabled = true;
            noise.separateAxes = false;
            noise.strength = new ParticleSystem.MinMaxCurve(strengthMin, strengthMax);
            noise.frequency = frequency;
            noise.scrollSpeed = new ParticleSystem.MinMaxCurve(scrollSpeed);
            noise.damping = true;
            noise.octaveCount = 1;
            noise.octaveMultiplier = 0.5f;
            noise.octaveScale = 2f;
            noise.quality = ParticleSystemNoiseQuality.Medium;
        }

        private static void SetFlameSizeAndAlpha(ParticleSystem ps, float[] sizeKeys, float[] alphaKeys,
            float rotationSpeed)
        {
            var size = ps.sizeOverLifetime;
            size.enabled = true;
            size.separateAxes = false;
            size.size = new ParticleSystem.MinMaxCurve(1f, FireTuning.Curve(sizeKeys));

            var color = ps.colorOverLifetime;
            color.enabled = true;
            color.color = new ParticleSystem.MinMaxGradient(FireTuning.AlphaGradient(alphaKeys));

            var rotation = ps.rotationOverLifetime;
            rotation.enabled = true;
            rotation.separateAxes = false;
            rotation.z = new ParticleSystem.MinMaxCurve(-rotationSpeed, rotationSpeed);

            var collision = ps.collision;
            collision.enabled = false;
        }

        private static GameObject BuildCoreFireTemplate(int variant, GameObject storageTankFire)
        {
            GameObject source;
            switch (variant)
            {
                case 1:
                    source = GetStock(FireSize.Large) ?? GetStock(FireSize.Medium) ?? GetStock(FireSize.Small);
                    break;
                case 2:
                    source = GetStock(FireSize.Medium) ?? GetStock(FireSize.Small) ?? GetStock(FireSize.Large);
                    break;
                default:
                    source = storageTankFire ?? GetStock(FireSize.Large) ?? GetStock(FireSize.Medium) ?? GetStock(FireSize.Small);
                    break;
            }
            if (source == null)
                return null;
            GameObject clone = BuildFlameOnlyTemplateFromSource(source,
                "NOMansFire_CoreFire_" + variant, false, 6f);
            if (clone == null)
                return null;
            try
            {
                var ps = GetPrimaryFlameSystem(clone);
                if (ps == null)
                {
                    UnityEngine.Object.DestroyImmediate(clone);
                    return null;
                }
                NormalizeFlameTransform(ps);
                TuneCoreFireSystem(ps, variant);
                return clone;
            }
            catch
            {
                UnityEngine.Object.DestroyImmediate(clone);
                throw;
            }
        }

        private static void TuneCoreFireSystem(ParticleSystem ps, int variant)
        {
            if (variant == 1)
            {
                // Tall rising inferno column / jet.
                ResetFlameMain(ps, 10f, 1.8f, 4.2f, 5f, 9f, 16f, 34f, 78, 0f, 12f);
                SetUpwardConeShape(ps, 10f, 4.5f, 0.6f, 5f);
                SetForceAndLimit(ps, ParticleSystemSimulationSpace.World,
                    0f, 0f, 10f, 16f, 0f, 0f, 24f, 32f, 0.7f);
                SetFlameNoise(ps, 2.0f, 2.9f, 0.08f, 0.12f);
                SetFlameSizeAndAlpha(ps,
                    new[] { 0f, 0.5f, 0.3f, 0.9f, 0.7f, 1.1f, 1f, 1.2f },
                    new[] { 0f, 0f, 0.05f, 1f, 0.55f, 0.9f, 0.85f, 0.55f, 1f, 0f }, 0.15f);
                return;
            }
            if (variant == 2)
            {
                // Compact dense rolling core.
                ResetFlameMain(ps, 10f, 1.8f, 4.2f, 2f, 4f, 18f, 34f, 70, 0f, 12f);
                SetSphereShape(ps, 3.5f, 0.8f, 1f);
                SetForceAndLimit(ps, ParticleSystemSimulationSpace.World,
                    0f, 0f, 5f, 8.5f, 0f, 0f, 13f, 18f, 0.7f);
                SetFlameNoise(ps, 2.8f, 3.8f, 0.09f, 0.12f);
                SetFlameSizeAndAlpha(ps,
                    new[] { 0f, 0.45f, 0.25f, 0.85f, 0.7f, 1.1f, 1f, 1.25f },
                    new[] { 0f, 0f, 0.05f, 1f, 0.55f, 0.9f, 0.85f, 0.55f, 1f, 0f }, 0.15f);
                return;
            }
            // Variant 0: rolling storage-tank core.
            ResetFlameMain(ps, 10f, 2.2f, 5.8f, 2.6f, 5.2f, 24f, 46f, 80, 0f, 11.5f);
            SetSphereShape(ps, 5.5f, 0.75f, 1f);
            SetForceAndLimit(ps, ParticleSystemSimulationSpace.World,
                0f, 0f, 6f, 10f, 0f, 0f, 16f, 22f, 0.7f);
            SetFlameNoise(ps, 2.4f, 3.2f, 0.075f, 0.12f);
            SetFlameSizeAndAlpha(ps,
                new[] { 0f, 0.4f, 0.25f, 0.8f, 0.7f, 1.15f, 1f, 1.35f },
                new[] { 0f, 0f, 0.05f, 1f, 0.55f, 0.9f, 0.85f, 0.55f, 1f, 0f }, 0.15f);
        }

        private static GameObject BuildRoofFirebedTemplate(int variant, GameObject storageTankFire)
        {
            if (_templatesRoot == null)
                return null;
            GameObject root = new GameObject("NOMansFire_RoofFirebed_" + variant);
            root.transform.SetParent(_templatesRoot.transform, false);
            root.transform.localPosition = Vector3.zero;
            root.transform.localRotation = Quaternion.identity;
            root.transform.localScale = Vector3.one;
            bool hasAny = false;
            GameObject bedSource = storageTankFire ?? GetStock(FireSize.Large) ?? GetStock(FireSize.Medium) ?? GetStock(FireSize.Small);
            GameObject plumeSource = GetStock(FireSize.Large) ?? GetStock(FireSize.Medium) ?? GetStock(FireSize.Small);
            try
            {
                var bed = CloneFlameSystemFrom(bedSource, root.transform, "firebed");
                if (bed != null)
                {
                    TuneRoofFirebedLayer(bed, variant, true);
                    hasAny = true;
                }
                var plume = CloneFlameSystemFrom(plumeSource, root.transform, "plume");
                if (plume != null)
                {
                    TuneRoofFirebedLayer(plume, variant, false);
                    hasAny = true;
                }
            }
            catch
            {
                UnityEngine.Object.DestroyImmediate(root);
                throw;
            }
            if (!hasAny)
            {
                UnityEngine.Object.DestroyImmediate(root);
                return null;
            }
            return root;
        }

        private static void TuneRoofFirebedLayer(ParticleSystem ps, int variant, bool broad)
        {
            if (broad)
            {
                float radius = variant == 0 ? 7.5f : (variant == 1 ? 5.2f : 6.5f);
                float sizeMin = variant == 0 ? 7f : (variant == 1 ? 6f : 9f);
                float sizeMax = variant == 0 ? 15f : (variant == 1 ? 12f : 17f);
                float lifeMin = variant == 2 ? 1.4f : (variant == 1 ? 1.0f : 1.1f);
                float lifeMax = variant == 2 ? 2.8f : (variant == 1 ? 2.1f : 2.3f);
                int maxParticles = variant == 1 ? 42 : (variant == 2 ? 46 : 48);
                float rate = variant == 1 ? 10f : 11f;
                float forceYMin = variant == 2 ? 2.8f : 2.6f;
                float forceYMax = variant == 2 ? 5.0f : (variant == 1 ? 5.0f : 4.5f);
                float noiseMin = variant == 2 ? 1.3f : (variant == 1 ? 0.8f : 1.0f);
                float noiseMax = variant == 2 ? 2.0f : (variant == 1 ? 1.3f : 1.5f);
                float noiseFreq = variant == 2 ? 0.14f : 0.16f;
                ResetFlameMain(ps, 5f, lifeMin, lifeMax, 1.0f, 2.0f, sizeMin, sizeMax, maxParticles, 0f, rate);
                SetFlattenedSphereShape(ps, radius, 0.75f, 0.45f);
                SetForceAndLimit(ps, ParticleSystemSimulationSpace.World,
                    0f, 0f, forceYMin, forceYMax, 0f, 0f, 5.5f, 8f, 0.8f);
                SetFlameNoise(ps, noiseMin, noiseMax, noiseFreq, 0.22f);
                SetFlameSizeAndAlpha(ps,
                    new[] { 0f, 0.55f, 0.3f, 0.95f, 0.7f, 1.15f, 1f, 1.0f },
                    new[] { 0f, 0f, 0.06f, 1f, 0.55f, 0.9f, 0.85f, 0.55f, 1f, 0f }, 0.1f);
                return;
            }
            float pSizeMin = variant == 1 ? 5f : (variant == 2 ? 4.5f : 4f);
            float pSizeMax = variant == 1 ? 10f : (variant == 2 ? 9f : 8f);
            float pLifeMin = variant == 1 ? 1.5f : (variant == 2 ? 1.3f : 1.2f);
            float pLifeMax = variant == 1 ? 3.0f : (variant == 2 ? 2.6f : 2.4f);
            int pMax = variant == 1 ? 44 : (variant == 2 ? 40 : 36);
            float pRate = variant == 1 ? 10f : (variant == 2 ? 9f : 8f);
            float pForceYMin = variant == 1 ? 7.5f : (variant == 2 ? 5.5f : 6f);
            float pForceYMax = variant == 1 ? 11f : (variant == 2 ? 8.5f : 9f);
            float pLimitMin = variant == 1 ? 11f : (variant == 2 ? 8.5f : 9f);
            float pLimitMax = variant == 1 ? 15f : (variant == 2 ? 12f : 12f);
            ResetFlameMain(ps, 5f, pLifeMin, pLifeMax, 1.8f, 3.2f, pSizeMin, pSizeMax, pMax, 0f, pRate);
            SetUpwardConeShape(ps, 12f, 3.2f, 0.6f, 6f);
            SetForceAndLimit(ps, ParticleSystemSimulationSpace.World,
                0f, 0f, pForceYMin, pForceYMax, 0f, 0f, pLimitMin, pLimitMax, 0.8f);
            SetFlameNoise(ps, variant == 2 ? 0.9f : 0.55f, variant == 2 ? 1.4f : 0.95f,
                variant == 2 ? 0.2f : 0.17f, 0.22f);
            SetFlameSizeAndAlpha(ps,
                new[] { 0f, 0.6f, 0.25f, 0.9f, 0.7f, 1.05f, 1f, 0.8f },
                new[] { 0f, 0f, 0.05f, 1f, 0.55f, 0.88f, 0.85f, 0.5f, 1f, 0f }, 0.12f);
        }

        private static GameObject BuildEmberTemplate(GameObject storageTankExplosion)
        {
            if (storageTankExplosion == null || _templatesRoot == null)
                return null;
            GameObject temp = null;
            GameObject holder = new GameObject("NOMansFire_Embers");
            holder.transform.SetParent(_templatesRoot.transform, false);
            try
            {
                temp = UnityEngine.Object.Instantiate(storageTankExplosion, _templatesRoot.transform, false);
                ParticleSystem ember = null;
                var systems = temp.GetComponentsInChildren<ParticleSystem>(true);
                for (int i = 0; i < systems.Length; i++)
                {
                    var ps = systems[i];
                    if (ps != null && ps.gameObject.name.ToLowerInvariant().Contains("ember"))
                    {
                        ember = ps;
                        break;
                    }
                }
                if (ember == null)
                {
                    UnityEngine.Object.DestroyImmediate(holder);
                    return null;
                }
                var clone = UnityEngine.Object.Instantiate(ember.gameObject, holder.transform, false);
                clone.name = "embers";
                clone.transform.localPosition = Vector3.zero;
                clone.transform.localRotation = Quaternion.identity;
                clone.transform.localScale = Vector3.one;
                var damage = clone.GetComponentsInChildren<DamageParticles>(true);
                for (int i = 0; i < damage.Length; i++)
                {
                    if (damage[i] != null)
                        UnityEngine.Object.DestroyImmediate(damage[i]);
                }
                DestroyLights(clone);
                var ps2 = clone.GetComponent<ParticleSystem>();
                if (ps2 == null)
                {
                    UnityEngine.Object.DestroyImmediate(holder);
                    return null;
                }
                TuneEmberSystem(ps2);
                var renderer = clone.GetComponent<ParticleSystemRenderer>();
                Material sourceMaterial = renderer != null ? renderer.sharedMaterial : null;
                if (renderer != null && sourceMaterial != null)
                {
                    try
                    {
                        if (_emberMaterial != null)
                            UnityEngine.Object.DestroyImmediate(_emberMaterial);
                        _emberMaterial = CreateEmberMaterial(sourceMaterial);
                        renderer.sharedMaterial = _emberMaterial;
                    }
                    catch
                    {
                        if (_emberMaterial != null)
                        {
                            UnityEngine.Object.DestroyImmediate(_emberMaterial);
                            _emberMaterial = null;
                        }
                    }
                }
                _embersSource = "storageTankExplosion";
                return holder;
            }
            catch
            {
                UnityEngine.Object.DestroyImmediate(holder);
                throw;
            }
            finally
            {
                if (temp != null)
                    UnityEngine.Object.DestroyImmediate(temp);
            }
        }

        private static void TuneEmberSystem(ParticleSystem ps)
        {
            ResetFlameMain(ps, 5f, 2.0f, 4.2f, 1.4f, 3.6f, 0.7f, 1.45f, 60, 0.05f, 15f);
            var main = ps.main;
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1f, 0.82f, 0.48f, 1f), new Color(1f, 0.96f, 0.72f, 1f));
            SetSphereShape(ps, 5.5f, 0.45f, 1.8f);
            var shape = ps.shape;
            shape.randomDirectionAmount = 0.22f;
            SetForceAndLimit(ps, ParticleSystemSimulationSpace.World,
                -0.35f, 0.35f, 1.3f, 2.8f, -0.35f, 0.35f, 3.2f, 5.8f, 0.15f);
            SetFlameNoise(ps, 1.1f, 1.9f, 0.22f, 0.28f);
            SetFlameSizeAndAlpha(ps,
                new[] { 0f, 0.55f, 0.15f, 1f, 0.7f, 0.82f, 1f, 0.35f },
                new[] { 0f, 0f, 0.06f, 1f, 0.55f, 0.9f, 1f, 0f }, 0.35f);
        }

        private static void BuildSmokeAssets()
        {
            if (_templatesRoot == null)
                return;
            if (_smokeMaterials != null)
            {
                for (int i = 0; i < _smokeMaterials.Length; i++)
                    if (_smokeMaterials[i] != null) UnityEngine.Object.DestroyImmediate(_smokeMaterials[i]);
                _smokeMaterials = null;
            }
            if (_smokeTextures != null)
            {
                for (int i = 0; i < _smokeTextures.Length; i++)
                    if (_smokeTextures[i] != null) UnityEngine.Object.DestroyImmediate(_smokeTextures[i]);
                _smokeTextures = null;
            }

            Material sourceMaterial = FindUnlitFlameSourceMaterial();
            if (sourceMaterial == null)
            {
                LogDerivedErrorOnce("NO Mans Fire: no stock unlit flame material found; using legacy stock smoke fallback.");
                return;
            }

            var textures = new Texture2D[SmokePuffCount];
            var materials = new Material[SmokePuffCount];
            try
            {
                for (int i = 0; i < SmokePuffCount; i++)
                {
                    textures[i] = CreateSmokePuffTexture(i);
                    materials[i] = CreateSmokeMaterial(sourceMaterial, textures[i], i);
                    if (textures[i] == null || materials[i] == null)
                        throw new InvalidOperationException("smoke puff " + i + " asset creation returned null");
                }
                _smokeTextures = textures;
                _smokeMaterials = materials;
                var cfg = NOMansFirePlugin.ModConfig;
                if (cfg != null && cfg.DebugLogging.Value && NOMansFirePlugin.Log != null)
                {
                    NOMansFirePlugin.Log.LogInfo("NO Mans Fire: built lightweight smoke assets (puffs=" + SmokePuffCount +
                        ", sourceMaterial=" + sourceMaterial.name + ", shader=" + sourceMaterial.shader.name + ")");
                }
            }
            catch
            {
                for (int i = 0; i < materials.Length; i++)
                    if (materials[i] != null) UnityEngine.Object.DestroyImmediate(materials[i]);
                for (int i = 0; i < textures.Length; i++)
                    if (textures[i] != null) UnityEngine.Object.DestroyImmediate(textures[i]);
                throw;
            }
        }

        private static Material FindUnlitFlameSourceMaterial()
        {
            // Prefer the large fire's fire_billowy (CloudAware/Particles/Unlit) material.
            FireSize[] order = { FireSize.Large, FireSize.Medium, FireSize.UpperMedium, FireSize.Small, FireSize.Tiny };
            for (int i = 0; i < order.Length; i++)
            {
                var material = GetPrimaryFlameMaterial(GetStock(order[i]));
                if (IsUnlitParticleMaterial(material))
                    return material;
            }
            foreach (var pair in Templates)
            {
                var material = GetPrimaryFlameMaterial(pair.Value);
                if (IsUnlitParticleMaterial(material))
                    return material;
            }
            return null;
        }

        private static Material GetPrimaryFlameMaterial(GameObject root)
        {
            var ps = GetPrimaryFlameSystem(root);
            if (ps == null)
                return null;
            var renderer = ps.GetComponent<ParticleSystemRenderer>();
            if (renderer == null)
                return null;
            var materials = renderer.sharedMaterials;
            if (materials != null)
            {
                for (int i = 0; i < materials.Length; i++)
                    if (materials[i] != null)
                        return materials[i];
            }
            return renderer.sharedMaterial;
        }

        private static bool IsUnlitParticleMaterial(Material material)
        {
            if (material == null || material.shader == null)
                return false;
            string shaderName = material.shader.name ?? string.Empty;
            return shaderName.IndexOf("Unlit", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static Texture2D CreateSmokePuffTexture(int index)
        {
            const int size = 64;
            // Five overlapping soft lobes per puff give each tile a distinct irregular silhouette.
            float[] lobes;
            switch (index % 4)
            {
                case 1:
                    lobes = new[]
                    {
                        -0.05f, 0.02f, 0.52f,
                        0.28f, -0.18f, 0.42f,
                        -0.30f, 0.20f, 0.38f,
                        0.10f, 0.32f, 0.36f,
                        -0.22f, -0.30f, 0.30f
                    };
                    break;
                case 2:
                    lobes = new[]
                    {
                        0.02f, -0.02f, 0.54f,
                        -0.28f, 0.10f, 0.42f,
                        0.26f, 0.22f, 0.40f,
                        0.18f, -0.30f, 0.36f,
                        -0.16f, -0.28f, 0.30f
                    };
                    break;
                case 3:
                    lobes = new[]
                    {
                        0.00f, 0.04f, 0.56f,
                        -0.24f, -0.18f, 0.44f,
                        0.30f, -0.05f, 0.40f,
                        -0.10f, 0.34f, 0.34f,
                        0.12f, 0.30f, 0.32f
                    };
                    break;
                default:
                    lobes = new[]
                    {
                        0.00f, 0.00f, 0.55f,
                        -0.27f, -0.16f, 0.40f,
                        0.26f, 0.15f, 0.42f,
                        0.02f, 0.34f, 0.34f,
                        -0.05f, -0.35f, 0.33f
                    };
                    break;
            }

            float offset = 11.3f + index * 19.7f;
            var pixels = new Color32[size * size];
            for (int py = 0; py < size; py++)
            {
                float y = ((py + 0.5f) / size) * 2f - 1f;
                for (int px = 0; px < size; px++)
                {
                    float x = ((px + 0.5f) / size) * 2f - 1f;
                    float n1 = Mathf.PerlinNoise((x + 1f) * 1.4f + offset, (y + 1f) * 1.4f + offset * 0.7f) - 0.5f;
                    float n2 = Mathf.PerlinNoise((x + 1f) * 1.4f + offset * 1.9f + 7f,
                        (y + 1f) * 1.4f + offset * 1.3f + 3f) - 0.5f;
                    float wx = x + n1 * 0.28f;
                    float wy = y + n2 * 0.28f;

                    float density = 0f;
                    for (int lobe = 0; lobe < lobes.Length; lobe += 3)
                    {
                        float dx = wx - lobes[lobe];
                        float dy = wy - lobes[lobe + 1];
                        float radius = lobes[lobe + 2];
                        float d = Mathf.Sqrt(dx * dx + dy * dy) / radius;
                        float contribution = Mathf.Clamp01(1f - d);
                        contribution = contribution * contribution * (3f - 2f * contribution);
                        if (contribution > density)
                            density = contribution;
                        density += contribution * 0.10f;
                    }
                    density = Mathf.Clamp01(density);

                    float detail = Mathf.PerlinNoise((x + 1f) * 3.8f + offset * 1.1f,
                        (y + 1f) * 3.8f + offset * 1.7f);
                    float alpha = Mathf.Clamp01((density - 0.04f) * 1.35f);
                    alpha *= 0.62f + 0.38f * detail;
                    float border = Mathf.Clamp01((Mathf.Min(1f - Mathf.Abs(x), 1f - Mathf.Abs(y)) - 0.06f) / 0.16f);
                    alpha = Mathf.Clamp01(alpha * border * 1.15f);

                    float gray = Mathf.Lerp(0.78f, 1f, detail * 0.55f + density * 0.45f);
                    byte g = (byte)Mathf.RoundToInt(Mathf.Clamp01(gray) * 255f);
                    byte a = (byte)Mathf.RoundToInt(alpha * 255f);
                    pixels[py * size + px] = new Color32(g, g, g, a);
                }
            }

            var texture = new Texture2D(size, size, TextureFormat.RGBA32, true, false);
            texture.name = "NOMansFire_SmokePuff_" + index;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;
            texture.anisoLevel = 0;
            texture.SetPixels32(pixels);
            texture.Apply(true, true);
            return texture;
        }

        private static Material CreateEmberMaterial(Material source)
        {
            var material = new Material(source);
            material.name = "NOMansFire_EmberMaterial";
            material.EnableKeyword("_EMISSION");
            material.DisableKeyword("_SOFTPARTICLES_ON");
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.SetColor("_BaseColor", Color.black);
            material.SetColor("_Color", Color.black);
            material.SetColor("_EmissionColor", new Color(10f, 3.4f, 0.85f, 1f));
            material.SetFloat("_Surface", 1f);
            material.SetFloat("_Blend", 0f);
            material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            material.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_ZWrite", 0f);
            material.SetFloat("_Cull", 2f);
            material.SetFloat("_ColorMode", 0f);
            material.SetFloat("_AlphaClip", 0f);
            material.SetFloat("_AlphaToMask", 0f);
            material.SetFloat("_BlendOp", 0f);
            material.SetFloat("_SoftParticlesEnabled", 0f);
            material.SetFloat("_CameraFadingEnabled", 0f);
            material.SetFloat("_DistortionEnabled", 0f);
            material.SetFloat("_FlipbookBlending", 0f);
            material.SetFloat("_FlipbookMode", 0f);
            material.SetVector("_SoftParticleFadeParams", new Vector4(0f, 0f, 0f, 0f));
            material.SetOverrideTag("RenderType", "Transparent");
            material.renderQueue = 3050;
            material.enableInstancing = false;
            return material;
        }

        private static Material CreateSmokeMaterial(Material source, Texture2D texture, int index)
        {
            var material = new Material(source);
            material.name = "NOMansFire_SmokePuff_" + index;
            material.DisableKeyword("_EMISSION");
            material.DisableKeyword("_SOFTPARTICLES_ON");
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.SetTexture("_BaseMap", texture);
            material.SetColor("_BaseColor", Color.white);
            material.SetColor("_Color", Color.white);
            material.SetColor("_EmissionColor", Color.black);
            material.SetFloat("_Surface", 1f);
            material.SetFloat("_Blend", 0f);
            material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            material.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_ZWrite", 0f);
            material.SetFloat("_Cull", 2f);
            material.SetFloat("_ColorMode", 0f);
            material.SetFloat("_AlphaClip", 0f);
            material.SetFloat("_AlphaToMask", 0f);
            material.SetFloat("_BlendOp", 0f);
            material.SetFloat("_SoftParticlesEnabled", 0f);
            material.SetFloat("_CameraFadingEnabled", 0f);
            material.SetFloat("_DistortionEnabled", 0f);
            material.SetFloat("_FlipbookBlending", 0f);
            material.SetFloat("_FlipbookMode", 0f);
            material.SetVector("_SoftParticleFadeParams", new Vector4(0f, 0f, 0f, 0f));
            material.SetOverrideTag("RenderType", "Transparent");
            material.renderQueue = 3000;
            material.enableInstancing = false;
            return material;
        }

        private static GameObject BuildSmokeColumnTemplate(SmokeLevel level, HeightTier tier, int variant)
        {
            if (_smokeMaterials != null && _smokeMaterials.Length > 0)
            {
                try
                {
                    var custom = BuildLightweightSmokeTemplate(level, tier, variant);
                    if (custom != null)
                        return custom;
                }
                catch (Exception ex)
                {
                    LogDerivedErrorOnce("NO Mans Fire: failed to build lightweight smoke template; falling back to stock smoke: " + ex.Message);
                }
            }
            return BuildStockSmokeColumnTemplate(level, tier, variant);
        }

        private static GameObject BuildLightweightSmokeTemplate(SmokeLevel level, HeightTier tier, int variant)
        {
            if (_templatesRoot == null || _smokeMaterials == null || _smokeMaterials.Length == 0)
                return null;
            int materialIndex = ((int)level * 7 + (int)tier * 3 + variant) % _smokeMaterials.Length;
            Material material = _smokeMaterials[materialIndex];
            if (material == null)
                return null;

            var root = new GameObject("NOMansFire_Smoke_" + level + "_" + tier + "_v" + variant);
            root.transform.SetParent(_templatesRoot.transform, false);
            root.transform.localPosition = Vector3.zero;
            root.transform.localRotation = Quaternion.identity;
            root.transform.localScale = Vector3.one;
            try
            {
                var ps = root.AddComponent<ParticleSystem>();
                ConfigureLightweightSmokeSystem(ps, level, tier, variant);
                var renderer = root.GetComponent<ParticleSystemRenderer>();
                if (renderer == null)
                    renderer = root.AddComponent<ParticleSystemRenderer>();
                renderer.renderMode = ParticleSystemRenderMode.Billboard;
                renderer.alignment = ParticleSystemRenderSpace.View;
                renderer.sharedMaterial = material;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.lightProbeUsage = LightProbeUsage.Off;
                renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
                renderer.sortMode = ParticleSystemSortMode.None;
                return root;
            }
            catch
            {
                UnityEngine.Object.DestroyImmediate(root);
                throw;
            }
        }

        private static void ConfigureLightweightSmokeSystem(ParticleSystem ps, SmokeLevel level, HeightTier tier, int variant)
        {
            float tf = tier == HeightTier.High ? 1f : (tier == HeightTier.Mid ? 0.72f : 0.5f);
            float lifeMin, lifeMax, speedMin, speedMax, rate, sizeMin, sizeMax, sizeCurveEnd;
            int maxParticles;
            switch (level)
            {
                case SmokeLevel.Light:
                    lifeMin = 14f; lifeMax = 20f; rate = 0.62f; maxParticles = 14;
                    speedMin = 2.2f * tf; speedMax = 3.2f * tf;
                    sizeMin = 42f * tf; sizeMax = 64f * tf;
                    sizeCurveEnd = 1.85f;
                    break;
                case SmokeLevel.Tall:
                    lifeMin = 20f; lifeMax = 28f; rate = 0.72f; maxParticles = 22;
                    speedMin = 3.1f * tf; speedMax = 4.4f * tf;
                    sizeMin = 54f * tf; sizeMax = 80f * tf;
                    sizeCurveEnd = 1.95f;
                    break;
                default:
                    lifeMin = 24f; lifeMax = 34f; rate = 0.78f; maxParticles = 30;
                    speedMin = 3.8f * tf; speedMax = 5.4f * tf;
                    sizeMin = 68f * tf; sizeMax = 98f * tf;
                    sizeCurveEnd = 2.05f;
                    break;
            }

            float shapeAngle = 8f;
            float shapeRadius = 5.5f;
            float shapeLength = 4f;
            float shapeThickness = 0.7f;
            float tiltX = 0f;
            float tiltZ = 0f;
            float speedScale = 1f;
            float rateScale = 1f;
            float sizeScale = 1f;
            float spinSpeed = 0.06f;
            float alphaPeak = 0.88f;
            Color colorMin = new Color(0.045f, 0.045f, 0.05f, 1f);
            Color colorMax = new Color(0.19f, 0.18f, 0.175f, 1f);
            if (variant == 1)
            {
                // Drifting / wind-sheared plume.
                shapeAngle = 10f;
                shapeRadius = 8f;
                shapeLength = 6f;
                shapeThickness = 0.65f;
                tiltX = 3f;
                tiltZ = -9f;
                speedScale = 0.92f;
                rateScale = 0.95f;
                sizeScale = 1.05f;
                sizeCurveEnd += 0.12f;
                spinSpeed = 0.10f;
                alphaPeak = 0.84f;
                colorMin = new Color(0.06f, 0.058f, 0.062f, 1f);
                colorMax = new Color(0.24f, 0.22f, 0.20f, 1f);
            }
            else if (variant == 2)
            {
                // Billowing / turbulent plume.
                shapeAngle = 11f;
                shapeRadius = 6.5f;
                shapeLength = 5f;
                shapeThickness = 0.8f;
                tiltX = 4f;
                tiltZ = 6f;
                speedScale = 0.85f;
                rateScale = 0.95f;
                sizeScale = 1.08f;
                sizeCurveEnd += 0.16f;
                spinSpeed = 0.14f;
                alphaPeak = 0.84f;
                colorMin = new Color(0.04f, 0.04f, 0.045f, 1f);
                colorMax = new Color(0.17f, 0.165f, 0.16f, 1f);
            }

            speedMin *= speedScale;
            speedMax *= speedScale;
            rate *= rateScale;
            sizeMin *= sizeScale;
            sizeMax *= sizeScale;

            var main = ps.main;
            main.duration = 10f;
            main.loop = true;
            main.prewarm = true;
            main.playOnAwake = true;
            main.startDelay = new ParticleSystem.MinMaxCurve(0f);
            main.startLifetime = new ParticleSystem.MinMaxCurve(lifeMin, lifeMax);
            main.startSpeed = new ParticleSystem.MinMaxCurve(speedMin, speedMax);
            main.startSize3D = false;
            main.startSize = new ParticleSystem.MinMaxCurve(sizeMin, sizeMax);
            main.startRotation3D = false;
            main.startRotation = new ParticleSystem.MinMaxCurve(-Mathf.PI, Mathf.PI);
            main.startColor = new ParticleSystem.MinMaxGradient(colorMin, colorMax);
            main.gravityModifier = new ParticleSystem.MinMaxCurve(0f);
            main.maxParticles = maxParticles;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
            main.stopAction = ParticleSystemStopAction.None;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = new ParticleSystem.MinMaxCurve(rate);
            emission.rateOverDistance = new ParticleSystem.MinMaxCurve(0f);
            emission.SetBursts(new ParticleSystem.Burst[0]);

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = shapeAngle;
            shape.radius = shapeRadius;
            shape.radiusThickness = shapeThickness;
            shape.length = shapeLength;
            shape.rotation = new Vector3(-90f + tiltX, 0f, tiltZ);
            shape.position = new Vector3(0f, 1f, 0f);
            shape.scale = Vector3.one;
            shape.randomDirectionAmount = 0f;
            shape.alignToDirection = false;

            var size = ps.sizeOverLifetime;
            size.enabled = true;
            size.separateAxes = false;
            size.size = new ParticleSystem.MinMaxCurve(1f,
                FireTuning.Curve(0f, 0.35f, 0.3f, 0.75f, 0.7f, 1.2f, 1f, sizeCurveEnd));

            var color = ps.colorOverLifetime;
            color.enabled = true;
            color.color = new ParticleSystem.MinMaxGradient(FireTuning.AlphaGradient(
                0f, 0f, 0.04f, alphaPeak, 0.5f, alphaPeak * 0.84f, 0.82f, alphaPeak * 0.48f, 1f, 0f));

            var rotation = ps.rotationOverLifetime;
            rotation.enabled = true;
            rotation.separateAxes = false;
            rotation.z = new ParticleSystem.MinMaxCurve(-spinSpeed, spinSpeed);

            var velocity = ps.velocityOverLifetime;
            velocity.enabled = false;
            var force = ps.forceOverLifetime;
            force.enabled = false;
            var limit = ps.limitVelocityOverLifetime;
            limit.enabled = false;
            var noise = ps.noise;
            noise.enabled = false;
            var collision = ps.collision;
            collision.enabled = false;
            var colorBySpeed = ps.colorBySpeed;
            colorBySpeed.enabled = false;
            var sizeBySpeed = ps.sizeBySpeed;
            sizeBySpeed.enabled = false;
            var rotationBySpeed = ps.rotationBySpeed;
            rotationBySpeed.enabled = false;
            var externalForces = ps.externalForces;
            externalForces.enabled = false;
            var inheritVelocity = ps.inheritVelocity;
            inheritVelocity.enabled = false;
            var lifetimeByEmitterSpeed = ps.lifetimeByEmitterSpeed;
            lifetimeByEmitterSpeed.enabled = false;
            var subEmitters = ps.subEmitters;
            subEmitters.enabled = false;
            var trails = ps.trails;
            trails.enabled = false;
        }

        private static GameObject BuildStockSmokeColumnTemplate(SmokeLevel level, HeightTier tier, int variant)
        {
            var source = PickSmokeSource();
            if (source == null)
                return null;
            var clone = UnityEngine.Object.Instantiate(source, _templatesRoot.transform, false);
            clone.name = "NOMansFire_Smoke_" + level + "_" + tier + "_v" + variant;
            ParticleSystem smoke = null;
            try
            {
                var systems = clone.GetComponentsInChildren<ParticleSystem>(true);
                for (int i = 0; i < systems.Length; i++)
                {
                    var ps = systems[i];
                    if (ps == null) continue;
                    if (smoke == null && IsSmokeSystem(ps))
                    {
                        smoke = ps;
                        continue;
                    }
                    if (ps.gameObject == clone)
                    {
                        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                        UnityEngine.Object.DestroyImmediate(ps);
                    }
                    else
                    {
                        UnityEngine.Object.DestroyImmediate(ps.gameObject);
                    }
                }
                DestroyLights(clone);
                if (smoke == null)
                {
                    UnityEngine.Object.DestroyImmediate(clone);
                    return null;
                }
                // Stock smoke child transforms are rotated -90 deg X to aim their disc upward. Normalize the
                // transform so our shape rotation/position below are applied in holder-local space.
                smoke.transform.localPosition = Vector3.zero;
                smoke.transform.localRotation = Quaternion.identity;
                smoke.transform.localScale = Vector3.one;
                TuneSmokeSystem(smoke, level, tier, variant);
            }
            catch
            {
                if (clone != null)
                    UnityEngine.Object.DestroyImmediate(clone);
                throw;
            }
            return clone;
        }

        private static void TuneSmokeSystem(ParticleSystem ps, SmokeLevel level, HeightTier tier, int variant)
        {
            float tf = tier == HeightTier.High ? 1f : (tier == HeightTier.Mid ? 0.72f : 0.5f);
            float lifeMin, lifeMax, limitSpeed, rate, sizeMin, sizeMax;
            int maxParticles;
            switch (level)
            {
                case SmokeLevel.Light:
                    lifeMin = 22f; lifeMax = 34f; limitSpeed = 3.2f * tf; rate = 0.55f;
                    sizeMin = 50f * tf; sizeMax = 72f * tf; maxParticles = 40;
                    break;
                case SmokeLevel.Tall:
                    lifeMin = 32f; lifeMax = 48f; limitSpeed = 5.6f * tf; rate = 0.80f;
                    sizeMin = 70f * tf; sizeMax = 96f * tf; maxParticles = 70;
                    break;
                default:
                    lifeMin = 36f; lifeMax = 54f; limitSpeed = 6.3f * tf; rate = 1.0f;
                    sizeMin = 90f * tf; sizeMax = 120f * tf; maxParticles = 100;
                    break;
            }

            // Variant 0 is the original approved smoke tuning. Variants 1/2 alter shape, drift and turbulence
            // while keeping active emitter counts and particle budgets at or below the baseline.
            float shapeAngle = 7f;
            float shapeRadius = 6f;
            float shapeLength = 5f;
            float shapeThickness = 0.7f;
            float sizeCurveEnd = 1.8f;
            float lifeScale = 1f;
            float limitScale = 1f;
            float rateScale = 1f;
            float sizeScale = 1f;
            float forceYScale = 1f;
            float noiseStrengthScale = 1f;
            float noiseFrequency = 0.008f;
            float noiseScroll = 0.03f;
            float spinSpeed = 0.08f;
            float alphaPeak = 0.9f;
            Color colorMin = new Color(0.05f, 0.05f, 0.055f, 1f);
            Color colorMax = new Color(0.20f, 0.19f, 0.18f, 1f);
            float driftMinAtHalf, driftMaxAtHalf, driftMinAtEnd, driftMaxAtEnd;

            if (variant == 1)
            {
                // Drifting / wind-sheared plume.
                shapeAngle = 10f;
                shapeRadius = 8.5f;
                shapeLength = 7f;
                shapeThickness = 0.65f;
                sizeCurveEnd = 1.95f;
                sizeScale = 1.05f;
                limitScale = 0.9f;
                forceYScale = 0.82f;
                noiseStrengthScale = 1.25f;
                noiseFrequency = 0.01f;
                noiseScroll = 0.04f;
                spinSpeed = 0.12f;
                alphaPeak = 0.86f;
                colorMin = new Color(0.065f, 0.062f, 0.065f, 1f);
                colorMax = new Color(0.25f, 0.23f, 0.21f, 1f);
                maxParticles = level == SmokeLevel.Light ? 38 : (level == SmokeLevel.Tall ? 66 : 92);
                driftMinAtHalf = 1.2f * tf;
                driftMaxAtHalf = 1.7f * tf;
                driftMinAtEnd = 2.4f * tf;
                driftMaxAtEnd = 3.2f * tf;
            }
            else if (variant == 2)
            {
                // Billowing / turbulent industrial plume.
                shapeAngle = 11f;
                shapeRadius = 7f;
                shapeLength = 6f;
                shapeThickness = 0.8f;
                sizeCurveEnd = 2.05f;
                sizeScale = 1.08f;
                limitScale = 0.95f;
                forceYScale = 0.85f;
                noiseStrengthScale = 2.0f;
                noiseFrequency = 0.012f;
                noiseScroll = 0.045f;
                spinSpeed = 0.18f;
                alphaPeak = 0.84f;
                colorMin = new Color(0.045f, 0.045f, 0.05f, 1f);
                colorMax = new Color(0.18f, 0.17f, 0.17f, 1f);
                maxParticles = level == SmokeLevel.Light ? 36 : (level == SmokeLevel.Tall ? 62 : 90);
                driftMinAtHalf = 0.25f * tf;
                driftMaxAtHalf = 1.0f * tf;
                driftMinAtEnd = 0.8f * tf;
                driftMaxAtEnd = 2.6f * tf;
            }
            else
            {
                driftMinAtHalf = 0.1f * tf;
                driftMaxAtHalf = 0.35f * tf;
                driftMinAtEnd = 0.6f * tf;
                driftMaxAtEnd = 1.6f * tf;
            }

            lifeMin *= lifeScale;
            lifeMax *= lifeScale;
            limitSpeed *= limitScale;
            rate *= rateScale;
            sizeMin *= sizeScale;
            sizeMax *= sizeScale;

            var main = ps.main;
            main.duration = 10f;
            main.loop = true;
            main.prewarm = true;
            main.playOnAwake = true;
            main.startDelay = new ParticleSystem.MinMaxCurve(0f);
            main.startLifetime = new ParticleSystem.MinMaxCurve(lifeMin, lifeMax);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0f);
            main.startSize3D = false;
            main.startSize = new ParticleSystem.MinMaxCurve(sizeMin, sizeMax);
            main.startRotation3D = false;
            main.startRotation = new ParticleSystem.MinMaxCurve(-Mathf.PI, Mathf.PI);
            main.startColor = new ParticleSystem.MinMaxGradient(colorMin, colorMax);
            main.gravityModifier = new ParticleSystem.MinMaxCurve(0f);
            main.maxParticles = maxParticles;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
            main.stopAction = ParticleSystemStopAction.None;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = new ParticleSystem.MinMaxCurve(rate);
            emission.rateOverDistance = new ParticleSystem.MinMaxCurve(0f);
            emission.SetBursts(new ParticleSystem.Burst[0]);

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = shapeAngle;
            shape.radius = shapeRadius;
            shape.radiusThickness = shapeThickness;
            shape.rotation = new Vector3(-90f, 0f, 0f);
            shape.position = new Vector3(0f, 1f, 0f);
            shape.scale = Vector3.one;
            shape.length = shapeLength;
            shape.randomDirectionAmount = 0f;
            shape.alignToDirection = false;

            var size = ps.sizeOverLifetime;
            size.enabled = true;
            size.separateAxes = false;
            size.size = new ParticleSystem.MinMaxCurve(1f,
                FireTuning.Curve(0f, 0.35f, 0.3f, 0.75f, 0.7f, 1.2f, 1f, sizeCurveEnd));

            var rotation = ps.rotationOverLifetime;
            rotation.enabled = true;
            rotation.separateAxes = false;
            rotation.z = new ParticleSystem.MinMaxCurve(-spinSpeed, spinSpeed);

            var color = ps.colorOverLifetime;
            color.enabled = true;
            color.color = new ParticleSystem.MinMaxGradient(
                FireTuning.AlphaGradient(0f, 0f, 0.03f, alphaPeak, 0.5f, 0.82f, 0.8f, 0.52f, 1f, 0f));

            var velocity = ps.velocityOverLifetime;
            velocity.enabled = false;

            var force = ps.forceOverLifetime;
            force.enabled = true;
            force.space = ParticleSystemSimulationSpace.World;
            force.randomized = false;
            if (variant == 0)
            {
                force.x = new ParticleSystem.MinMaxCurve(1f,
                    FireTuning.Curve(0f, 0f, 1f, 0.6f * tf),
                    FireTuning.Curve(0f, 0f, 0.35f, 0.1f * tf, 1f, 1.6f * tf));
                force.y = new ParticleSystem.MinMaxCurve(1f,
                    FireTuning.Curve(0f, 26f * tf, 0.35f, 22f * tf, 1f, 14f * tf),
                    FireTuning.Curve(0f, 36f * tf, 0.35f, 30f * tf, 1f, 20f * tf));
                force.z = new ParticleSystem.MinMaxCurve(1f,
                    FireTuning.Curve(0f, 0f, 0.5f, -0.2f * tf, 1f, -0.6f * tf),
                    FireTuning.Curve(0f, 0f, 0.5f, 0.2f * tf, 1f, 0.6f * tf));
            }
            else
            {
                force.x = new ParticleSystem.MinMaxCurve(1f,
                    FireTuning.Curve(0f, 0f, 0.5f, driftMinAtHalf, 1f, driftMinAtEnd),
                    FireTuning.Curve(0f, 0f, 0.35f, driftMaxAtHalf * 0.5f, 1f, driftMaxAtEnd));
                force.y = new ParticleSystem.MinMaxCurve(1f,
                    FireTuning.Curve(0f, 26f * tf * forceYScale, 0.35f, 22f * tf * forceYScale, 1f, 14f * tf * forceYScale),
                    FireTuning.Curve(0f, 36f * tf * forceYScale, 0.35f, 30f * tf * forceYScale, 1f, 20f * tf * forceYScale));
                force.z = new ParticleSystem.MinMaxCurve(1f,
                    FireTuning.Curve(0f, 0f, 0.5f, -driftMinAtHalf * 0.6f, 1f, -driftMinAtEnd * 0.7f),
                    FireTuning.Curve(0f, 0f, 0.5f, driftMaxAtHalf * 0.6f, 1f, driftMaxAtEnd * 0.7f));
            }

            var lim = ps.limitVelocityOverLifetime;
            lim.enabled = true;
            lim.separateAxes = false;
            lim.space = ParticleSystemSimulationSpace.World;
            lim.limit = new ParticleSystem.MinMaxCurve(limitSpeed);
            lim.dampen = 1f;
            lim.drag = new ParticleSystem.MinMaxCurve(0f);
            lim.multiplyDragByParticleSize = false;
            lim.multiplyDragByParticleVelocity = false;

            var noise = ps.noise;
            noise.enabled = true;
            noise.separateAxes = false;
            noise.strength = new ParticleSystem.MinMaxCurve(0.45f * tf * noiseStrengthScale);
            noise.frequency = noiseFrequency;
            noise.scrollSpeed = new ParticleSystem.MinMaxCurve(noiseScroll);
            noise.damping = true;
            noise.octaveCount = 1;
            noise.octaveMultiplier = 0.5f;
            noise.octaveScale = 2f;
            noise.quality = ParticleSystemNoiseQuality.Medium;

            var collision = ps.collision;
            collision.enabled = false;
        }

        // -----------------------------------------------------------------
        // Spawning
        // -----------------------------------------------------------------

        /// <summary>
        /// Spawns a looping full-fire visual (flames + light, no stock smoke) under <paramref name="parent"/>.
        /// Falls back to the legacy stock template (which includes smoke) if a full-fire template is unavailable.
        /// </summary>
        public static BurningFireEmitter Spawn(FireSize requestedSize, Transform parent, Vector3 localPosition, float scale, float durationSeconds)
        {
            try
            {
                if (parent == null || !EnsureHarvested())
                    return null;

                FireSize resolved;
                float fallbackScale;
                GameObject template = ResolveFullFireTemplate(requestedSize, out resolved, out fallbackScale);
                if (template == null)
                    template = ResolveTemplate(requestedSize, out resolved, out fallbackScale);
                if (template == null)
                    return null;

                float effectiveScale = Mathf.Max(0.05f, scale * fallbackScale);
                return SpawnFromTemplate(template, "Fire_" + resolved, parent, localPosition, effectiveScale, durationSeconds);
            }
            catch (Exception ex)
            {
                if (NOMansFirePlugin.Log != null)
                    NOMansFirePlugin.Log.LogWarning("NO Mans Fire: failed to spawn fire visual: " + ex.Message);
                return null;
            }
        }

        internal static BurningFireEmitter SpawnRoofFire(FireSize size, Transform parent, Vector3 localPosition, float scale)
        {
            try
            {
                if (parent == null || !EnsureHarvested())
                    return null;
                FireSize resolved;
                float fallbackScale;
                GameObject template = ResolveRoofFireTemplate(size, out resolved, out fallbackScale);
                if (template == null)
                    return null;
                return SpawnFromTemplate(template, "RoofFire_" + resolved, parent, localPosition, Mathf.Max(0.05f, scale * fallbackScale), -1f);
            }
            catch (Exception ex)
            {
                if (NOMansFirePlugin.Log != null)
                    NOMansFirePlugin.Log.LogWarning("NO Mans Fire: failed to spawn roof fire: " + ex.Message);
                return null;
            }
        }

        private static GameObject ResolveRoofFireTemplate(FireSize requested, out FireSize resolved, out float scaleFactor)
        {
            resolved = requested;
            scaleFactor = 1f;
            GameObject template;
            if (RoofFireTemplates.TryGetValue(requested, out template) && template != null)
                return template;
            FireSize[] order;
            float[] factors;
            switch (requested)
            {
                case FireSize.Small:
                    order = new[] { FireSize.Medium, FireSize.Large };
                    factors = new[] { 0.75f, 0.6f };
                    break;
                case FireSize.Medium:
                    order = new[] { FireSize.Large, FireSize.Small };
                    factors = new[] { 0.75f, 1.3f };
                    break;
                default:
                    order = new[] { FireSize.Medium, FireSize.Small };
                    factors = new[] { 1.3f, 1.7f };
                    break;
            }
            for (int i = 0; i < order.Length; i++)
            {
                if (RoofFireTemplates.TryGetValue(order[i], out template) && template != null)
                {
                    resolved = order[i];
                    scaleFactor = factors[i];
                    return template;
                }
            }
            return null;
        }

        internal static BurningFireEmitter SpawnWallFlames(Transform parent, Vector3 localPosition, float scale)
        {
            try
            {
                if (parent == null || !EnsureHarvested() || _wallFlamesTemplate == null)
                    return null;
                return SpawnFromTemplate(_wallFlamesTemplate, "WallFlames", parent, localPosition, Mathf.Max(0.05f, scale), -1f);
            }
            catch (Exception ex)
            {
                if (NOMansFirePlugin.Log != null)
                    NOMansFirePlugin.Log.LogWarning("NO Mans Fire: failed to spawn wall flames: " + ex.Message);
                return null;
            }
        }

        internal static BurningFireEmitter SpawnWallFire(Transform parent, Vector3 localPosition, Quaternion localRotation,
            float scale, int variant, float verticalScale)
        {
            try
            {
                if (parent == null || !EnsureHarvested())
                    return null;
                GameObject template = null;
                int count = _wallFireTemplates.Length;
                if (count > 0)
                {
                    int start = ((variant % count) + count) % count;
                    for (int i = 0; i < count; i++)
                    {
                        var candidate = _wallFireTemplates[(start + i) % count];
                        if (candidate != null)
                        {
                            template = candidate;
                            break;
                        }
                    }
                }
                if (template == null)
                    return null;
                float uniform = Mathf.Max(0.05f, scale);
                float vertical = Mathf.Max(0.5f, Mathf.Min(1.7f, verticalScale));
                Vector3 localScale = new Vector3(uniform, uniform * vertical, uniform);
                return SpawnFromTemplate(template, "WallFire", parent, localPosition, localRotation, localScale, -1f);
            }
            catch (Exception ex)
            {
                if (NOMansFirePlugin.Log != null)
                    NOMansFirePlugin.Log.LogWarning("NO Mans Fire: failed to spawn wall fire: " + ex.Message);
                return null;
            }
        }

        internal static BurningFireEmitter SpawnCoreFire(Transform parent, Vector3 localPosition, float scale, int variant)
        {
            try
            {
                if (parent == null || !EnsureHarvested())
                    return null;
                GameObject template = ResolveVariantTemplate(_coreFireTemplates, variant);
                if (template == null)
                    return null;
                return SpawnFromTemplate(template, "CoreFire", parent, localPosition, Mathf.Max(0.05f, scale), -1f);
            }
            catch (Exception ex)
            {
                if (NOMansFirePlugin.Log != null)
                    NOMansFirePlugin.Log.LogWarning("NO Mans Fire: failed to spawn core fire: " + ex.Message);
                return null;
            }
        }

        internal static BurningFireEmitter SpawnRoofFirebed(Transform parent, Vector3 localPosition, Quaternion localRotation,
            float scale, int variant)
        {
            try
            {
                if (parent == null || !EnsureHarvested())
                    return null;
                GameObject template = ResolveVariantTemplate(_roofFirebedTemplates, variant);
                if (template == null)
                    return null;
                float uniform = Mathf.Max(0.05f, scale);
                return SpawnFromTemplate(template, "RoofFirebed", parent, localPosition, localRotation,
                    Vector3.one * uniform, -1f);
            }
            catch (Exception ex)
            {
                if (NOMansFirePlugin.Log != null)
                    NOMansFirePlugin.Log.LogWarning("NO Mans Fire: failed to spawn roof firebed: " + ex.Message);
                return null;
            }
        }

        internal static Light CreateFireLight(Transform parent, Vector3 localPosition)
        {
            if (parent == null)
                return null;
            try
            {
                if (EnsureHarvested())
                {
                    var stock = GetStock(FireSize.Large);
                    if (stock != null)
                    {
                        var stockLights = stock.GetComponentsInChildren<Light>(true);
                        for (int i = 0; i < stockLights.Length; i++)
                        {
                            var refLight = stockLights[i];
                            if (refLight == null)
                                continue;
                            var clone = UnityEngine.Object.Instantiate(refLight.gameObject, parent, false);
                            clone.name = "NOMansFire_FireLight";
                            clone.transform.localPosition = localPosition;
                            clone.transform.localRotation = Quaternion.identity;
                            clone.transform.localScale = Vector3.one;
                            var light = clone.GetComponent<Light>();
                            if (light != null)
                            {
                                light.enabled = false;
                                light.shadows = LightShadows.None;
                                return light;
                            }
                            UnityEngine.Object.Destroy(clone);
                        }
                    }
                }
            }
            catch
            {
                // fall through to a plain Light
            }
            var go = new GameObject("NOMansFire_FireLight");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPosition;
            go.transform.localRotation = Quaternion.identity;
            var fallback = go.AddComponent<Light>();
            fallback.enabled = false;
            fallback.type = LightType.Point;
            fallback.color = new Color(1f, 0.43f, 0.26f, 1f);
            fallback.intensity = 60f;
            fallback.range = 100f;
            fallback.shadows = LightShadows.None;
            fallback.renderMode = LightRenderMode.ForcePixel;
            return fallback;
        }

        internal static BurningFireEmitter SpawnEmbers(Transform parent, Vector3 localPosition, float scale)
        {
            try
            {
                if (parent == null || !EnsureHarvested() || _embersTemplate == null)
                    return null;
                return SpawnFromTemplate(_embersTemplate, "Embers", parent, localPosition, Mathf.Max(0.05f, scale), -1f);
            }
            catch (Exception ex)
            {
                if (NOMansFirePlugin.Log != null)
                    NOMansFirePlugin.Log.LogWarning("NO Mans Fire: failed to spawn embers: " + ex.Message);
                return null;
            }
        }

        private static GameObject ResolveVariantTemplate(GameObject[] templates, int variant)
        {
            if (templates == null || templates.Length == 0)
                return null;
            int count = templates.Length;
            int start = ((variant % count) + count) % count;
            for (int i = 0; i < count; i++)
            {
                var template = templates[(start + i) % count];
                if (template != null)
                    return template;
            }
            return null;
        }

        internal static BurningFireEmitter SpawnSmokeColumn(SmokeLevel level, HeightTier tier, Transform parent, Vector3 localPosition, float scale, int variant)
        {
            try
            {
                if (parent == null || !EnsureHarvested())
                    return null;
                GameObject template;
                if (!SmokeTemplates.TryGetValue(SmokeKey(level, tier, variant), out template) || template == null)
                {
                    // Fall back to the classic variant if a variant failed to build.
                    if (!SmokeTemplates.TryGetValue(SmokeKey(level, tier, 0), out template) || template == null)
                        return null;
                }
                return SpawnFromTemplate(template, "Smoke_" + level, parent, localPosition, Mathf.Max(0.05f, scale), -1f);
            }
            catch (Exception ex)
            {
                if (NOMansFirePlugin.Log != null)
                    NOMansFirePlugin.Log.LogWarning("NO Mans Fire: failed to spawn smoke column: " + ex.Message);
                return null;
            }
        }

        private static BurningFireEmitter SpawnFromTemplate(GameObject template, string label, Transform parent, Vector3 localPosition, float scale, float durationSeconds)
        {
            return SpawnFromTemplate(template, label, parent, localPosition, Quaternion.identity, Vector3.one * scale, durationSeconds);
        }

        private static BurningFireEmitter SpawnFromTemplate(GameObject template, string label, Transform parent, Vector3 localPosition, Quaternion localRotation, Vector3 localScale, float durationSeconds)
        {
            var holder = new GameObject("NOMansFire_" + label);
            holder.transform.SetParent(parent, false);
            holder.transform.localPosition = localPosition;
            holder.transform.localRotation = localRotation;
            holder.transform.localScale = localScale;

            var fire = UnityEngine.Object.Instantiate(template, holder.transform, false);
            fire.name = label + "_Visual";
            fire.transform.localPosition = Vector3.zero;
            fire.transform.localRotation = Quaternion.identity;
            fire.transform.localScale = Vector3.one;

            var emitter = holder.AddComponent<BurningFireEmitter>();
            float lightScale = Mathf.Max(Mathf.Abs(localScale.x), Mathf.Max(Mathf.Abs(localScale.y), Mathf.Abs(localScale.z)));
            emitter.Initialize(lightScale, durationSeconds);
            return emitter;
        }

        private static GameObject ResolveTemplate(FireSize requested, out FireSize resolved, out float scaleFactor)
        {
            return ResolveTemplateFrom(Templates, requested, out resolved, out scaleFactor);
        }

        private static GameObject ResolveFullFireTemplate(FireSize requested, out FireSize resolved, out float scaleFactor)
        {
            return ResolveTemplateFrom(FullFireTemplates, requested, out resolved, out scaleFactor);
        }

        private static GameObject ResolveTemplateFrom(Dictionary<FireSize, GameObject> source, FireSize requested,
            out FireSize resolved, out float scaleFactor)
        {
            resolved = requested;
            scaleFactor = 1f;
            GameObject template;
            if (source.TryGetValue(requested, out template) && template != null)
                return template;

            // Fallback order with rough visual-size compensation.
            FireSize[] order;
            float[] factors;
            switch (requested)
            {
                case FireSize.Tiny:
                    order = new[] { FireSize.Small };
                    factors = new[] { 0.7f };
                    break;
                case FireSize.Small:
                    order = new[] { FireSize.Tiny, FireSize.Medium };
                    factors = new[] { 1.5f, 0.75f };
                    break;
                case FireSize.Medium:
                    order = new[] { FireSize.UpperMedium, FireSize.Small, FireSize.Large };
                    factors = new[] { 0.82f, 1.25f, 0.7f };
                    break;
                case FireSize.UpperMedium:
                    order = new[] { FireSize.Medium, FireSize.Small, FireSize.Large };
                    factors = new[] { 1.2f, 1.6f, 0.8f };
                    break;
                default:
                    order = new[] { FireSize.UpperMedium, FireSize.Medium, FireSize.Small, FireSize.Tiny };
                    factors = new[] { 1.2f, 1.5f, 1.8f, 2.4f };
                    break;
            }
            for (int i = 0; i < order.Length; i++)
            {
                if (source.TryGetValue(order[i], out template) && template != null)
                {
                    resolved = order[i];
                    scaleFactor = factors[i];
                    return template;
                }
            }
            return null;
        }
    }
}
