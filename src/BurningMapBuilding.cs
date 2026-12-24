using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace NOMansFire
{
    /// <summary>
    /// Singleplayer-only fire controller for vanilla map city buildings (MapBuilding).
    /// Created lazily on first ignition (damage threshold or World on Fire), so idle map buildings cost nothing.
    /// </summary>
    public sealed class BurningMapBuilding : MonoBehaviour
    {
        private static readonly FieldInfo HitPointsField =
            typeof(MapBuilding).GetField("hitPoints", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BuildingSetField =
            typeof(MapBuilding).GetField("buildingSet", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo IndexField =
            typeof(MapBuilding).GetField("index", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo MainCollapserField =
            typeof(FragmentManager).GetField("mainCollapser", BindingFlags.Instance | BindingFlags.NonPublic);

        private const int MaxAnchorSpawnsPerFrame = 3;
        private const int MaxGlobalSpawnsPerFrame = 10;
        private static int _spawnBudgetFrame = -1;
        private static int _spawnBudgetUsed;

        private readonly HashSet<IDamageable> _heatHits = new HashSet<IDamageable>();
        private readonly List<int> _pendingAnchors = new List<int>();

        private MapBuilding _mapBuilding;
        private MapBuildingFirePlan _plan;
        private MapBuildingSet _networkSet;
        private int _networkIndex = -1;
        private string _key;
        private BurningFireEmitter[] _emitters;
        private int[] _wallOrdinal;
        private int[] _coreOrdinal;
        private int _primaryRoofIndex = -1;
        private int _primaryWallIndex = -1;
        private FireLodTier _lodTier = FireLodTier.Full;
        private FireLodTier _requestedLodTier = FireLodTier.Full;
        private bool _embersEnabled = true;
        private Light _fireLight;
        private bool _fireLightGranted;
        private float _lightBaseIntensity;
        private float _lightSeed;
        private Vector3 _lightLocalPos;
        private float _lastScreenRadius;
        private bool _initialized;
        private bool _visualOnly;
        private bool _dead;
        private int _stage;
        private int _forcedStage;
        private float _tickTimer;
        private float _retryTimer;
        private bool _eventErrorLogged;
        private bool _updateErrorLogged;

        internal int CurrentStage { get { return _stage; } }
        internal bool IsDead { get { return _dead; } }
        internal bool IsInitialized { get { return _initialized; } }
        internal bool IsVisualOnly { get { return _visualOnly; } }
        internal bool HasActiveFire { get { return _initialized && !_dead && _stage > 0; } }
        internal float LodScreenRadius { get { return _lastScreenRadius; } }
        internal FireLodTier CurrentLodTier { get { return _lodTier; } }
        internal bool FireLightGranted { get { return _fireLightGranted; } }

        internal static bool ReflectionAvailable
        {
            get { return HitPointsField != null && BuildingSetField != null; }
        }

        internal static float ReadHitPoints(MapBuilding building)
        {
            if (building == null || HitPointsField == null)
                return float.NaN;
            try
            {
                object value = HitPointsField.GetValue(building);
                return value is float ? (float)value : float.NaN;
            }
            catch
            {
                return float.NaN;
            }
        }

        internal static bool HasAssignedBuildingSet(MapBuilding building)
        {
            if (building == null || BuildingSetField == null)
                return false;
            try
            {
                return BuildingSetField.GetValue(building) != null;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Server/singleplayer authoritative controller (burns HP, pulses heat, publishes stages).</summary>
        internal static BurningMapBuilding GetOrCreate(MapBuilding building)
        {
            return GetOrCreateInternal(building, false);
        }

        /// <summary>Remote-client visual-only controller driven by synchronized fire stages.</summary>
        internal static BurningMapBuilding GetOrCreateVisual(MapBuilding building)
        {
            return GetOrCreateInternal(building, true);
        }

        private static BurningMapBuilding GetOrCreateInternal(MapBuilding building, bool visualOnly)
        {
            if (building == null || !ReflectionAvailable)
                return null;
            var existing = building.GetComponent<BurningMapBuilding>();
            if (existing != null)
                return existing.IsInitialized ? existing : null;
            if (!visualOnly && NOMansFirePlugin.IsMultiplayer() && !NOMansFirePlugin.IsServerAuthority())
                return null;
            if (!MapBuildingFirePlans.IsSupportedName(building.name) || !HasAssignedBuildingSet(building))
                return null;
            var plan = MapBuildingFirePlans.TryBuild(building);
            if (plan == null)
                return null;
            try
            {
                var controller = building.gameObject.AddComponent<BurningMapBuilding>();
                controller.Initialize(building, plan, visualOnly);
                return controller.IsInitialized ? controller : null;
            }
            catch (Exception ex)
            {
                NOMansFirePlugin.LogErrorOnce(false, "create map-building controller on " + building.name, ex);
                return null;
            }
        }

        private void Initialize(MapBuilding building, MapBuildingFirePlan plan, bool visualOnly)
        {
            _mapBuilding = building;
            _plan = plan;
            _visualOnly = visualOnly;
            _key = MapBuildingFirePlans.NormalizeName(building.name);
            try
            {
                _networkSet = BuildingSetField != null ? BuildingSetField.GetValue(building) as MapBuildingSet : null;
                if (IndexField != null)
                {
                    object indexValue = IndexField.GetValue(building);
                    if (indexValue is int)
                        _networkIndex = (int)indexValue;
                }
            }
            catch
            {
                _networkSet = null;
                _networkIndex = -1;
            }
            _emitters = new BurningFireEmitter[plan.Anchors.Length];
            _wallOrdinal = new int[plan.Anchors.Length];
            _coreOrdinal = new int[plan.Anchors.Length];
            int wallOrdinal = 0;
            int coreOrdinal = 0;
            _primaryRoofIndex = -1;
            for (int i = 0; i < plan.Anchors.Length; i++)
            {
                var kind = plan.Anchors[i].Kind;
                _wallOrdinal[i] = kind == MapFireAnchorKind.WallFlames ? wallOrdinal++ : -1;
                _coreOrdinal[i] = kind == MapFireAnchorKind.CoreFire ? coreOrdinal++ : -1;
                if (kind == MapFireAnchorKind.FullFire && _primaryRoofIndex < 0)
                    _primaryRoofIndex = i;
                if (kind == MapFireAnchorKind.WallFlames && _primaryWallIndex < 0)
                    _primaryWallIndex = i;
            }
            _retryTimer = 1.5f;
            _lodTier = FireLodTier.Full;
            _lightSeed = 3.17f + Mathf.Abs(GetInstanceID() % 997) * 0.137f;
            _initialized = true;
            MapFireLod.Register(this);
            var cfg = NOMansFirePlugin.ModConfig;
            _embersEnabled = cfg == null || cfg.MapEmbersEnabled == null || cfg.MapEmbersEnabled.Value;
            if (cfg != null && cfg.DebugLogging.Value)
                NOMansFirePlugin.Log.LogInfo("NO Mans Fire: [map:" + _key + "] controller ready (" + plan.Describe() + ")");
        }

        /// <summary>Called by the MapBuilding.TakeDamage Harmony postfix on the authority peer.</summary>
        internal void OnObservedDamage()
        {
            try
            {
                if (!_initialized || _dead || _visualOnly || _mapBuilding == null)
                    return;
                var cfg = NOMansFirePlugin.ModConfig;
                if (cfg == null || !cfg.Enabled.Value || !cfg.MapBuildingsEnabled.Value)
                    return;
                float hp = ReadHitPoints(_mapBuilding);
                if (float.IsNaN(hp) || hp <= 0f)
                    return;
                RefreshStageFromHp(hp);
            }
            catch (Exception ex)
            {
                _eventErrorLogged = NOMansFirePlugin.LogErrorOnce(_eventErrorLogged, "map-building damage event on " + _key, ex);
            }
        }

        /// <summary>World on Fire: forces a fire stage without reducing HP. Burn-down then runs normally.</summary>
        internal bool SetWorldOnFireStage(int stage)
        {
            try
            {
                if (!_initialized || _dead || _visualOnly || _mapBuilding == null)
                    return false;
                var cfg = NOMansFirePlugin.ModConfig;
                if (cfg == null || !cfg.Enabled.Value || !cfg.MapBuildingsEnabled.Value)
                    return false;
                if (!NOMansFirePlugin.IsSinglePlayer())
                    return false;
                float hp = ReadHitPoints(_mapBuilding);
                if (float.IsNaN(hp) || hp <= 0f)
                    return false;
                _forcedStage = Mathf.Clamp(stage, 0, 3);
                RefreshStageFromHp(hp);
                return _stage > 0;
            }
            catch (Exception ex)
            {
                _eventErrorLogged = NOMansFirePlugin.LogErrorOnce(_eventErrorLogged, "map-building cosmetic ignition on " + _key, ex);
                return false;
            }
        }

        /// <summary>Clears any World on Fire forced stage and returns to damage-driven staging.</summary>
        internal void ResetForcedStage()
        {
            try
            {
                if (!_initialized || _dead)
                    return;
                if (_forcedStage == 0 && _stage > 0)
                    return;
                _forcedStage = 0;
                float hp = ReadHitPoints(_mapBuilding);
                if (float.IsNaN(hp) || hp <= 0f)
                    return;
                RefreshStageFromHp(hp);
            }
            catch (Exception ex)
            {
                _eventErrorLogged = NOMansFirePlugin.LogErrorOnce(_eventErrorLogged, "map-building forced-stage reset on " + _key, ex);
            }
        }

        private void RefreshStageFromHp(float hp)
        {
            var cfg = NOMansFirePlugin.ModConfig;
            if (cfg == null)
                return;
            int required;
            if (hp < cfg.MapThreshold3Hp) required = 3;
            else if (hp < cfg.MapThreshold2Hp) required = 2;
            else if (hp < cfg.MapThreshold1Hp) required = 1;
            else required = 0;
            int target = Mathf.Max(required, _forcedStage);
            if (target != _stage)
                SetStage(target);
        }

        /// <summary>Remote client: apply a synchronized visual stage without running authoritative simulation.</summary>
        internal void ApplyNetworkStage(int stage)
        {
            if (!_initialized || _dead || !_visualOnly || _mapBuilding == null)
                return;
            stage = Mathf.Clamp(stage, 0, 3);
            if (stage == _stage)
                return;
            _forcedStage = 0;
            SetStageInternal(stage, false);
        }

        private void SetStage(int newStage)
        {
            SetStageInternal(newStage, true);
        }

        private void SetStageInternal(int newStage, bool publish)
        {
            newStage = Mathf.Clamp(newStage, 0, 3);
            if (newStage == _stage)
                return;
            int oldStage = _stage;
            _stage = newStage;
            if (newStage > 0 && oldStage == 0)
            {
                _tickTimer = 1f + ((GetInstanceID() & 7) * 0.125f);
                _lodTier = FireLodTier.Full;
            }
            else if (newStage == 0)
            {
                _tickTimer = 0f;
                _pendingAnchors.Clear();
                _fireLightGranted = false;
                if (_fireLight != null)
                    _fireLight.enabled = false;
            }

            if (GameManager.ShowEffects && newStage > 0)
                UpdateLightForStage(newStage);

            // Only the current stage's smoke and ember emitters are allowed to exist (one of each per building).
            DestroyOutdatedStageEmitters(newStage);
            if (GameManager.ShowEffects)
            {
                UpdateStageEmitters(newStage);
                ApplyLodTier();
            }

            if (publish && !_visualOnly)
                MapFireNetwork.PublishStage(_networkSet, _networkIndex, newStage);
            FireSpreadManager.NotifyBurning(_mapBuilding, newStage);

            var cfg = NOMansFirePlugin.ModConfig;
            if (cfg != null && cfg.DebugLogging.Value)
                NOMansFirePlugin.Log.LogInfo("NO Mans Fire: [map:" + _key + "]" + (_visualOnly ? " (visual)" : "") +
                    " fire stage " + oldStage + " -> " + newStage);
        }

        private BurningFireEmitter SpawnAnchor(MapFireAnchor anchor)
        {
            if (_dead || anchor == null || _mapBuilding == null || _plan == null)
                return null;
            Transform parent = _mapBuilding.transform;
            switch (anchor.Kind)
            {
                case MapFireAnchorKind.FullFire:
                    var roofBed = FireTemplates.SpawnRoofFirebed(parent, anchor.LocalPosition, anchor.LocalRotation,
                        anchor.Scale, anchor.Variant);
                    if (roofBed != null)
                        return roofBed;
                    var roof = FireTemplates.SpawnRoofFire(anchor.Size, parent, anchor.LocalPosition, anchor.Scale);
                    if (roof == null)
                        roof = FireTemplates.Spawn(anchor.Size, parent, anchor.LocalPosition, anchor.Scale, -1f);
                    return roof;
                case MapFireAnchorKind.WallFlames:
                    var wall = FireTemplates.SpawnWallFire(parent, anchor.LocalPosition, anchor.LocalRotation,
                        anchor.Scale, anchor.Variant, anchor.VerticalScale);
                    if (wall == null)
                        wall = FireTemplates.SpawnWallFlames(parent, anchor.LocalPosition, anchor.Scale);
                    if (wall == null)
                        wall = FireTemplates.Spawn(FireSize.Small, parent, anchor.LocalPosition, Mathf.Max(0.4f, anchor.Scale * 0.65f), -1f);
                    return wall;
                case MapFireAnchorKind.CoreFire:
                    var core = FireTemplates.SpawnCoreFire(parent, anchor.LocalPosition, anchor.Scale, anchor.Variant);
                    if (core == null)
                        core = FireTemplates.SpawnRoofFire(FireSize.Large, parent, anchor.LocalPosition, Mathf.Max(0.4f, anchor.Scale * 0.75f));
                    if (core == null)
                        core = FireTemplates.Spawn(FireSize.Large, parent, anchor.LocalPosition, Mathf.Max(0.4f, anchor.Scale), -1f);
                    return core;
                case MapFireAnchorKind.SmokeLight:
                    return SpawnSmoke(SmokeLevel.Light, anchor);
                case MapFireAnchorKind.SmokeTall:
                    return SpawnSmoke(SmokeLevel.Tall, anchor);
                case MapFireAnchorKind.SmokeHeavy:
                    return SpawnSmoke(SmokeLevel.Heavy, anchor);
                case MapFireAnchorKind.Embers:
                    return _embersEnabled ? FireTemplates.SpawnEmbers(parent, anchor.LocalPosition, anchor.Scale) : null;
                default:
                    return null;
            }
        }

        private BurningFireEmitter SpawnSmoke(SmokeLevel level, MapFireAnchor anchor)
        {
            var emitter = FireTemplates.SpawnSmokeColumn(level, _plan.Tier, _mapBuilding.transform, anchor.LocalPosition,
                anchor.Scale, anchor.Variant);
            if (emitter == null)
            {
                // Fallback if derived smoke templates failed to build: use a stock full fire as the plume source.
                if (level == SmokeLevel.Light)
                    emitter = FireTemplates.Spawn(FireSize.Medium, _mapBuilding.transform, anchor.LocalPosition, 0.65f, -1f);
                else if (level == SmokeLevel.Tall)
                    emitter = FireTemplates.Spawn(FireSize.Large, _mapBuilding.transform, anchor.LocalPosition, 0.75f, -1f);
                else
                    emitter = FireTemplates.Spawn(FireSize.Large, _mapBuilding.transform, anchor.LocalPosition, 1.0f, -1f);
            }
            return emitter;
        }

        private static bool IsSmokeKind(MapFireAnchorKind kind)
        {
            return kind == MapFireAnchorKind.SmokeLight ||
                   kind == MapFireAnchorKind.SmokeTall ||
                   kind == MapFireAnchorKind.SmokeHeavy;
        }

        private static bool IsStageBoundKind(MapFireAnchorKind kind)
        {
            return IsSmokeKind(kind) || kind == MapFireAnchorKind.Embers;
        }

        private void DestroyOutdatedStageEmitters(int stage)
        {
            if (_plan == null || _emitters == null)
                return;
            for (int i = 0; i < _plan.Anchors.Length && i < _emitters.Length; i++)
            {
                if (!IsStageBoundKind(_plan.Anchors[i].Kind) || _plan.Anchors[i].Stage == stage)
                    continue;
                _pendingAnchors.Remove(i);
                if (_emitters[i] != null)
                {
                    Destroy(_emitters[i].gameObject);
                    _emitters[i] = null;
                }
            }
        }

        private void UpdateStageEmitters(int stage)
        {
            if (_emitters == null || _plan == null || _mapBuilding == null)
                return;
            for (int i = 0; i < _plan.Anchors.Length; i++)
            {
                var anchor = _plan.Anchors[i];
                if (IsStageBoundKind(anchor.Kind) && anchor.Stage != stage)
                {
                    _pendingAnchors.Remove(i);
                    if (_emitters[i] != null)
                    {
                        Destroy(_emitters[i].gameObject);
                        _emitters[i] = null;
                    }
                    continue;
                }
                if (anchor.Stage <= stage)
                {
                    if (anchor.Kind == MapFireAnchorKind.Embers && !_embersEnabled)
                        continue;
                    if (!ShouldEmitterBeActive(i, _lodTier))
                        continue;
                    if (_emitters[i] == null && !_pendingAnchors.Contains(i))
                        _pendingAnchors.Add(i);
                }
                else if (_emitters[i] != null)
                {
                    Destroy(_emitters[i].gameObject);
                    _emitters[i] = null;
                }
            }
        }

        private void EnsureActiveStageEmitters(int stage)
        {
            if (_emitters == null || _plan == null || _mapBuilding == null)
                return;
            for (int i = 0; i < _plan.Anchors.Length; i++)
            {
                var anchor = _plan.Anchors[i];
                if (IsStageBoundKind(anchor.Kind) && anchor.Stage != stage)
                {
                    _pendingAnchors.Remove(i);
                    if (_emitters[i] != null)
                    {
                        Destroy(_emitters[i].gameObject);
                        _emitters[i] = null;
                    }
                    continue;
                }
                if (anchor.Stage > stage || _emitters[i] != null || _pendingAnchors.Contains(i))
                    continue;
                if (anchor.Kind == MapFireAnchorKind.Embers && !_embersEnabled)
                    continue;
                if (!ShouldEmitterBeActive(i, _lodTier))
                    continue;
                _pendingAnchors.Add(i);
            }
        }

        private void DestroyEmberEmitters()
        {
            if (_plan == null || _emitters == null)
                return;
            for (int i = _pendingAnchors.Count - 1; i >= 0; i--)
            {
                int idx = _pendingAnchors[i];
                if (idx >= 0 && idx < _plan.Anchors.Length && _plan.Anchors[idx].Kind == MapFireAnchorKind.Embers)
                    _pendingAnchors.RemoveAt(i);
            }
            for (int i = 0; i < _emitters.Length && i < _plan.Anchors.Length; i++)
            {
                if (_plan.Anchors[i].Kind != MapFireAnchorKind.Embers || _emitters[i] == null)
                    continue;
                Destroy(_emitters[i].gameObject);
                _emitters[i] = null;
            }
        }

        private static bool TryConsumeSpawnBudget()
        {
            int frame = Time.frameCount;
            if (_spawnBudgetFrame != frame)
            {
                _spawnBudgetFrame = frame;
                _spawnBudgetUsed = 0;
            }
            if (_spawnBudgetUsed >= MaxGlobalSpawnsPerFrame)
                return false;
            _spawnBudgetUsed++;
            return true;
        }

        private void DrainPendingAnchors()
        {
            if (_dead)
            {
                _pendingAnchors.Clear();
                return;
            }
            if (_pendingAnchors.Count == 0 || _emitters == null || _plan == null || _mapBuilding == null)
                return;
            if (!GameManager.ShowEffects)
            {
                _pendingAnchors.Clear();
                return;
            }
            if (_lodTier == FireLodTier.Off)
                return;
            int spawned = 0;
            while (_pendingAnchors.Count > 0 && spawned < MaxAnchorSpawnsPerFrame)
            {
                int last = _pendingAnchors.Count - 1;
                int idx = _pendingAnchors[last];
                if (idx < 0 || idx >= _plan.Anchors.Length || _emitters[idx] != null)
                {
                    _pendingAnchors.RemoveAt(last);
                    continue;
                }
                var anchor = _plan.Anchors[idx];
                if (anchor.Stage > _stage || !ShouldEmitterBeActive(idx, _lodTier) ||
                    (anchor.Kind == MapFireAnchorKind.Embers && !_embersEnabled))
                {
                    _pendingAnchors.RemoveAt(last);
                    continue;
                }
                if (!TryConsumeSpawnBudget())
                    return;
                _pendingAnchors.RemoveAt(last);
                var emitter = SpawnAnchor(anchor);
                _emitters[idx] = emitter;
                if (emitter != null)
                {
                    ApplyEmitterLod(idx, emitter);
                    spawned++;
                }
            }
        }

        private void ClearStageEmitters()
        {
            _pendingAnchors.Clear();
            if (_emitters == null)
                return;
            for (int i = 0; i < _emitters.Length; i++)
            {
                if (_emitters[i] != null)
                {
                    Destroy(_emitters[i].gameObject);
                    _emitters[i] = null;
                }
            }
        }

        private void Update()
        {
            if (!_initialized || _dead || _mapBuilding == null)
                return;
            try
            {
                var cfg = NOMansFirePlugin.ModConfig;
                if (cfg == null)
                    return;
                if (!NOMansFirePlugin.IsGameplayState() || !cfg.Enabled.Value || !cfg.MapBuildingsEnabled.Value)
                {
                    _forcedStage = 0;
                    if (_stage > 0)
                        SetStage(0);
                    return;
                }
                if (_stage <= 0)
                    return;

                if (cfg.MapEmbersEnabled != null)
                {
                    bool embersNow = cfg.MapEmbersEnabled.Value;
                    if (embersNow != _embersEnabled)
                    {
                        _embersEnabled = embersNow;
                        if (!_embersEnabled)
                        {
                            DestroyEmberEmitters();
                        }
                        else if (GameManager.ShowEffects)
                        {
                            EnsureActiveStageEmitters(_stage);
                        }
                    }
                }

                UpdateFireLightFlicker();

                if (GameManager.ShowEffects)
                    DrainPendingAnchors();

                _retryTimer -= Time.deltaTime;
                if (_retryTimer <= 0f)
                {
                    _retryTimer = 1.5f;
                    if (GameManager.ShowEffects && _lodTier != FireLodTier.Off)
                        EnsureActiveStageEmitters(_stage);
                }

                if (_visualOnly || !NOMansFirePlugin.IsCityFireAuthority())
                    return;

                _tickTimer -= Time.deltaTime;
                if (_tickTimer > 0f)
                    return;
                _tickTimer += 1f;
                if (_tickTimer <= 0f)
                    _tickTimer = 1f;

                ServerTick();
            }
            catch (Exception ex)
            {
                _updateErrorLogged = NOMansFirePlugin.LogErrorOnce(_updateErrorLogged, "map-building update loop on " + _key, ex);
            }
        }

        private void ServerTick()
        {
            var cfg = NOMansFirePlugin.ModConfig;
            if (cfg == null || _mapBuilding == null || _dead || _visualOnly || _stage <= 0)
                return;
            if (!cfg.Enabled.Value || !cfg.MapBuildingsEnabled.Value)
                return;
            int stage = _stage;

            float burnDps = _plan.BurnDps * FireTuning.StageBurnFactor[stage] * Mathf.Max(0f, cfg.MapBurnRateMultiplier.Value);
            if (burnDps > 0f)
            {
                if (FireTuning.ApplyNormalizedFireDamage(_mapBuilding, burnDps) && (_dead || _mapBuilding == null))
                    return;
            }

            float heatDps = _plan.HeatDps * FireTuning.StageHeatFactor[stage] * Mathf.Max(0f, cfg.MapHeatDamageMultiplier.Value);
            float heatRadius = _plan.HeatRadius * FireTuning.StageHeatRadiusFactor[stage] * Mathf.Max(0f, cfg.MapHeatRadiusMultiplier.Value);
            if (heatDps > 0f && heatRadius > 0.01f)
            {
                Vector3 center = _mapBuilding.transform.TransformPoint(_plan.HeatOrigin);
                FireTuning.PulseHeatDamage(_mapBuilding, null, center, heatRadius, heatDps, _heatHits);
            }
        }

        // -----------------------------------------------------------------
        // Fire LOD (distance / screen visibility detail budget)
        // -----------------------------------------------------------------

        internal void EvaluateLod(Camera cam, Plane[] frustumPlanes)
        {
            _lastScreenRadius = 0f;
            _requestedLodTier = FireLodTier.Off;
            if (!_initialized || _dead || _mapBuilding == null || _plan == null || cam == null)
                return;
            if (_stage <= 0 || !GameManager.ShowEffects)
                return;

            Transform tr = _mapBuilding.transform;
            Vector3 lossy = tr.lossyScale;
            Vector3 absScale = new Vector3(Mathf.Abs(lossy.x), Mathf.Abs(lossy.y), Mathf.Abs(lossy.z));
            Vector3 worldCenter = tr.TransformPoint(_plan.BoundsCenter);
            Vector3 worldSize = Vector3.Scale(_plan.BoundsSize, absScale);
            Bounds bounds = new Bounds(worldCenter, worldSize);
            bounds.Expand(Mathf.Max(2f, Mathf.Max(worldSize.x, worldSize.z) * 0.15f));
            if (frustumPlanes != null && !GeometryUtility.TestPlanesAABB(frustumPlanes, bounds))
                return;

            float dist = Mathf.Max(1f, Vector3.Distance(cam.transform.position, worldCenter));
            float radius = Mathf.Max(1f, worldSize.magnitude * 0.5f);
            float halfFov = Mathf.Max(1f, cam.fieldOfView) * 0.5f * Mathf.Deg2Rad;
            float screenRadius = radius / (dist * Mathf.Tan(halfFov));
            if (screenRadius < 0.0001f)
                screenRadius = 0.0001f;
            _lastScreenRadius = screenRadius;
            _requestedLodTier = FireLodTier.Far;
        }

        internal void SetRequestedLodTier(FireLodTier tier)
        {
            _requestedLodTier = tier;
        }

        internal void ApplyRequestedLodTier()
        {
            if (!_initialized || _dead || _stage <= 0)
                return;
            SetLodTier(_requestedLodTier);
        }

        private void SetLodTier(FireLodTier tier)
        {
            if (tier == _lodTier)
                return;
            _lodTier = tier;
            if (tier == FireLodTier.Off)
                SetFireLightGranted(false);
            ApplyLodTier();
            if (tier != FireLodTier.Off && _stage > 0 && GameManager.ShowEffects)
                EnsureActiveStageEmitters(_stage);
        }

        private void ApplyLodTier()
        {
            if (_emitters == null || _plan == null)
                return;
            for (int i = 0; i < _emitters.Length && i < _plan.Anchors.Length; i++)
            {
                if (_emitters[i] != null)
                    ApplyEmitterLod(i, _emitters[i]);
            }
        }

        private bool ShouldEmitterBeActive(int index, FireLodTier tier)
        {
            if (_plan == null || index < 0 || index >= _plan.Anchors.Length)
                return false;
            var anchor = _plan.Anchors[index];
            var kind = anchor.Kind;
            if (IsStageBoundKind(kind))
                return tier != FireLodTier.Off && anchor.Stage == _stage;
            switch (tier)
            {
                case FireLodTier.Off:
                    return false;
                case FireLodTier.Full:
                    return true;
                case FireLodTier.Medium:
                    if (kind == MapFireAnchorKind.WallFlames)
                    {
                        int wallOrd = (_wallOrdinal != null && index < _wallOrdinal.Length) ? _wallOrdinal[index] : -1;
                        return wallOrd >= 0 && (wallOrd & 3) == 0;
                    }
                    if (kind == MapFireAnchorKind.CoreFire)
                    {
                        int coreOrd = (_coreOrdinal != null && index < _coreOrdinal.Length) ? _coreOrdinal[index] : 0;
                        return coreOrd < 2;
                    }
                    if (kind == MapFireAnchorKind.FullFire)
                        return index == _primaryRoofIndex && anchor.Stage <= _stage;
                    return false;
                default:
                    // Far: keep the primary roof firebed, or the primary wall fire when the building
                    // started as wall-only and its roof firebed has not started yet.
                    if (kind == MapFireAnchorKind.FullFire)
                        return index == _primaryRoofIndex && anchor.Stage <= _stage;
                    if (kind == MapFireAnchorKind.WallFlames)
                    {
                        bool roofActive = _primaryRoofIndex >= 0 && _plan.Anchors[_primaryRoofIndex].Stage <= _stage;
                        return !roofActive && index == _primaryWallIndex && anchor.Stage <= _stage;
                    }
                    return false;
            }
        }

        private void ApplyEmitterLod(int index, BurningFireEmitter emitter)
        {
            if (emitter == null)
                return;
            bool active = ShouldEmitterBeActive(index, _lodTier);
            emitter.SetLodActive(active);
        }

        // -----------------------------------------------------------------
        // Subtle fire light (globally budgeted by MapFireLod)
        // -----------------------------------------------------------------

        private void EnsureFireLight()
        {
            if (_fireLight != null || _mapBuilding == null)
                return;
            _fireLight = FireTemplates.CreateFireLight(_mapBuilding.transform, _lightLocalPos);
            if (_fireLight != null)
            {
                _fireLight.enabled = false;
                _fireLight.shadows = LightShadows.None;
                _fireLight.renderMode = LightRenderMode.ForcePixel;
            }
        }

        private void UpdateLightForStage(int stage)
        {
            if (_plan != null && _plan.LightPositions != null && stage >= 0 && stage < _plan.LightPositions.Length)
                _lightLocalPos = _plan.LightPositions[stage];
            if (_fireLightGranted)
                ApplyFireLightSettings(stage);
        }

        private void ApplyFireLightSettings(int stage)
        {
            if (_fireLight == null || _plan == null)
                return;
            float size = Mathf.Max(_plan.BoundsSize.x, _plan.BoundsSize.z);
            float range = Mathf.Clamp(Mathf.Max(_plan.RoofHeight * 0.45f, size * 1.4f), 32f, 90f);
            float baseIntensity = stage <= 1 ? 16f : (stage == 2 ? 26f : 38f);
            _lightBaseIntensity = baseIntensity * Mathf.Clamp(size / 34f, 0.8f, 1.3f);
            _fireLight.range = range;
            _fireLight.intensity = _lightBaseIntensity;
            _fireLight.transform.localPosition = _lightLocalPos;
        }

        internal void SetFireLightGranted(bool granted)
        {
            if (!granted)
            {
                bool wasOn = _fireLightGranted;
                _fireLightGranted = false;
                if (_fireLight != null)
                    _fireLight.enabled = false;
                if (wasOn)
                {
                    var offCfg = NOMansFirePlugin.ModConfig;
                    if (offCfg != null && offCfg.DebugLogging.Value && NOMansFirePlugin.Log != null)
                        NOMansFirePlugin.Log.LogInfo("NO Mans Fire: [map:" + _key + "] fire light OFF");
                }
                return;
            }
            if (!_initialized || _dead || _stage <= 0)
            {
                _fireLightGranted = false;
                if (_fireLight != null)
                    _fireLight.enabled = false;
                return;
            }
            bool wasGranted = _fireLightGranted;
            _fireLightGranted = true;
            EnsureFireLight();
            if (_fireLight == null)
                return;
            ApplyFireLightSettings(_stage);
            _fireLight.enabled = true;
            UpdateFireLightFlicker();
            var cfg = NOMansFirePlugin.ModConfig;
            if (!wasGranted && cfg != null && cfg.DebugLogging.Value && NOMansFirePlugin.Log != null)
                NOMansFirePlugin.Log.LogInfo("NO Mans Fire: [map:" + _key + "] fire light ON stage=" + _stage +
                    " intensity=" + _lightBaseIntensity.ToString("F1") + " range=" + _fireLight.range.ToString("F0"));
        }

        private void UpdateFireLightFlicker()
        {
            if (_fireLight == null || !_fireLight.enabled || _lightBaseIntensity <= 0f)
                return;
            float now = Time.timeSinceLevelLoad;
            float n = Mathf.PerlinNoise(_lightSeed + now * 2.7f, _lightSeed * 0.37f);
            _fireLight.intensity = _lightBaseIntensity * Mathf.Lerp(0.82f, 1.12f, n);
        }

        // -----------------------------------------------------------------
        // Destruction / collapse-following flames
        // -----------------------------------------------------------------

        private bool MayHaveCollapser()
        {
            if (string.IsNullOrEmpty(_key))
                return false;
            return _key.StartsWith("highrise", StringComparison.Ordinal) ||
                   _key.StartsWith("terminal", StringComparison.Ordinal) ||
                   _key.StartsWith("stadium", StringComparison.Ordinal);
        }

        private Transform FindCollapseTransform()
        {
            if (_mapBuilding == null || MainCollapserField == null)
                return null;
            Vector3 pos = _mapBuilding.transform.position;
            FragmentManager[] managers;
            try
            {
                managers = UnityEngine.Object.FindObjectsByType<FragmentManager>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            }
            catch
            {
                return null;
            }
            float bestSqr = 36f;
            FragmentManager best = null;
            for (int i = 0; i < managers.Length; i++)
            {
                var fm = managers[i];
                if (fm == null)
                    continue;
                float sqr = (fm.transform.position - pos).sqrMagnitude;
                if (sqr < bestSqr)
                {
                    bestSqr = sqr;
                    best = fm;
                }
            }
            if (best == null)
                return null;
            try
            {
                var collapser = MainCollapserField.GetValue(best) as Transform;
                if (collapser == null || !collapser.gameObject.activeInHierarchy)
                    return null;
                return collapser;
            }
            catch
            {
                return null;
            }
        }

        private int CarryFlamesToCollapser(Transform collapser)
        {
            if (collapser == null || _emitters == null || _plan == null)
                return 0;
            var carried = new List<BurningFireEmitter>();
            for (int i = 0; i < _emitters.Length && i < _plan.Anchors.Length; i++)
            {
                var emitter = _emitters[i];
                if (emitter == null)
                    continue;
                var kind = _plan.Anchors[i].Kind;
                if (kind != MapFireAnchorKind.FullFire &&
                    kind != MapFireAnchorKind.WallFlames &&
                    kind != MapFireAnchorKind.CoreFire)
                    continue; // smoke columns stay world-placed and are extinguished below
                if (!emitter.gameObject.activeSelf)
                    emitter.gameObject.SetActive(true);
                emitter.SetLodActive(true);
                emitter.transform.SetParent(collapser, true);
                _emitters[i] = null;
                carried.Add(emitter);
            }
            if (carried.Count == 0)
                return 0;
            Transform root = collapser.root != null ? collapser.root : collapser;
            var carry = root.GetComponent<BurningCollapseCarry>();
            if (carry == null)
                carry = root.gameObject.AddComponent<BurningCollapseCarry>();
            float duration = Mathf.Clamp(Mathf.Sqrt(2f * Mathf.Max(10f, _plan.RoofHeight) / 9f) + 1.5f, 2.5f, 10f);
            carry.Initialize(carried, duration);
            return carried.Count;
        }

        /// <summary>Called by the MapBuilding.Destruct Harmony postfix in singleplayer.</summary>
        internal void OnMapDestruct()
        {
            if (!_initialized || _dead)
                return;
            try
            {
                bool wasBurning = _stage > 0 || _forcedStage > 0;
                _dead = true;
                _forcedStage = 0;
                MapFireLod.Unregister(this);
                SetFireLightGranted(false);
                if (wasBurning && !_visualOnly && _stage > 0)
                    MapFireNetwork.PublishStage(_networkSet, _networkIndex, 0);
                FireSpreadManager.NotifyBurning(_mapBuilding, 0);
                int carried = 0;
                if (wasBurning && MayHaveCollapser())
                {
                    Transform collapser = FindCollapseTransform();
                    if (collapser != null)
                        carried = CarryFlamesToCollapser(collapser);
                }
                // ClearStageEmitters destroys remaining smoke columns and any flames that had no falling collapser.
                ClearStageEmitters();
                _stage = 0;
                var cfg = NOMansFirePlugin.ModConfig;
                if (cfg != null && cfg.DebugLogging.Value)
                    NOMansFirePlugin.Log.LogInfo("NO Mans Fire: [map:" + _key + "] destroyed (was burning=" + wasBurning +
                                                        ") - carriedFlames=" + carried + ", remaining fires extinguished");
            }
            catch (Exception ex)
            {
                _eventErrorLogged = NOMansFirePlugin.LogErrorOnce(_eventErrorLogged, "map-building destruction on " + _key, ex);
            }
        }

        private void OnDestroy()
        {
            _initialized = false;
            _dead = true;
            _forcedStage = 0;
            _stage = 0;
            MapFireLod.Unregister(this);
            ClearStageEmitters();
            // Flames carried onto a falling mainCollapser were detached from _emitters and are owned by
            // BurningCollapseCarry / the debris hierarchy.
        }
    }
}
