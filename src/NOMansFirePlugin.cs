using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using NuclearOption.Networking;
using UnityEngine;

namespace NOMansFire
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class NOMansFirePlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.nomansfire.plugin";
        public const string PluginName = "NO Mans Fire";
        public const string PluginVersion = "0.6.1";

        internal static ManualLogSource Log;
        internal static BurningConfig ModConfig;

        private sealed class WorldOnFireCandidate
        {
            public MapBuilding Building;
            public int Priority;
            public float SqrDistance;
        }

        private sealed class WorldOnFireEntry
        {
            public int Id;
            public MapBuilding Building;
            public BurningMapBuilding Controller;
            public int TargetStage;
            public bool Failed;
        }

        private sealed class PendingMapIgnition
        {
            public MapBuilding Building;
            public int Id;
        }

        private const int MaxDeferredMapIgnitionsPerFrame = 4;
        private const int MaxDeferredWorldOnFirePerFrame = 4;
        private static readonly List<PendingMapIgnition> PendingMapIgnitions = new List<PendingMapIgnition>();
        private static readonly HashSet<int> PendingMapIgnitionIds = new HashSet<int>();
        private static int _ignitionProcessFrame = -1;
        private static int _ignitionProcessed;

        private readonly List<WorldOnFireCandidate> _worldOnFireCandidates = new List<WorldOnFireCandidate>();
        private readonly List<WorldOnFireEntry> _worldOnFireEntries = new List<WorldOnFireEntry>();
        private readonly Queue<WorldOnFireEntry> _pendingWorldOnFireEntries = new Queue<WorldOnFireEntry>();
        private readonly HashSet<int> _worldOnFireEntryIds = new HashSet<int>();
        private int _worldOnFireProcessFrame = -1;
        private int _worldOnFireProcessed;
        private int _worldOnFireStage;

        private Harmony _harmony;
        private static int _attachFailureLogs;
        private static bool _heatErrorLogged;
        private static bool _updateErrorLogged;
        private static bool _mapDamageErrorLogged;
        private static bool _mapDestructErrorLogged;

        private void Awake()
        {
            Log = Logger;
            ModConfig = new BurningConfig(base.Config);
            _harmony = new Harmony(PluginGuid);
            _harmony.PatchAll(typeof(NOMansFirePlugin).Assembly);
            Log.LogInfo(PluginName + " " + PluginVersion + " loaded (" + FireProfiles.AllCount +
                        " flammable building profiles; map city fires synced in multiplayer; World on Fire singleplayer-only).");
        }

        private void OnDestroy()
        {
            if (_harmony != null)
            {
                _harmony.UnpatchSelf();
                _harmony = null;
            }
            if (ModConfig != null)
            {
                ModConfig.Dispose();
                ModConfig = null;
            }
            FireTemplates.Cleanup();
        }

        private void Update()
        {
            try
            {
                if (!IsGameplayState())
                {
                    ClearPendingMapIgnitions();
                    ResetWorldOnFireCycle();
                    MapFireNetwork.ResetSceneState();
                    FireSpreadManager.Reset();
                    return;
                }

                // Pre-harvest fire templates during gameplay start so first ignition does not hitch.
                if (GameManager.ShowEffects && !FireTemplates.IsHarvested)
                    FireTemplates.EnsureHarvested();

                var cfg = ModConfig;
                bool singleplayer = IsSinglePlayer();
                if (singleplayer)
                {
                    MapFireLod.Tick();
                    ProcessPendingMapIgnitions();
                    if (cfg == null || !cfg.Enabled.Value || !cfg.MapBuildingsEnabled.Value)
                    {
                        ClearPendingMapIgnitions();
                        ResetWorldOnFireCycle();
                        return;
                    }
                    ProcessPendingWorldOnFireEntries();
                    FireSpreadManager.Tick();
                    if (!cfg.WorldOnFireEnabled.Value)
                        return;
                    if (ShortcutPressed(cfg.WorldOnFireHotkey.Value))
                        HandleWorldOnFirePress(cfg);
                    return;
                }

                // Multiplayer: World on Fire is strictly disabled. City fires are server-authoritative and
                // synced through MapBuildingSet.
                ResetWorldOnFireCycle();
                MapFireLod.Tick();
                if (IsServerAuthority())
                {
                    ProcessPendingMapIgnitions();
                    if (cfg == null || !cfg.Enabled.Value || !cfg.MapBuildingsEnabled.Value)
                        ClearPendingMapIgnitions();
                    else
                        FireSpreadManager.Tick();
                    MapFireNetwork.FlushServerStages();
                }
                else
                {
                    ClearPendingMapIgnitions();
                    if (cfg != null && cfg.Enabled.Value && cfg.MapBuildingsEnabled.Value)
                        MapFireNetwork.ProcessClientUpdates();
                }
            }
            catch (Exception ex)
            {
                _updateErrorLogged = LogErrorOnce(_updateErrorLogged, "plugin update loop", ex);
            }
        }

        internal static bool IsGameplayState()
        {
            GameState state = GameManager.gameState;
            return state == GameState.SinglePlayer || state == GameState.Multiplayer;
        }

        internal static bool IsSinglePlayer()
        {
            return GameManager.gameState == GameState.SinglePlayer;
        }

        internal static bool IsMultiplayer()
        {
            return GameManager.gameState == GameState.Multiplayer;
        }

        internal static bool IsServerAuthority()
        {
            if (GameManager.gameState == GameState.SinglePlayer)
                return true;
            if (GameManager.gameState != GameState.Multiplayer)
                return false;
            try
            {
                var nm = NetworkManagerNuclearOption.i;
                return nm != null && nm.Server != null && nm.Server.Active;
            }
            catch
            {
                return false;
            }
        }

        internal static bool IsCityFireAuthority()
        {
            return IsGameplayState() && IsServerAuthority();
        }

        private static bool ShortcutPressed(KeyboardShortcut shortcut)
        {
            try
            {
                return shortcut.IsDown();
            }
            catch
            {
                return false;
            }
        }

        internal static void TryAttach(Building building)
        {
            if (building == null || !IsGameplayState())
                return;
            try
            {
                if (building.GetComponent<BurningBuilding>() == null)
                    building.gameObject.AddComponent<BurningBuilding>();
            }
            catch (Exception ex)
            {
                if (_attachFailureLogs < 3)
                {
                    _attachFailureLogs++;
                    if (Log != null)
                        Log.LogError("NO Mans Fire: failed to attach controller to " + building.name + ": " + ex);
                }
            }
        }

        internal static bool LogErrorOnce(bool alreadyLogged, string context, Exception ex)
        {
            if (!alreadyLogged && Log != null)
                Log.LogError("NO Mans Fire: " + context + ": " + ex);
            return true;
        }

        internal static void LogHeatError(Exception ex)
        {
            if (!_heatErrorLogged && Log != null)
            {
                _heatErrorLogged = true;
                Log.LogError("NO Mans Fire: heat pulse error: " + ex);
            }
        }

        // -----------------------------------------------------------------
        // Vanilla MapBuilding (city) support - singleplayer only
        // -----------------------------------------------------------------

        internal static void OnMapBuildingDamaged(MapBuilding mapBuilding)
        {
            try
            {
                if (mapBuilding == null || !IsCityFireAuthority())
                    return;
                var cfg = ModConfig;
                if (cfg == null || !cfg.Enabled.Value || !cfg.MapBuildingsEnabled.Value)
                    return;
                float hp = BurningMapBuilding.ReadHitPoints(mapBuilding);
                if (float.IsNaN(hp) || hp <= 0f || hp >= cfg.MapThreshold1Hp)
                    return;
                if (!MapBuildingFirePlans.IsSupportedName(mapBuilding.name) || !BurningMapBuilding.HasAssignedBuildingSet(mapBuilding))
                    return;
                var existing = mapBuilding.GetComponent<BurningMapBuilding>();
                if (existing != null)
                {
                    if (existing.IsInitialized)
                        existing.OnObservedDamage();
                    return;
                }
                // Large explosions/nukes can damage hundreds of buildings in one frame. Deferring plan creation
                // (collider raycast sampling) to a small per-frame budget avoids multi-hundred-ms frame spikes.
                int id = mapBuilding.GetInstanceID();
                if (PendingMapIgnitionIds.Add(id))
                {
                    PendingMapIgnitions.Add(new PendingMapIgnition { Building = mapBuilding, Id = id });
                }
            }
            catch (Exception ex)
            {
                _mapDamageErrorLogged = LogErrorOnce(_mapDamageErrorLogged, "map-building damage handling", ex);
            }
        }

        private static void ClearPendingMapIgnitions()
        {
            PendingMapIgnitions.Clear();
            PendingMapIgnitionIds.Clear();
        }

        private static void ProcessPendingMapIgnitions()
        {
            var cfg = ModConfig;
            if (cfg == null || !cfg.Enabled.Value || !cfg.MapBuildingsEnabled.Value)
            {
                ClearPendingMapIgnitions();
                return;
            }
            if (PendingMapIgnitions.Count == 0)
                return;
            int frame = Time.frameCount;
            if (_ignitionProcessFrame != frame)
            {
                _ignitionProcessFrame = frame;
                _ignitionProcessed = 0;
            }
            while (PendingMapIgnitions.Count > 0 && _ignitionProcessed < MaxDeferredMapIgnitionsPerFrame)
            {
                _ignitionProcessed++;
                int last = PendingMapIgnitions.Count - 1;
                var entry = PendingMapIgnitions[last];
                PendingMapIgnitions.RemoveAt(last);
                PendingMapIgnitionIds.Remove(entry.Id);
                var mb = entry.Building;
                if (mb == null)
                    continue;
                float hp = BurningMapBuilding.ReadHitPoints(mb);
                if (float.IsNaN(hp) || hp <= 0f || hp >= cfg.MapThreshold1Hp)
                    continue;
                if (!MapBuildingFirePlans.IsSupportedName(mb.name) || !BurningMapBuilding.HasAssignedBuildingSet(mb))
                    continue;
                var controller = BurningMapBuilding.GetOrCreate(mb);
                if (controller != null)
                    controller.OnObservedDamage();
            }
        }

        internal static void OnMapBuildingDestructed(MapBuilding mapBuilding)
        {
            try
            {
                if (mapBuilding == null || !IsGameplayState())
                    return;
                var controller = mapBuilding.GetComponent<BurningMapBuilding>();
                if (controller != null)
                    controller.OnMapDestruct();
            }
            catch (Exception ex)
            {
                _mapDestructErrorLogged = LogErrorOnce(_mapDestructErrorLogged, "map-building destruction handling", ex);
            }
        }

        private void ResetWorldOnFireCycle()
        {
            if (_worldOnFireStage == 0 && _worldOnFireEntries.Count == 0 && _pendingWorldOnFireEntries.Count == 0)
                return;
            for (int i = 0; i < _worldOnFireEntries.Count; i++)
            {
                var e = _worldOnFireEntries[i];
                if (e != null && e.Controller != null && !e.Controller.IsDead)
                    e.Controller.ResetForcedStage();
            }
            _worldOnFireEntries.Clear();
            _pendingWorldOnFireEntries.Clear();
            _worldOnFireEntryIds.Clear();
            _worldOnFireStage = 0;
        }

        private int PruneWorldOnFireBatch()
        {
            int live = 0;
            for (int i = _worldOnFireEntries.Count - 1; i >= 0; i--)
            {
                var e = _worldOnFireEntries[i];
                if (e == null || (e.Controller != null && e.Controller.IsDead) ||
                    (e.Controller == null && e.Building == null) || (e.Failed && e.Controller == null))
                {
                    _worldOnFireEntries.RemoveAt(i);
                }
                else
                {
                    live++;
                }
            }
            return live;
        }

        private void ProcessPendingWorldOnFireEntries()
        {
            if (_pendingWorldOnFireEntries.Count == 0)
                return;
            var cfg = ModConfig;
            if (cfg == null || !cfg.Enabled.Value || !cfg.MapBuildingsEnabled.Value)
                return;
            int frame = Time.frameCount;
            if (_worldOnFireProcessFrame != frame)
            {
                _worldOnFireProcessFrame = frame;
                _worldOnFireProcessed = 0;
            }
            while (_pendingWorldOnFireEntries.Count > 0 && _worldOnFireProcessed < MaxDeferredWorldOnFirePerFrame)
            {
                _worldOnFireProcessed++;
                var entry = _pendingWorldOnFireEntries.Dequeue();
                if (entry == null)
                    continue;
                _worldOnFireEntryIds.Remove(entry.Id);
                var mb = entry.Building;
                if (mb == null)
                {
                    entry.Building = null;
                    entry.Failed = true;
                    continue;
                }
                var controller = BurningMapBuilding.GetOrCreate(mb);
                if (controller == null)
                {
                    entry.Building = null;
                    entry.Failed = true;
                    continue;
                }
                entry.Controller = controller;
                if (!controller.IsDead && entry.TargetStage > 0)
                    controller.SetWorldOnFireStage(entry.TargetStage);
            }
        }

        private void HandleWorldOnFirePress(BurningConfig cfg)
        {
            if (!BurningMapBuilding.ReflectionAvailable)
            {
                Log.LogWarning("NO Mans Fire: World on Fire unavailable (MapBuilding reflection fields not found).");
                return;
            }

            // Stage 1 -> 2 -> 3 on the same batch. A press after Stage 3 starts a new batch at Stage 1;
            // the previous batch is left at Stage 3 and burns out naturally.
            if (_worldOnFireStage >= 1 && _worldOnFireStage < 3)
            {
                int live = PruneWorldOnFireBatch();
                if (live > 0)
                {
                    int nextStage = _worldOnFireStage + 1;
                    int upgraded = 0;
                    for (int i = 0; i < _worldOnFireEntries.Count; i++)
                    {
                        var e = _worldOnFireEntries[i];
                        if (e == null)
                            continue;
                        e.TargetStage = nextStage;
                        if (e.Controller != null && !e.Controller.IsDead)
                        {
                            if (e.Controller.SetWorldOnFireStage(nextStage))
                                upgraded++;
                        }
                        else if (e.Building != null)
                        {
                            // Still queued for deferred controller creation; it will apply TargetStage when built.
                            upgraded++;
                        }
                    }
                    if (upgraded > 0)
                    {
                        _worldOnFireStage = nextStage;
                        Log.LogInfo("NO Mans Fire: World on Fire stage " + nextStage + "/3 - " + upgraded +
                                    " building(s) burning" + (nextStage < 3 ? " (press again for stage " + (nextStage + 1) + ")." : "."));
                        return;
                    }
                }
                // The previous batch is gone; fall through and start a fresh Stage 1 batch.
                _worldOnFireEntries.Clear();
                _worldOnFireStage = 0;
            }

            bool hadPreviousBatch = _worldOnFireStage >= 3;
            float radius = Mathf.Max(1f, cfg.WorldOnFireRadius.Value);
            int selected = SelectAndQueueWorldOnFireBatch(cfg, 1);
            if (selected > 0)
            {
                _worldOnFireStage = 1;
                Log.LogInfo("NO Mans Fire: World on Fire stage 1/3 - selected " + selected + " building(s) within " +
                            radius.ToString("F0") + "m" +
                            (hadPreviousBatch ? " (new batch; previous batch left burning)." : ". Press again for stage 2."));
            }
            else
            {
                _worldOnFireEntries.Clear();
                _worldOnFireStage = 0;
                if (cfg.DebugLogging.Value)
                    Log.LogInfo("NO Mans Fire: World on Fire found no eligible city buildings within " +
                                radius.ToString("F0") + "m.");
            }
        }

        private int SelectAndQueueWorldOnFireBatch(BurningConfig cfg, int stage)
        {
            Camera cam = Camera.main;
            if (cam == null || !cam.isActiveAndEnabled)
            {
                cam = null;
                var cameras = Camera.allCameras;
                for (int i = 0; i < cameras.Length; i++)
                {
                    var c = cameras[i];
                    if (c != null && c.isActiveAndEnabled && (cam == null || c.depth > cam.depth))
                        cam = c;
                }
            }
            if (cam == null)
                return 0;

            Vector3 camPos = cam.transform.position;
            float radius = Mathf.Max(1f, cfg.WorldOnFireRadius.Value);
            float sqrRadius = radius * radius;
            const float minDistance = 5f;
            float sqrMinDistance = minDistance * minDistance;

            _worldOnFireCandidates.Clear();
            var all = UnityEngine.Object.FindObjectsByType<MapBuilding>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            for (int i = 0; i < all.Length; i++)
            {
                var mb = all[i];
                if (mb == null || !mb.gameObject.activeInHierarchy)
                    continue;
                if (!MapBuildingFirePlans.IsSupportedName(mb.name) || !BurningMapBuilding.HasAssignedBuildingSet(mb))
                    continue;
                var existingController = mb.GetComponent<BurningMapBuilding>();
                if (existingController != null && (!existingController.IsInitialized || existingController.IsDead || existingController.CurrentStage > 0))
                    continue;
                int id = mb.GetInstanceID();
                if (_worldOnFireEntryIds.Contains(id))
                    continue;
                Vector3 pos = mb.transform.position;
                Vector3 delta = pos - camPos;
                float sqr = delta.sqrMagnitude;
                if (sqr > sqrRadius || sqr < sqrMinDistance)
                    continue;
                _worldOnFireCandidates.Add(new WorldOnFireCandidate
                {
                    Building = mb,
                    Priority = MapBuildingFirePlans.Priority(mb.name),
                    SqrDistance = sqr
                });
            }

            _worldOnFireCandidates.Sort(CompareWorldOnFireCandidates);

            _worldOnFireEntries.Clear();
            int selected = 0;
            for (int i = 0; i < _worldOnFireCandidates.Count; i++)
            {
                var mb = _worldOnFireCandidates[i].Building;
                if (mb == null)
                    continue;
                int id = mb.GetInstanceID();
                if (!_worldOnFireEntryIds.Add(id))
                    continue;
                var entry = new WorldOnFireEntry
                {
                    Id = id,
                    Building = mb,
                    TargetStage = stage
                };
                _worldOnFireEntries.Add(entry);
                _pendingWorldOnFireEntries.Enqueue(entry);
                selected++;
            }
            _worldOnFireCandidates.Clear();
            return selected;
        }

        private static int CompareWorldOnFireCandidates(WorldOnFireCandidate a, WorldOnFireCandidate b)
        {
            int cmp = b.Priority.CompareTo(a.Priority);
            if (cmp != 0) return cmp;
            return a.SqrDistance.CompareTo(b.SqrDistance);
        }
    }
}
