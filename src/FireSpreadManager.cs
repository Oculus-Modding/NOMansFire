using System;
using System.Collections.Generic;
using UnityEngine;

namespace NOMansFire
{
    /// <summary>
    /// Server-authoritative fire spread between all registered flammable buildings (map city buildings and
    /// functional buildings). Uses a spatial hash grid in stable Datum-origin coordinates, directional wind
    /// weighting, optional line-of-sight, and applies exposure as normalized fire damage so existing synced
    /// HP/stage and destruction systems carry the result to clients.
    /// </summary>
    internal static class FireSpreadManager
    {
        private sealed class Entry
        {
            public Transform Transform;
            public Vector3 LocalCenter;
            public float Radius;
            public MapBuilding MapTarget;
            public Building BuildingTarget;
            public BurningBuilding BuildingController;
            public float Resistance = 1f;
            public int BurningStage;
            public bool IsMap;
            public bool Alive = true;
        }

        private struct Neighbor
        {
            public Entry Entry;
            public float Dist;
        }

        private const float TickInterval = 0.5f;
        private const float CellSize = 48f;
        private const int MaxSourcesPerTick = 96;
        private const int MaxTargetsPerSource = 8;
        private const int MaxSpreadPairsPerTick = 192;

        private static readonly List<Entry> Entries = new List<Entry>();
        private static readonly Dictionary<MapBuilding, Entry> MapEntries = new Dictionary<MapBuilding, Entry>();
        private static readonly Dictionary<Building, Entry> BuildingEntries = new Dictionary<Building, Entry>();
        private static readonly Dictionary<long, List<Entry>> Cells = new Dictionary<long, List<Entry>>();
        private static readonly List<Neighbor> Neighbors = new List<Neighbor>();
        private static readonly Comparison<Neighbor> NeighborComparison = CompareNeighbors;
        private static readonly List<Entry> BurningScratch = new List<Entry>();
        private static float _nextTickTime;
        private static float _nextPruneTime;
        private static int _sourceCursor;
        private static bool _gridDirty;
        private static bool _spreadErrorLogged;

        internal static void Reset()
        {
            Entries.Clear();
            MapEntries.Clear();
            BuildingEntries.Clear();
            Cells.Clear();
            Neighbors.Clear();
            BurningScratch.Clear();
            _nextTickTime = 0f;
            _nextPruneTime = 0f;
            _sourceCursor = 0;
            _gridDirty = false;
        }

        internal static void RegisterMapSet(MapBuildingSet set)
        {
            if (!NOMansFirePlugin.IsServerAuthority() || set == null)
                return;
            PruneDeadEntries();
            MapBuilding[] buildings;
            try
            {
                buildings = set.GetComponentsInChildren<MapBuilding>();
            }
            catch
            {
                return;
            }
            if (buildings == null || buildings.Length == 0)
                return;
            for (int i = 0; i < buildings.Length; i++)
                AddMapEntry(buildings[i]);
            _gridDirty = true;
        }

        private static void AddMapEntry(MapBuilding mb)
        {
            if (mb == null || MapEntries.ContainsKey(mb))
                return;
            Vector3 center;
            float radius;
            if (!TryGetLocalSphere(mb.transform, out center, out radius))
                return;
            var entry = new Entry
            {
                Transform = mb.transform,
                LocalCenter = center,
                Radius = radius,
                MapTarget = mb,
                IsMap = true,
                Resistance = 1f
            };
            MapEntries[mb] = entry;
            Entries.Add(entry);
        }

        private static void EnsureMapEntries()
        {
            if (MapEntries.Count > 0)
                return;
            try
            {
                var sets = UnityEngine.Object.FindObjectsByType<MapBuildingSet>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
                for (int i = 0; i < sets.Length; i++)
                    RegisterMapSet(sets[i]);
                if (MapEntries.Count > 0)
                    return;
                var all = UnityEngine.Object.FindObjectsByType<MapBuilding>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
                for (int i = 0; i < all.Length; i++)
                {
                    var mb = all[i];
                    if (mb != null && mb.gameObject.activeInHierarchy && NOMansFirePlugin.IsServerAuthority())
                        AddMapEntry(mb);
                }
                _gridDirty = true;
            }
            catch
            {
                // ignore scene scan failures
            }
        }

        internal static void RegisterBuilding(Building building, BurningBuilding controller, string key, float resistance)
        {
            if (!NOMansFirePlugin.IsServerAuthority() || building == null || controller == null)
                return;
            Entry existing;
            if (BuildingEntries.TryGetValue(building, out existing) && existing != null)
            {
                existing.BuildingController = controller;
                existing.Resistance = Mathf.Clamp(resistance, 0.1f, 2f);
                return;
            }
            Vector3 center;
            float radius;
            if (!TryGetLocalSphere(building.transform, out center, out radius))
                return;
            var entry = new Entry
            {
                Transform = building.transform,
                LocalCenter = center,
                Radius = radius,
                BuildingTarget = building,
                BuildingController = controller,
                Resistance = Mathf.Clamp(resistance, 0.1f, 2f),
                IsMap = false
            };
            BuildingEntries[building] = entry;
            Entries.Add(entry);
            if (!_gridDirty)
                AddToCell(entry);
        }

        internal static void UnregisterBuilding(Building building)
        {
            if (building == null)
                return;
            Entry entry;
            if (BuildingEntries.TryGetValue(building, out entry))
            {
                BuildingEntries.Remove(building);
                if (entry != null)
                {
                    entry.Alive = false;
                    entry.BurningStage = 0;
                    Entries.Remove(entry);
                }
            }
        }

        internal static void NotifyBurning(MapBuilding building, int stage)
        {
            if (building == null || !NOMansFirePlugin.IsServerAuthority())
                return;
            Entry entry;
            if (!MapEntries.TryGetValue(building, out entry) || entry == null)
            {
                // Lazy fallback if a controller ignited before the map set registration was seen.
                if (stage > 0)
                {
                    Vector3 center;
                    float radius;
                    if (TryGetLocalSphere(building.transform, out center, out radius))
                    {
                        entry = new Entry
                        {
                            Transform = building.transform,
                            LocalCenter = center,
                            Radius = radius,
                            MapTarget = building,
                            IsMap = true,
                            Resistance = 1f
                        };
                        MapEntries[building] = entry;
                        Entries.Add(entry);
                        if (!_gridDirty)
                            AddToCell(entry);
                    }
                }
                if (entry == null)
                    return;
            }
            entry.BurningStage = Mathf.Clamp(stage, 0, 3);
        }

        internal static void NotifyBurning(Building building, int stage)
        {
            if (building == null || !NOMansFirePlugin.IsServerAuthority())
                return;
            Entry entry;
            if (BuildingEntries.TryGetValue(building, out entry) && entry != null)
                entry.BurningStage = Mathf.Clamp(stage, 0, 3);
        }

        internal static void Tick()
        {
            var cfg = NOMansFirePlugin.ModConfig;
            if (cfg == null || !cfg.Enabled.Value || !cfg.MapBuildingsEnabled.Value || !cfg.SpreadEnabled.Value)
                return;
            if (!NOMansFirePlugin.IsGameplayState() || !NOMansFirePlugin.IsServerAuthority())
                return;
            float now = Time.time;
            if (now < _nextTickTime)
                return;
            _nextTickTime = now + TickInterval;
            EnsureMapEntries();
            if (_gridDirty)
                RebuildGrid();
            if (now >= _nextPruneTime)
            {
                _nextPruneTime = now + 5f;
                PruneDeadEntries();
            }
            if (Entries.Count == 0)
                return;

            BurningScratch.Clear();
            for (int i = 0; i < Entries.Count; i++)
            {
                var e = Entries[i];
                if (e != null && e.Alive && e.Transform != null && e.BurningStage > 0)
                    BurningScratch.Add(e);
            }
            int burningCount = BurningScratch.Count;
            if (burningCount == 0)
                return;

            int sourceCount = Mathf.Min(burningCount, MaxSourcesPerTick);
            int start = burningCount > 0 ? _sourceCursor % burningCount : 0;
            _sourceCursor = (start + sourceCount) % Mathf.Max(1, burningCount);

            Vector3 windDir = GetWindDirection();
            float windInfluence = Mathf.Max(0f, cfg.SpreadWindInfluence.Value);
            float rateMult = Mathf.Max(0f, cfg.SpreadRateMultiplier.Value);
            float rangeMult = Mathf.Max(0.05f, cfg.SpreadRangeMultiplier.Value);
            bool requireLos = cfg.SpreadRequireLineOfSight.Value;
            int pairsUsed = 0;

            for (int s = 0; s < sourceCount && pairsUsed < MaxSpreadPairsPerTick; s++)
            {
                var source = BurningScratch[(start + s) % burningCount];
                if (source == null || !source.Alive || source.Transform == null || source.BurningStage <= 0)
                    continue;
                int stage = Mathf.Clamp(source.BurningStage, 1, 3);
                float stageRange = stage == 1 ? 0.7f : (stage == 2 ? 1.0f : 1.25f);
                float stageRate = stage == 1 ? 0.55f : (stage == 2 ? 0.85f : 1.15f);
                float range = Mathf.Clamp((24f + Mathf.Min(source.Radius, 35f) * 1.2f) * stageRange * rangeMult, 6f, 300f);

                Vector3 sourceStable = StablePosition(source);
                Neighbors.Clear();
                int cxMin = Mathf.FloorToInt((sourceStable.x - range) / CellSize);
                int cxMax = Mathf.FloorToInt((sourceStable.x + range) / CellSize);
                int czMin = Mathf.FloorToInt((sourceStable.z - range) / CellSize);
                int czMax = Mathf.FloorToInt((sourceStable.z + range) / CellSize);
                for (int cx = cxMin; cx <= cxMax; cx++)
                {
                    for (int cz = czMin; cz <= czMax; cz++)
                    {
                        List<Entry> bucket;
                        if (!Cells.TryGetValue(MakeCellKey(cx, cz), out bucket) || bucket == null)
                            continue;
                        for (int k = 0; k < bucket.Count; k++)
                        {
                            var target = bucket[k];
                            if (target == null || !target.Alive || target.Transform == null ||
                                ReferenceEquals(target, source) || target.BurningStage > 0)
                                continue;
                            float dist = Vector3.Distance(sourceStable, StablePosition(target));
                            if (dist > range || dist < 0.5f)
                                continue;
                            Neighbors.Add(new Neighbor { Entry = target, Dist = dist });
                        }
                    }
                }
                if (Neighbors.Count == 0)
                    continue;
                Neighbors.Sort(NeighborComparison);

                Vector3 sourceWorld = source.Transform.TransformPoint(source.LocalCenter);
                int targetsToProcess = Mathf.Min(MaxTargetsPerSource, Neighbors.Count);
                for (int n = 0; n < targetsToProcess && pairsUsed < MaxSpreadPairsPerTick; n++)
                {
                    pairsUsed++;
                    var target = Neighbors[n].Entry;
                    if (target == null || !target.Alive || target.Transform == null || target.BurningStage > 0)
                        continue;
                    float falloff = Mathf.Clamp01(1f - Neighbors[n].Dist / range);
                    if (falloff <= 0.01f)
                        continue;
                    Vector3 targetWorld = target.Transform.TransformPoint(target.LocalCenter);
                    Vector3 dir = targetWorld - sourceWorld;
                    dir.y = 0f;
                    float planar = dir.magnitude;
                    float windFactor = 1f;
                    if (planar > 0.001f && windDir.sqrMagnitude > 0.0001f)
                    {
                        dir /= planar;
                        windFactor = Mathf.Clamp(1f + windInfluence * Vector3.Dot(dir, windDir), 0.2f, 2.5f);
                    }
                    if (requireLos && IsBlocked(source, target, sourceWorld, targetWorld))
                        continue;
                    float rate = rateMult * stageRate * falloff * windFactor * 0.9f *
                                 Mathf.Clamp(target.Resistance, 0.1f, 2f);
                    float amount = rate * TickInterval;
                    if (amount <= 0.0001f)
                        continue;
                    ApplyExposure(target, amount);
                }
            }
        }

        private static void ApplyExposure(Entry target, float amount)
        {
            try
            {
                if (target.IsMap)
                {
                    if (target.MapTarget != null)
                        FireTuning.ApplyNormalizedFireDamage(target.MapTarget, amount);
                }
                else if (target.BuildingController != null && target.BuildingTarget != null)
                {
                    target.BuildingController.ApplySpreadDamage(amount);
                }
            }
            catch (Exception ex)
            {
                if (!_spreadErrorLogged && NOMansFirePlugin.Log != null)
                {
                    _spreadErrorLogged = true;
                    NOMansFirePlugin.Log.LogError("NO Mans Fire: fire spread damage error: " + ex);
                }
            }
        }

        private static Vector3 GetWindDirection()
        {
            try
            {
                var level = NetworkSceneSingleton<LevelInfo>.i;
                if (level != null)
                {
                    Vector3 wind = level.windVelocity;
                    wind.y = 0f;
                    if (wind.sqrMagnitude > 0.0001f)
                        return wind.normalized;
                }
            }
            catch
            {
                // wind unavailable; no bias
            }
            return Vector3.zero;
        }

        private static bool IsBlocked(Entry source, Entry target, Vector3 from, Vector3 to)
        {
            Vector3 delta = to - from;
            float len = delta.magnitude;
            if (len < 0.5f)
                return false;
            Vector3 dir = delta / len;
            float startOffset = Mathf.Min(Mathf.Max(0.5f, source.Radius * 0.35f), len * 0.25f);
            Vector3 start = from + dir * startOffset;
            RaycastHit hit;
            if (!Physics.Linecast(start, to, out hit, ~0, QueryTriggerInteraction.Ignore))
                return false;
            if (hit.collider == null)
                return false;
            Transform ht = hit.collider.transform;
            if (source.Transform != null && (ht == source.Transform || ht.IsChildOf(source.Transform)))
                return false;
            if (target.Transform != null && (ht == target.Transform || ht.IsChildOf(target.Transform)))
                return false;
            return true;
        }

        private static int CompareNeighbors(Neighbor a, Neighbor b)
        {
            return a.Dist.CompareTo(b.Dist);
        }

        private static Vector3 StablePosition(Entry entry)
        {
            Vector3 world = entry.Transform.TransformPoint(entry.LocalCenter);
            Transform origin = Datum.origin;
            return origin != null ? origin.InverseTransformPoint(world) : world;
        }

        private static long MakeCellKey(int cx, int cz)
        {
            return ((long)cx << 32) | (uint)cz;
        }

        private static void AddToCell(Entry entry)
        {
            Vector3 stable = StablePosition(entry);
            int cx = Mathf.FloorToInt(stable.x / CellSize);
            int cz = Mathf.FloorToInt(stable.z / CellSize);
            long key = MakeCellKey(cx, cz);
            List<Entry> bucket;
            if (!Cells.TryGetValue(key, out bucket))
            {
                bucket = new List<Entry>(8);
                Cells[key] = bucket;
            }
            bucket.Add(entry);
        }

        private static void RebuildGrid()
        {
            Cells.Clear();
            for (int i = 0; i < Entries.Count; i++)
            {
                var e = Entries[i];
                if (e != null && e.Alive && e.Transform != null)
                    AddToCell(e);
            }
            _gridDirty = false;
        }

        private static void PruneDeadEntries()
        {
            bool removed = false;
            for (int i = Entries.Count - 1; i >= 0; i--)
            {
                var e = Entries[i];
                if (e == null || !e.Alive || e.Transform == null)
                {
                    Entries.RemoveAt(i);
                    removed = true;
                }
            }
            if (removed)
            {
                MapEntries.Clear();
                BuildingEntries.Clear();
                for (int i = 0; i < Entries.Count; i++)
                {
                    var e = Entries[i];
                    if (e == null || !e.Alive || e.Transform == null)
                        continue;
                    if (e.IsMap && e.MapTarget != null)
                        MapEntries[e.MapTarget] = e;
                    else if (!e.IsMap && e.BuildingTarget != null)
                        BuildingEntries[e.BuildingTarget] = e;
                }
                _gridDirty = true;
            }
        }

        private static bool TryGetLocalSphere(Transform root, out Vector3 center, out float radius)
        {
            center = Vector3.zero;
            radius = 0f;
            if (root == null)
                return false;
            MeshRenderer[] renderers;
            try
            {
                renderers = root.GetComponentsInChildren<MeshRenderer>(true);
            }
            catch
            {
                return false;
            }
            bool has = false;
            Vector3 min = Vector3.zero;
            Vector3 max = Vector3.zero;
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy)
                    continue;
                Bounds wb = r.bounds;
                Vector3 wc = wb.center;
                Vector3 we = wb.extents;
                for (int k = 0; k < 8; k++)
                {
                    Vector3 corner = new Vector3(
                        wc.x + ((k & 1) == 0 ? -we.x : we.x),
                        wc.y + ((k & 2) == 0 ? -we.y : we.y),
                        wc.z + ((k & 4) == 0 ? -we.z : we.z));
                    Vector3 lp = root.InverseTransformPoint(corner);
                    if (!has)
                    {
                        min = lp;
                        max = lp;
                        has = true;
                    }
                    else
                    {
                        min = Vector3.Min(min, lp);
                        max = Vector3.Max(max, lp);
                    }
                }
            }
            if (!has)
                return false;
            center = (min + max) * 0.5f;
            Vector3 size = max - min;
            radius = Mathf.Clamp(Mathf.Max(size.x, size.z) * 0.5f, 2f, 40f);
            return true;
        }
    }
}
