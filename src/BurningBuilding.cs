using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace NOMansFire
{
    /// <summary>
    /// Per-building fire controller for functional Building units. Attached on every peer by Harmony postfixes
    /// on Building.OnStartServer/OnStartClient. Visual fires derive from synced HP; only the server ticks damage.
    /// </summary>
    public sealed class BurningBuilding : MonoBehaviour
    {
        private static readonly FieldInfo CriticalPartField =
            typeof(UnitPart).GetField("criticalPart", BindingFlags.Instance | BindingFlags.NonPublic);

        private readonly List<UnitPart> _parts = new List<UnitPart>();
        private readonly List<BurningFireEmitter> _wreckEmitters = new List<BurningFireEmitter>();
        private readonly HashSet<IDamageable> _heatHits = new HashSet<IDamageable>();

        private Building _building;
        private BuildingFireProfile _profile;
        private string _key;
        private BurningFireEmitter[] _stageEmitters;
        private BurningFireEmitter _smokeEmitter;
        private int _smokeStage;
        private HeightTier _smokeTier = HeightTier.Low;
        private Vector3 _smokeLocalPos = new Vector3(0f, 2f, 0f);
        private float _smokeScale = 1f;
        private int _smokeVariant;
        private BurningFireEmitter _emberEmitter;
        private Vector3 _emberLocalPos = new Vector3(0f, 1.8f, 0f);
        private float _emberScale = 1f;
        private bool _active;
        private bool _wasDisabled;
        private int _stage;
        private float _tickTimer;
        private float _pollTimer;
        private float _retryTimer;
        private bool _tickErrorLogged;
        private bool _eventErrorLogged;
        private bool _updateErrorLogged;

        private void Awake()
        {
            try
            {
                _building = GetComponent<Building>();
                Initialize();
            }
            catch (Exception ex)
            {
                _active = false;
                if (NOMansFirePlugin.Log != null)
                    NOMansFirePlugin.Log.LogError("NO Mans Fire: failed to initialize building controller: " + ex);
            }
        }

        private void Initialize()
        {
            if (_building == null || !NOMansFirePlugin.IsGameplayState())
            {
                _active = false;
                return;
            }

            var definition = _building.definition;
            if (definition == null)
            {
                _active = false;
                return;
            }

            string key = definition.jsonKey;
            var cfg = NOMansFirePlugin.ModConfig;
            if (cfg != null && cfg.IsBuildingDisabled(key))
            {
                _active = false;
                return;
            }

            CollectParts();
            if (_parts.Count == 0)
            {
                _active = false;
                return;
            }

            BuildingFireProfile profile;
            if (!FireProfiles.TryGet(key, out profile))
            {
                profile = FireProfiles.GetOrCreateGeneric(key, _building.transform, _parts);
                if (profile == null)
                {
                    _active = false;
                    return;
                }
            }

            _profile = profile;
            _key = key;
            _stageEmitters = new BurningFireEmitter[profile.Anchors.Length];
            InitializeSmokeSetup(profile);

            _wasDisabled = _building.disabled;
            _pollTimer = 0.25f;
            _retryTimer = 1.5f;
            _active = true;

            if (NOMansFirePlugin.IsServerAuthority() && !_building.disabled)
                FireSpreadManager.RegisterBuilding(_building, this, key, profile.SpreadResistance);

            if (cfg != null && cfg.DebugLogging.Value)
                NOMansFirePlugin.Log.LogInfo("NO Mans Fire: tracking " + key + " (" + _parts.Count + " critical part(s)" +
                    (profile.IsGenerated ? ", generic profile)" : ")"));
        }

        internal int CurrentStage { get { return _stage; } }

        private void InitializeSmokeSetup(BuildingFireProfile profile)
        {
            bool hasAnchor = false;
            float highestY = 0f;
            Vector3 roof = _smokeLocalPos;
            float roofScale = 1f;
            if (profile != null && profile.Anchors != null)
            {
                FireAnchor best = null;
                for (int i = 0; i < profile.Anchors.Length; i++)
                {
                    var anchor = profile.Anchors[i];
                    if (anchor == null)
                        continue;
                    if (best == null || anchor.LocalPosition.y > best.LocalPosition.y)
                        best = anchor;
                }
                if (best != null)
                {
                    hasAnchor = true;
                    highestY = best.LocalPosition.y;
                    roof = best.LocalPosition + new Vector3(0f, 0.75f, 0f);
                    roofScale = Mathf.Clamp(best.Scale, 0.85f, 1.3f);
                }
            }
            float groundY = profile != null ? profile.HeatOrigin.y : 0f;
            float height = hasAnchor ? Mathf.Max(2f, highestY - groundY) : 2f;
            _smokeTier = height >= 45f ? HeightTier.High : (height >= 14f ? HeightTier.Mid : HeightTier.Low);
            _smokeLocalPos = roof;
            _smokeScale = roofScale;
            _emberLocalPos = roof - new Vector3(0f, 0.2f, 0f);
            _emberScale = Mathf.Clamp(roofScale * 1.15f, 0.85f, 1.5f);
            unchecked
            {
                int seed = (_key != null ? _key.GetHashCode() : 17) * 397;
                if (_building != null)
                    seed ^= _building.GetInstanceID();
                _smokeVariant = Mathf.Abs(seed % 3);
            }
        }

        private static SmokeLevel SmokeLevelForStage(int stage)
        {
            if (stage >= 3)
                return SmokeLevel.Heavy;
            if (stage == 2)
                return SmokeLevel.Tall;
            return SmokeLevel.Light;
        }

        private void SyncSmokeEmitter(int stage)
        {
            if (_building == null || stage <= 0 || !GameManager.ShowEffects || _building.disabled)
            {
                DestroySmokeEmitter();
                return;
            }
            if (_smokeStage != stage)
                DestroySmokeEmitter();
            if (_smokeEmitter != null)
                return;
            _smokeStage = stage;
            _smokeEmitter = FireTemplates.SpawnSmokeColumn(SmokeLevelForStage(stage), _smokeTier,
                _building.transform, _smokeLocalPos, _smokeScale, _smokeVariant);
        }

        private void DestroySmokeEmitter()
        {
            if (_smokeEmitter != null)
            {
                Destroy(_smokeEmitter.gameObject);
                _smokeEmitter = null;
            }
            _smokeStage = 0;
        }

        private void SyncEmberEmitter(int stage)
        {
            if (_building == null || stage <= 0 || !GameManager.ShowEffects || _building.disabled)
            {
                DestroyEmberEmitter();
                return;
            }
            if (_emberEmitter != null)
                return;
            _emberEmitter = FireTemplates.SpawnEmbers(_building.transform, _emberLocalPos, _emberScale);
        }

        private void DestroyEmberEmitter()
        {
            if (_emberEmitter != null)
            {
                Destroy(_emberEmitter.gameObject);
                _emberEmitter = null;
            }
        }

        internal void ApplySpreadDamage(float amount)
        {
            if (!_active || _building == null || _building.disabled || amount <= 0f)
                return;
            var part = FindLowestLivingCriticalPart();
            if (part == null)
                return;
            FireTuning.ApplyNormalizedFireDamage(part, amount);
        }

        private void CollectParts()
        {
            _parts.Clear();
            var lookup = _building.partLookup;
            if (lookup != null)
            {
                for (int i = 0; i < lookup.Count; i++)
                {
                    var part = lookup[i];
                    if (part != null && IsCriticalPart(part))
                        _parts.Add(part);
                }
            }
            if (_parts.Count == 0)
            {
                var all = _building.GetComponentsInChildren<UnitPart>(true);
                for (int i = 0; i < all.Length; i++)
                {
                    var part = all[i];
                    if (part != null && part.parentUnit == _building && IsCriticalPart(part))
                        _parts.Add(part);
                }
                if (_parts.Count == 0)
                {
                    for (int i = 0; i < all.Length; i++)
                    {
                        var part = all[i];
                        if (part != null && part.parentUnit == _building)
                            _parts.Add(part);
                    }
                }
            }
            for (int i = 0; i < _parts.Count; i++)
                _parts[i].onApplyDamage += OnPartDamaged;
        }

        private static bool IsCriticalPart(UnitPart part)
        {
            if (CriticalPartField == null)
                return true;
            try
            {
                object value = CriticalPartField.GetValue(part);
                return !(value is bool) || (bool)value;
            }
            catch
            {
                return true;
            }
        }

        private void OnDestroy()
        {
            try
            {
                for (int i = 0; i < _parts.Count; i++)
                {
                    var part = _parts[i];
                    if (part != null)
                        part.onApplyDamage -= OnPartDamaged;
                }
                _parts.Clear();
                ClearStageEmitters();
                FireSpreadManager.UnregisterBuilding(_building);
                // Wreck fires live under Datum.origin and are timed, so they are intentionally left to finish
                // when the building object itself is destroyed. They are removed explicitly on repair.
            }
            catch (Exception ex)
            {
                if (NOMansFirePlugin.Log != null)
                    NOMansFirePlugin.Log.LogWarning("NO Mans Fire: OnDestroy cleanup warning: " + ex.Message);
            }
        }

        private void OnPartDamaged(UnitPart.OnApplyDamage damage)
        {
            try
            {
                if (!_active || _building == null)
                    return;
                var cfg = NOMansFirePlugin.ModConfig;
                if (cfg == null || !cfg.Enabled.Value || cfg.IsBuildingDisabled(_key))
                    return;
                if (_building.disabled)
                    return;
                RefreshStageFromHealth();
            }
            catch (Exception ex)
            {
                _eventErrorLogged = NOMansFirePlugin.LogErrorOnce(_eventErrorLogged, "damage event on " + _key, ex);
            }
        }

        /// <summary>Called by the Building.UnitDisabled Harmony postfix on every peer.</summary>
        public void OnUnitDisabledChanged(bool disabledNow)
        {
            if (!_active || _building == null)
                return;
            try
            {
                HandleUnitDisabledChanged(disabledNow);
            }
            catch (Exception ex)
            {
                _eventErrorLogged = NOMansFirePlugin.LogErrorOnce(_eventErrorLogged, "disabled transition on " + _key, ex);
            }
        }

        private void HandleUnitDisabledChanged(bool disabledNow)
        {
            var cfg = NOMansFirePlugin.ModConfig;
            if (disabledNow)
            {
                if (_wasDisabled)
                    return;
                _wasDisabled = true;
                bool wasBurning = _stage > 0;
                _stage = 0;
                _tickTimer = 0f;
                ClearStageEmitters();
                FireSpreadManager.UnregisterBuilding(_building);
                if (cfg != null && cfg.Enabled.Value)
                    TrySpawnWreckFire();
                if (cfg != null && cfg.DebugLogging.Value)
                    NOMansFirePlugin.Log.LogInfo("NO Mans Fire: " + _key + " destroyed (was burning=" + wasBurning + ")");
            }
            else
            {
                if (!_wasDisabled)
                    return;
                _wasDisabled = false;
                _stage = 0;
                _tickTimer = 0f;
                ClearStageEmitters();
                ClearWreckEmitters();
                if (NOMansFirePlugin.IsServerAuthority() && _profile != null && !_building.disabled)
                    FireSpreadManager.RegisterBuilding(_building, this, _key, _profile.SpreadResistance);
                _pollTimer = 0.25f;
                _retryTimer = 1.5f;
                if (cfg != null && cfg.DebugLogging.Value)
                    NOMansFirePlugin.Log.LogInfo("NO Mans Fire: " + _key + " repaired/extinguished");
            }
        }

        private void Update()
        {
            if (!_active || _building == null)
                return;
            try
            {
                UpdateInner();
            }
            catch (Exception ex)
            {
                _updateErrorLogged = NOMansFirePlugin.LogErrorOnce(_updateErrorLogged, "update loop on " + _key, ex);
            }
        }

        private void UpdateInner()
        {
            var cfg = NOMansFirePlugin.ModConfig;
            if (cfg == null)
                return;

            if (_building.disabled != _wasDisabled)
                OnUnitDisabledChanged(_building.disabled);

            if (!cfg.Enabled.Value || cfg.IsBuildingDisabled(_key))
            {
                if (_stage > 0)
                    SetStage(0);
                return;
            }

            if (_building.disabled)
                return;

            _pollTimer -= Time.deltaTime;
            if (_pollTimer <= 0f)
            {
                _pollTimer = 0.25f;
                // Catches partial repairs/heals that do not raise an onApplyDamage event.
                RefreshStageFromHealth();
            }

            _retryTimer -= Time.deltaTime;
            if (_retryTimer <= 0f && _stage > 0)
            {
                _retryTimer = 1.5f;
                if (GameManager.ShowEffects)
                    EnsureActiveStageEmitters(_stage);
            }

            if (_stage <= 0 || !_building.IsServer)
                return;

            _tickTimer -= Time.deltaTime;
            if (_tickTimer > 0f)
                return;
            _tickTimer += 1f;
            if (_tickTimer <= 0f)
                _tickTimer = 1f;

            try
            {
                ServerTick();
            }
            catch (Exception ex)
            {
                _tickErrorLogged = NOMansFirePlugin.LogErrorOnce(_tickErrorLogged, "burn tick on " + _key, ex);
            }
        }

        private void RefreshStageFromHealth()
        {
            if (_building == null || _building.disabled)
                return;
            float lowest = GetLowestCriticalHp();
            int desired = ComputeStage(lowest);
            if (desired != _stage)
                SetStage(desired);
        }

        private float GetLowestCriticalHp()
        {
            float lowest = float.MaxValue;
            for (int i = 0; i < _parts.Count; i++)
            {
                var part = _parts[i];
                if (part != null && part.hitPoints < lowest)
                    lowest = part.hitPoints;
            }
            return lowest;
        }

        private UnitPart FindLowestLivingCriticalPart()
        {
            UnitPart best = null;
            float lowest = float.MaxValue;
            for (int i = 0; i < _parts.Count; i++)
            {
                var part = _parts[i];
                if (part == null || part.hitPoints <= 0f)
                    continue;
                if (part.hitPoints < lowest)
                {
                    lowest = part.hitPoints;
                    best = part;
                }
            }
            return best;
        }

        private int ComputeStage(float hp)
        {
            var cfg = NOMansFirePlugin.ModConfig;
            if (cfg == null || hp == float.MaxValue)
                return 0;
            if (hp < cfg.Threshold3Hp) return 3;
            if (hp < cfg.Threshold2Hp) return 2;
            if (hp < cfg.Threshold1Hp) return 1;
            return 0;
        }

        private void SetStage(int newStage)
        {
            newStage = Mathf.Clamp(newStage, 0, 3);
            if (newStage == _stage)
                return;

            int oldStage = _stage;
            _stage = newStage;

            if (newStage > 0 && oldStage == 0)
            {
                // Stagger first burn ticks slightly so many burning buildings do not all RPC on the same frame.
                _tickTimer = 1f + ((_building.GetInstanceID() & 7) * 0.125f);
            }
            else if (newStage == 0)
            {
                _tickTimer = 0f;
            }

            if (GameManager.ShowEffects)
                UpdateStageEmitters(newStage);
            SyncSmokeEmitter(newStage);
            SyncEmberEmitter(newStage);

            FireSpreadManager.NotifyBurning(_building, newStage);

            var cfg = NOMansFirePlugin.ModConfig;
            if (cfg != null && cfg.DebugLogging.Value)
                NOMansFirePlugin.Log.LogInfo("NO Mans Fire: " + _key + " fire stage " + oldStage + " -> " + newStage);
        }

        private void UpdateStageEmitters(int stage)
        {
            if (_stageEmitters == null || _profile == null)
                return;
            for (int i = 0; i < _profile.Anchors.Length; i++)
            {
                var anchor = _profile.Anchors[i];
                if (anchor.Stage <= stage)
                {
                    if (_stageEmitters[i] == null)
                    {
                        _stageEmitters[i] = FireTemplates.Spawn(
                            anchor.Size, _building.transform, anchor.LocalPosition, anchor.Scale, -1f);
                    }
                }
                else if (_stageEmitters[i] != null)
                {
                    Destroy(_stageEmitters[i].gameObject);
                    _stageEmitters[i] = null;
                }
            }
        }

        private void EnsureActiveStageEmitters(int stage)
        {
            if (_stageEmitters == null || _profile == null)
                return;
            for (int i = 0; i < _profile.Anchors.Length; i++)
            {
                if (_profile.Anchors[i].Stage <= stage && _stageEmitters[i] == null)
                {
                    _stageEmitters[i] = FireTemplates.Spawn(
                        _profile.Anchors[i].Size, _building.transform, _profile.Anchors[i].LocalPosition, _profile.Anchors[i].Scale, -1f);
                }
            }
            SyncSmokeEmitter(stage);
            SyncEmberEmitter(stage);
        }

        private void ClearStageEmitters()
        {
            DestroySmokeEmitter();
            DestroyEmberEmitter();
            if (_stageEmitters == null)
                return;
            for (int i = 0; i < _stageEmitters.Length; i++)
            {
                if (_stageEmitters[i] != null)
                {
                    Destroy(_stageEmitters[i].gameObject);
                    _stageEmitters[i] = null;
                }
            }
        }

        private void ClearWreckEmitters()
        {
            for (int i = 0; i < _wreckEmitters.Count; i++)
            {
                var emitter = _wreckEmitters[i];
                if (emitter != null)
                    Destroy(emitter.gameObject);
            }
            _wreckEmitters.Clear();
        }

        private void TrySpawnWreckFire()
        {
            if (_profile == null || _profile.Wreck == null || _building == null)
                return;
            var cfg = NOMansFirePlugin.ModConfig;
            if (cfg == null || !cfg.Enabled.Value || !cfg.EnableWreckFires.Value)
                return;
            if (!GameManager.ShowEffects)
                return;

            Transform origin = Datum.origin;
            if (origin == null)
                return;

            Vector3 worldPos = _building.transform.TransformPoint(_profile.Wreck.LocalPosition);
            Vector3 localPos = origin.InverseTransformPoint(worldPos);
            float duration = Mathf.Max(1f, _profile.Wreck.DurationSeconds * Mathf.Max(0.1f, cfg.WreckFireDurationMultiplier.Value));
            var emitter = FireTemplates.Spawn(_profile.Wreck.Size, origin, localPos, _profile.Wreck.Scale, duration);
            if (emitter != null)
                _wreckEmitters.Add(emitter);
        }

        // -----------------------------------------------------------------
        // Server-authoritative damage
        // -----------------------------------------------------------------

        private void ServerTick()
        {
            var cfg = NOMansFirePlugin.ModConfig;
            if (cfg == null || _building == null || _building.disabled || _stage <= 0)
                return;
            if (!_building.IsServer || !cfg.Enabled.Value || cfg.IsBuildingDisabled(_key))
                return;

            int stage = _stage;

            float burnDps = _profile.BurnDps * FireTuning.StageBurnFactor[stage] * Mathf.Max(0f, cfg.BurnRateMultiplier.Value);
            if (burnDps > 0f)
            {
                UnitPart target = FindLowestLivingCriticalPart();
                if (target != null)
                    FireTuning.ApplyNormalizedFireDamage(target, burnDps);
            }

            if (_building.disabled)
                return;

            float heatDps = _profile.HeatDps * FireTuning.StageHeatFactor[stage] * Mathf.Max(0f, cfg.HeatDamageMultiplier.Value);
            float heatRadius = _profile.HeatRadius * FireTuning.StageHeatRadiusFactor[stage] * Mathf.Max(0f, cfg.HeatRadiusMultiplier.Value);
            if (heatDps > 0f && heatRadius > 0.01f)
            {
                Vector3 center = _building.transform.TransformPoint(_profile.HeatOrigin);
                FireTuning.PulseHeatDamage(null, _building, center, heatRadius, heatDps, _heatHits);
            }
        }
    }
}
