using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace NOMansFire
{
    internal enum MapBuildingArchetype
    {
        LowRise = 0,
        MidRise = 1,
        HighRise = 2
    }

    internal enum MapFireAnchorKind
    {
        FullFire = 0,
        WallFlames = 1,
        SmokeLight = 2,
        SmokeTall = 3,
        SmokeHeavy = 4,
        CoreFire = 5,
        Embers = 6
    }

    internal sealed class MapFireAnchor
    {
        public Vector3 LocalPosition;
        public int Stage;
        public MapFireAnchorKind Kind;
        public FireSize Size;
        public float Scale;
        public Quaternion LocalRotation;
        public int Variant;
        public float VerticalScale;

        public MapFireAnchor(Vector3 localPosition, int stage, MapFireAnchorKind kind, FireSize size, float scale)
            : this(localPosition, stage, kind, size, scale, Quaternion.identity, 0, 1f)
        {
        }

        public MapFireAnchor(Vector3 localPosition, int stage, MapFireAnchorKind kind, FireSize size, float scale,
            Quaternion localRotation)
            : this(localPosition, stage, kind, size, scale, localRotation, 0, 1f)
        {
        }

        public MapFireAnchor(Vector3 localPosition, int stage, MapFireAnchorKind kind, FireSize size, float scale,
            Quaternion localRotation, int variant, float verticalScale)
        {
            LocalPosition = localPosition;
            Stage = stage;
            Kind = kind;
            Size = size;
            Scale = scale;
            LocalRotation = localRotation;
            Variant = variant;
            VerticalScale = verticalScale;
        }
    }

    internal sealed class MapBuildingFirePlan
    {
        public MapBuildingArchetype Archetype;
        public HeightTier Tier;
        public float BurnDps;
        public float HeatDps;
        public float HeatRadius;
        public MapFireAnchor[] Anchors;
        public Vector3 HeatOrigin;
        public Vector3 BoundsCenter;
        public Vector3 BoundsSize;
        public float RoofHeight;
        public Vector3[] LightPositions;

        public int ColliderCount;
        public int MeshColliderCount;
        public int BoxColliderCount;
        public int RoofHitCount;
        public int RoofSampleCount;
        public int WallHitCount;
        public int WallZoneCount;
        public int Stage2WallCount;
        public int Stage3WallCount;
        public int WallFireCount;
        public int CoreCount;
        public bool RoofFallback;
        public bool RoofSecondary;
        public bool WallFallback;

        public string Describe()
        {
            string text = Archetype + "/" + Tier + " anchors=" + (Anchors != null ? Anchors.Length : 0) +
                          " colliders=" + ColliderCount + "(mesh=" + MeshColliderCount + " box=" + BoxColliderCount + ")" +
                          " roofHits=" + RoofHitCount + "/" + RoofSampleCount +
                          " roofFallback=" + RoofFallback + " roof2=" + RoofSecondary +
                          " wallHits=" + WallHitCount + " zones=" + WallZoneCount +
                          " (" + Stage2WallCount + "+" + Stage3WallCount + ")" +
                          " wallFires=" + WallFireCount + " cores=" + CoreCount;
            if (WallFallback) text += " wallFallback=1";
            return text;
        }
    }

    /// <summary>
    /// Builds procedural fire plans for vanilla MapBuilding city objects. Runtime render meshes are
    /// non-readable, so roof and wall anchors are sampled by raycasting the building's own MeshCollider /
    /// BoxCollider colliders (which do not require readable mesh data). Roof hits are clustered into
    /// supported upward-facing plateaus (ignoring spires/antennae). Wall hits are bucketed by side and
    /// height layer and clamped to the visual render bounds. All positions are MapBuilding-root local space.
    /// Smoke anchors intentionally keep the legacy base-centre coordinates so smoke visuals stay unchanged.
    /// </summary>
    internal static class MapBuildingFirePlans
    {
        private const float WallOutwardOffset = 0.25f;
        private const float RoofLift = 0.2f;
        private const float WallFireTemplateWidth = 9f;
        private const float WallFireTemplateHeight = 5f;

        private struct SurfaceHit
        {
            public Vector3 Point;
            public Vector3 Normal;
            public float Distance;
        }

        private sealed class Plateau
        {
            public int Start;
            public int End;
            public int Count;
            public Vector3 Representative;
            public float Area;
            public float Radius;
        }

        private sealed class WallZone
        {
            public int Side;
            public int Layer;
            public float Area;
            public int HitCount;
            public Vector3 BestPos;
            public Vector3 BestNormal;
            public float FireScale = 1f;
            public bool Has;
            public readonly List<Vector3> Points = new List<Vector3>();
            public readonly List<Vector3> Normals = new List<Vector3>();
            public readonly List<Vector3> CandidatePoints = new List<Vector3>();
            public readonly List<Vector3> CandidateNormals = new List<Vector3>();
        }

        private static readonly FieldInfo DependentObjectsField =
            typeof(MapBuilding).GetField("dependentObjects", BindingFlags.Instance | BindingFlags.NonPublic);
        private static bool _noColliderLogged;

        // Every actual map structure is eligible; only non-building props are filtered here. Geometry
        // minimums in TryBuild also skip tiny/unsuitable clutter.
        private static readonly string[] ExcludedPrefixes =
        {
            "treerow", "tree_row", "solarpanel", "solar_panel", "powerline"
        };

        internal static string NormalizeName(string rawName)
        {
            return string.IsNullOrEmpty(rawName) ? string.Empty : rawName.Trim().ToLowerInvariant();
        }

        internal static bool IsSupportedName(string rawName)
        {
            string name = NormalizeName(rawName);
            if (name.Length == 0)
                return false;
            for (int i = 0; i < ExcludedPrefixes.Length; i++)
            {
                if (name.StartsWith(ExcludedPrefixes[i], StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        /// <summary>Selection priority for World on Fire: skyline towers first.</summary>
        internal static int Priority(string rawName)
        {
            string name = NormalizeName(rawName);
            if (name.StartsWith("highrise", StringComparison.Ordinal))
                return 3;
            if (name.StartsWith("midrise", StringComparison.Ordinal) ||
                name.StartsWith("commercial_3", StringComparison.Ordinal) ||
                name.StartsWith("commercial_2", StringComparison.Ordinal) ||
                name.StartsWith("stadium", StringComparison.Ordinal) ||
                name.StartsWith("terminal", StringComparison.Ordinal))
                return 2;
            return 1;
        }

        internal static MapBuildingFirePlan TryBuild(MapBuilding building)
        {
            if (building == null || !IsSupportedName(building.name))
                return null;

            Transform root = building.transform;
            var excluded = CollectDependentChildren(building);
            Bounds localBounds;
            if (!TryGetLocalBounds(root, excluded, out localBounds))
                return null;

            Vector3 min = localBounds.min;
            Vector3 max = localBounds.max;
            float sx = max.x - min.x;
            float sy = max.y - min.y;
            float sz = max.z - min.z;
            if (sx < 1.5f || sz < 1.5f || sy < 2f)
                return null;

            float cx = (min.x + max.x) * 0.5f;
            float cz = (min.z + max.z) * 0.5f;

            // The legacy render-bounds pass is kept for smoke anchors and archetype/tier selection so
            // approved smoke columns do not move or change height tier.
            string name = NormalizeName(building.name);
            float legacyRoofHeight = Mathf.Max(2f, (max.y - 0.25f) - min.y);
            MapBuildingArchetype archetype;
            if (name.StartsWith("highrise", StringComparison.Ordinal) || legacyRoofHeight >= 45f)
                archetype = MapBuildingArchetype.HighRise;
            else if (name.StartsWith("midrise", StringComparison.Ordinal) ||
                     name.StartsWith("commercial_", StringComparison.Ordinal) ||
                     legacyRoofHeight >= 14f)
                archetype = MapBuildingArchetype.MidRise;
            else
                archetype = MapBuildingArchetype.LowRise;
            int layers = archetype == MapBuildingArchetype.LowRise ? 2 : 3;

            // Tighter root-local render bounds derived from renderer localBounds (no vertex access).
            // Used for ray sampling grids, visual-bounds clamping and the fire ground baseline.
            Bounds tightBounds;
            if (!TryGetTightLocalBounds(root, excluded, out tightBounds) ||
                tightBounds.size.x < 1.5f || tightBounds.size.z < 1.5f || tightBounds.size.y < 2f)
                tightBounds = localBounds;
            Vector3 tmin = tightBounds.min;
            Vector3 tmax = tightBounds.max;
            float tcx = (tmin.x + tmax.x) * 0.5f;
            float tcz = (tmin.z + tmax.z) * 0.5f;
            float groundY = Mathf.Clamp(0f, tmin.y, tmax.y);
            System.Random rng = new System.Random(BuildSeed(building, tcx, tcz));

            // ---- Own colliders -------------------------------------------------
            int meshColliderCount, boxColliderCount;
            var colliders = CollectOwnColliders(root, excluded, out meshColliderCount, out boxColliderCount);
            if (colliders.Count == 0 && !_noColliderLogged)
            {
                _noColliderLogged = true;
                if (NOMansFirePlugin.Log != null)
                    NOMansFirePlugin.Log.LogWarning("NO Mans Fire: MapBuilding '" + building.name +
                        "' has no usable colliders; using bounding-box fallback anchors.");
            }
            Bounds colliderBounds = new Bounds();
            bool hasColliderBounds = TryGetLocalColliderBounds(colliders, root, out colliderBounds);
            if (colliders.Count > 0)
            {
                try
                {
                    Physics.SyncTransforms();
                }
                catch
                {
                    // If transform sync is unavailable, sampling still uses the current physics state.
                }
            }

            // ---- Roof plateau from downward collider rays ---------------------
            var roofHits = new List<SurfaceHit>();
            int roofSampleCount = 0;
            float roofCellArea = 0f;
            if (colliders.Count > 0)
                SampleRoofHits(root, colliders, hasColliderBounds, colliderBounds, tmin, tmax, groundY,
                    roofHits, out roofSampleCount, out roofCellArea);

            Vector3 roofPrimary;
            Vector3 roofSecondary = Vector3.zero;
            bool hasRoofSecondary;
            bool roofFallback = false;
            float roofY;
            float roofPrimaryRadius;
            float roofSecondaryRadius;
            if (!SelectRoofAnchors(roofHits, tmin, tmax, groundY, roofCellArea,
                    out roofPrimary, out roofY, out roofPrimaryRadius, out roofSecondary, out hasRoofSecondary,
                    out roofSecondaryRadius))
            {
                // No supported roof plateau: keep the old safe fallback rather than floating at the top of the AABB.
                roofFallback = true;
                roofPrimary = new Vector3(tcx, groundY + 0.8f, tcz);
                roofY = Mathf.Clamp(tmax.y - 0.25f, groundY + 1f, tmax.y);
                hasRoofSecondary = false;
                roofSecondary = Vector3.zero;
                roofPrimaryRadius = Mathf.Clamp(Mathf.Min(tmax.x - tmin.x, tmax.z - tmin.z) * 0.25f, 2f, 16f);
                roofSecondaryRadius = roofPrimaryRadius * 0.7f;
            }
            roofY = Mathf.Clamp(roofY, groundY + 0.5f, Mathf.Max(groundY + 0.5f, tmax.y + 1f));
            float roofHeight = Mathf.Max(2f, roofY - groundY);

            // ---- Wall zones from inward collider rays --------------------------
            int wallHitCount;
            bool wallFallback;
            var zones = SampleWallZones(root, colliders, hasColliderBounds, colliderBounds, tmin, tmax,
                groundY, roofY, roofHeight, layers, tcx, tcz, rng, out wallHitCount, out wallFallback);

            int stage2WallCount, stage3WallCount;
            var selectedZones = SelectWallZones(zones, archetype, rng, out stage2WallCount, out stage3WallCount);

            // ---- Plan values --------------------------------------------------
            var plan = new MapBuildingFirePlan();
            plan.BoundsCenter = (tmin + tmax) * 0.5f;
            plan.BoundsSize = tmax - tmin;
            plan.RoofHeight = roofHeight;
            plan.ColliderCount = colliders.Count;
            plan.MeshColliderCount = meshColliderCount;
            plan.BoxColliderCount = boxColliderCount;
            plan.RoofHitCount = roofHits.Count;
            plan.RoofSampleCount = roofSampleCount;
            plan.WallHitCount = wallHitCount;
            plan.WallZoneCount = zones.Count;
            plan.Stage2WallCount = stage2WallCount;
            plan.Stage3WallCount = stage3WallCount;
            plan.RoofFallback = roofFallback;
            plan.RoofSecondary = hasRoofSecondary;
            plan.WallFallback = wallFallback;
            plan.Archetype = archetype;
            plan.Tier = archetype == MapBuildingArchetype.HighRise ? HeightTier.High :
                        (archetype == MapBuildingArchetype.MidRise ? HeightTier.Mid : HeightTier.Low);
            plan.HeatOrigin = new Vector3(tcx, groundY + 0.8f, tcz);
            plan.LightPositions = new Vector3[4];

            FireSize roofSize1, roofSize2;
            float wallScale;
            if (archetype == MapBuildingArchetype.HighRise)
            {
                plan.BurnDps = 0.48f;
                plan.HeatDps = 0.28f;
                plan.HeatRadius = 20f;
                roofSize1 = FireSize.Medium;
                roofSize2 = FireSize.Large;
                wallScale = 1.15f;
            }
            else if (archetype == MapBuildingArchetype.MidRise)
            {
                plan.BurnDps = 0.50f;
                plan.HeatDps = 0.22f;
                plan.HeatRadius = 16f;
                roofSize1 = FireSize.Medium;
                roofSize2 = FireSize.Medium;
                wallScale = 0.95f;
            }
            else
            {
                plan.BurnDps = 0.50f;
                plan.HeatDps = 0.18f;
                plan.HeatRadius = 12f;
                bool largeFootprint = sx * sz > 260f;
                roofSize1 = largeFootprint ? FireSize.Medium : FireSize.Small;
                roofSize2 = FireSize.Medium;
                wallScale = 0.82f;
            }

            float tsx = tmax.x - tmin.x;
            float tsz = tmax.z - tmin.z;
            float shortSide = Mathf.Max(1.5f, Mathf.Min(tsx, tsz));
            float longSide = Mathf.Max(tsx, tsz);
            float heightNorm = Mathf.Clamp01(roofHeight / 120f);
            float wallHeightScale = 0.82f + 0.50f * heightNorm;
            float coreBaseScale = Mathf.Clamp(shortSide / 34f, 0.45f, 1.6f) * Mathf.Lerp(0.8f, 1.25f, heightNorm);
            bool elongated = longSide / shortSide >= 1.5f;
            bool longAxisX = tsx >= tsz;
            int wallFireCount = 0;

            float roofAnchorScale1 = Mathf.Clamp(roofPrimaryRadius / 6.5f, 0.65f, 2.2f) * (archetype == MapBuildingArchetype.LowRise ? 0.92f : 1f);
            float roofAnchorScale2 = Mathf.Clamp(roofSecondaryRadius / 6.5f, 0.55f, 2.0f) * 0.92f;
            int roofVariant1 = rng.Next(3);
            int roofVariant2 = rng.Next(3);
            Quaternion roofRot1 = Quaternion.Euler(0f, NextFloat(rng, 0f, 360f), 0f);
            Quaternion roofRot2 = Quaternion.Euler(0f, NextFloat(rng, 0f, 360f), 0f);
            float emberScale = Mathf.Clamp(Mathf.Max(longSide, roofHeight * 0.35f) / 35f, 0.75f, 1.6f);

            Vector3 stage2CorePos = new Vector3(tcx, groundY + roofHeight * 0.56f, tcz);
            Vector3 upperCorePos = new Vector3(tcx, groundY + roofHeight * 0.80f, tcz);
            Vector3 lowerCorePos = new Vector3(tcx, groundY + roofHeight * 0.25f, tcz);
            Vector3 smokeUp = new Vector3(0f, 0.75f, 0f);

            // Stage 1 starts either on a wall or on the roof (ceiling) firebed. Large buildings start with
            // both; smaller buildings roll one style deterministically from the per-building seed.
            bool largeStage1 = archetype == MapBuildingArchetype.HighRise || longSide >= 26f || tsx * tsz >= 320f;
            WallZone stage1WallZone = PickStage1WallZone(zones, rng);
            bool stage1HasWall = stage1WallZone != null && (largeStage1 || NextFloat(rng, 0f, 1f) < 0.5f);
            bool stage1HasCeiling = largeStage1 || !stage1HasWall;
            if (!stage1HasWall)
                stage1HasCeiling = true;

            var anchors = new List<MapFireAnchor>();
            MapFireAnchor stage1WallAnchor = null;
            if (stage1HasWall)
                stage1WallAnchor = MakeWallAnchorInternal(stage1WallZone, 1, wallScale * 1.05f,
                    wallHeightScale, heightNorm, rng, 1f);

            if (stage1HasCeiling)
            {
                anchors.Add(new MapFireAnchor(roofPrimary, 1, MapFireAnchorKind.FullFire, roofSize1, roofAnchorScale1,
                    roofRot1, roofVariant1, 1f));
            }
            if (stage1WallAnchor != null)
            {
                anchors.Add(stage1WallAnchor);
                wallFireCount++;
            }

            Vector3 stage1SmokePos;
            Vector3 stage1EmberPos;
            if (stage1HasCeiling)
            {
                stage1SmokePos = roofPrimary + smokeUp;
                stage1EmberPos = roofPrimary + new Vector3(0f, 0.5f, 0f);
                plan.LightPositions[1] = roofPrimary + new Vector3(0f, 1.0f, 0f);
            }
            else
            {
                Vector3 wallNormal = stage1WallAnchor.LocalRotation * Vector3.forward;
                stage1SmokePos = stage1WallAnchor.LocalPosition + Vector3.up * 0.85f + wallNormal * 0.45f;
                stage1EmberPos = stage1WallAnchor.LocalPosition + Vector3.up * 0.65f + wallNormal * 0.35f;
                plan.LightPositions[1] = stage1WallAnchor.LocalPosition + wallNormal * 1.1f + Vector3.up * 0.6f;
            }
            anchors.Add(MakeSmokeAnchor(stage1SmokePos, 1, MapFireAnchorKind.SmokeLight, rng));
            anchors.Add(new MapFireAnchor(stage1EmberPos, 1, MapFireAnchorKind.Embers,
                FireSize.Large, emberScale));

            // Stage 2: randomized wall-side sheets covering ~35%, one interior core fire, tall smoke tied to the core.
            // Wall-started buildings also catch the roof/ceiling firebed here so escalation still reaches the roof.
            if (!stage1HasCeiling)
            {
                anchors.Add(new MapFireAnchor(roofPrimary, 2, MapFireAnchorKind.FullFire, roofSize1, roofAnchorScale1,
                    roofRot1, roofVariant1, 1f));
            }
            for (int i = 0; i < stage2WallCount && i < selectedZones.Count; i++)
            {
                anchors.Add(MakeWallAnchor(selectedZones[i], 2, wallScale, wallHeightScale, heightNorm, rng));
                wallFireCount++;
            }
            anchors.Add(MakeCoreAnchor(stage2CorePos.x, stage2CorePos.y, stage2CorePos.z, 2, coreBaseScale * 0.82f, rng.Next(3)));
            int coreCount = 1;
            anchors.Add(MakeSmokeAnchor(stage2CorePos + smokeUp, 2, MapFireAnchorKind.SmokeTall, rng));
            anchors.Add(new MapFireAnchor(stage2CorePos + new Vector3(0f, 0.6f, 0f), 2, MapFireAnchorKind.Embers,
                FireSize.Large, emberScale));
            plan.LightPositions[2] = stage2CorePos;

            // Stage 3: engulfing randomized wall-side sheets + higher/stacked interior cores + second roof firebed + heavy smoke
            for (int i = stage2WallCount; i < stage3WallCount && i < selectedZones.Count; i++)
            {
                anchors.Add(MakeWallAnchor(selectedZones[i], 3, wallScale, wallHeightScale, heightNorm, rng));
                wallFireCount++;
            }
            int extraCap = archetype == MapBuildingArchetype.HighRise ? 3 :
                           (archetype == MapBuildingArchetype.MidRise ? 2 : 1);
            if (selectedZones.Count > 0)
            {
                for (int e = 0; e < extraCap; e++)
                {
                    if (NextFloat(rng, 0f, 1f) > 0.7f)
                        continue;
                    var extraZone = selectedZones[rng.Next(selectedZones.Count)];
                    anchors.Add(MakeExtraWallAnchor(extraZone, 3, wallScale, wallHeightScale, heightNorm, rng));
                    wallFireCount++;
                }
            }
            if (archetype == MapBuildingArchetype.HighRise)
            {
                anchors.Add(MakeCoreAnchor(lowerCorePos.x, lowerCorePos.y, lowerCorePos.z, 3, coreBaseScale * 0.92f, rng.Next(3)));
                upperCorePos = new Vector3(tcx, groundY + roofHeight * 0.82f, tcz);
                anchors.Add(MakeCoreAnchor(upperCorePos.x, upperCorePos.y, upperCorePos.z, 3, coreBaseScale * 0.95f, rng.Next(3)));
                coreCount += 2;
                if (roofHeight >= 180f)
                {
                    anchors.Add(MakeCoreAnchor(tcx, groundY + roofHeight * 0.42f, tcz, 3, coreBaseScale * 0.92f, rng.Next(3)));
                    coreCount++;
                }
            }
            else if (elongated)
            {
                anchors.Add(MakeCoreAnchor(upperCorePos.x, upperCorePos.y, upperCorePos.z, 3, coreBaseScale * 0.90f, rng.Next(3)));
                float sign = NextFloat(rng, 0f, 1f) < 0.5f ? -1f : 1f;
                float offset = longSide * 0.22f * sign;
                float ox = longAxisX ? offset : 0f;
                float oz = longAxisX ? 0f : offset;
                anchors.Add(MakeCoreAnchor(tcx + ox, groundY + roofHeight * 0.46f, tcz + oz, 3, coreBaseScale * 0.85f, rng.Next(3)));
                coreCount += 2;
            }
            else
            {
                anchors.Add(MakeCoreAnchor(upperCorePos.x, upperCorePos.y, upperCorePos.z, 3, coreBaseScale * 0.92f, rng.Next(3)));
                coreCount++;
            }
            if (hasRoofSecondary)
                anchors.Add(new MapFireAnchor(roofSecondary, 3, MapFireAnchorKind.FullFire, roofSize2, roofAnchorScale2,
                    roofRot2, roofVariant2, 1f));
            anchors.Add(MakeSmokeAnchor(upperCorePos + smokeUp, 3, MapFireAnchorKind.SmokeHeavy, rng));
            anchors.Add(new MapFireAnchor(upperCorePos + new Vector3(0f, 0.6f, 0f), 3, MapFireAnchorKind.Embers,
                FireSize.Large, emberScale));
            plan.LightPositions[3] = (archetype == MapBuildingArchetype.HighRise && roofHeight >= 90f)
                ? lowerCorePos
                : upperCorePos;

            plan.WallFireCount = wallFireCount;
            plan.CoreCount = coreCount;
            plan.Anchors = anchors.ToArray();
            return plan;
        }

        private static int BuildSeed(MapBuilding building, float cx, float cz)
        {
            unchecked
            {
                int hash = building != null ? building.GetInstanceID() * 397 : 17;
                if (building != null)
                {
                    Vector3 p = building.transform.position;
                    hash = hash * 31 + Mathf.RoundToInt(p.x * 10f);
                    hash = hash * 31 + Mathf.RoundToInt(p.y * 10f);
                    hash = hash * 31 + Mathf.RoundToInt(p.z * 10f);
                    if (building.name != null)
                        hash = hash * 31 + building.name.GetHashCode();
                }
                hash = hash * 31 + Mathf.RoundToInt(cx * 10f);
                hash = hash * 31 + Mathf.RoundToInt(cz * 10f);
                return hash;
            }
        }

        private static float NextFloat(System.Random rng, float min, float max)
        {
            if (rng == null)
                return (min + max) * 0.5f;
            return min + (float)rng.NextDouble() * (max - min);
        }

        private static int PickWallVariant(System.Random rng, float heightNorm)
        {
            float r = NextFloat(rng, 0f, 1f);
            float wide = 0.27f - 0.06f * heightNorm;
            float tall = wide + 0.24f + 0.18f * heightNorm;
            float turbulent = tall + 0.20f;
            float wind = turbulent + 0.15f;
            if (r < wide) return 0;
            if (r < tall) return 1;
            if (r < turbulent) return 2;
            if (r < wind) return 3;
            return 4;
        }

        private static void PickZonePoint(WallZone zone, System.Random rng, out Vector3 point, out Vector3 normal)
        {
            int count = zone.CandidatePoints != null ? zone.CandidatePoints.Count : 0;
            if (count > 0 && zone.CandidateNormals != null && zone.CandidateNormals.Count == count)
            {
                int idx = rng != null ? rng.Next(count) : 0;
                point = zone.CandidatePoints[idx];
                normal = zone.CandidateNormals[idx];
                return;
            }
            point = zone.BestPos;
            normal = zone.BestNormal;
        }

        private static MapFireAnchor MakeWallAnchor(WallZone zone, int stage, float baseScale, float wallHeightScale,
            float heightNorm, System.Random rng)
        {
            return MakeWallAnchorInternal(zone, stage, baseScale, wallHeightScale, heightNorm, rng, 1f);
        }

        private static MapFireAnchor MakeExtraWallAnchor(WallZone zone, int stage, float baseScale, float wallHeightScale,
            float heightNorm, System.Random rng)
        {
            return MakeWallAnchorInternal(zone, stage, baseScale, wallHeightScale, heightNorm, rng, NextFloat(rng, 0.6f, 0.85f));
        }

        private static MapFireAnchor MakeWallAnchorInternal(WallZone zone, int stage, float baseScale, float wallHeightScale,
            float heightNorm, System.Random rng, float sizeFactor)
        {
            Vector3 point, normal;
            PickZonePoint(zone, rng, out point, out normal);
            normal.y = 0f;
            if (normal.sqrMagnitude < 0.000001f)
                normal = Vector3.forward;
            else
                normal.Normalize();
            Vector3 localPos = point + normal * WallOutwardOffset;
            Quaternion rotation = Quaternion.LookRotation(normal, Vector3.up);
            float scale = baseScale * Mathf.Clamp(zone.FireScale, 0.55f, 1.9f) * sizeFactor * NextFloat(rng, 0.78f, 1.22f);
            float vertical = wallHeightScale * NextFloat(rng, 0.85f, 1.15f);
            int variant = PickWallVariant(rng, heightNorm);
            return new MapFireAnchor(localPos, stage, MapFireAnchorKind.WallFlames, FireSize.Small, scale, rotation,
                variant, vertical);
        }

        private static WallZone PickStage1WallZone(List<WallZone> zones, System.Random rng)
        {
            if (zones == null || zones.Count == 0)
                return null;
            int maxLayer;
            MaxLayer(zones, out maxLayer);
            int minLayer = Mathf.Max(0, maxLayer - 1);
            var upper = new List<WallZone>();
            for (int i = 0; i < zones.Count; i++)
            {
                var zone = zones[i];
                if (zone != null && zone.Has && zone.Layer >= minLayer)
                    upper.Add(zone);
            }
            if (upper.Count == 0)
            {
                for (int i = 0; i < zones.Count; i++)
                {
                    var zone = zones[i];
                    if (zone != null && zone.Has)
                        upper.Add(zone);
                }
            }
            if (upper.Count == 0)
                return null;
            return upper[rng != null ? rng.Next(upper.Count) : 0];
        }

        private static int PickSmokeVariant(System.Random rng, MapFireAnchorKind kind)
        {
            float r = NextFloat(rng, 0f, 1f);
            if (kind == MapFireAnchorKind.SmokeLight)
            {
                if (r < 0.42f) return 0;
                if (r < 0.82f) return 1;
                return 2;
            }
            if (kind == MapFireAnchorKind.SmokeTall)
            {
                if (r < 0.40f) return 0;
                if (r < 0.72f) return 1;
                return 2;
            }
            if (r < 0.40f) return 0;
            if (r < 0.68f) return 1;
            return 2;
        }

        private static MapFireAnchor MakeSmokeAnchor(Vector3 position, int stage, MapFireAnchorKind kind, System.Random rng)
        {
            int variant = PickSmokeVariant(rng, kind);
            float scale = NextFloat(rng, 0.92f, 1.08f);
            return new MapFireAnchor(position, stage, kind, FireSize.Small, scale, Quaternion.identity, variant, 1f);
        }

        private static MapFireAnchor MakeCoreAnchor(float x, float y, float z, int stage, float scale, int variant)
        {
            return new MapFireAnchor(new Vector3(x, y, z), stage, MapFireAnchorKind.CoreFire, FireSize.Large,
                Mathf.Max(0.3f, scale), Quaternion.identity, variant, 1f);
        }

        // -----------------------------------------------------------------
        // Collider collection and raycasting
        // -----------------------------------------------------------------

        private static List<Collider> CollectOwnColliders(Transform root, List<Transform> excluded,
            out int meshCount, out int boxCount)
        {
            var result = new List<Collider>();
            meshCount = 0;
            boxCount = 0;
            if (root == null)
                return result;
            Collider[] colliders;
            try
            {
                colliders = root.GetComponentsInChildren<Collider>(true);
            }
            catch
            {
                return result;
            }
            for (int i = 0; i < colliders.Length; i++)
            {
                var col = colliders[i];
                if (col == null || !col.enabled || !col.gameObject.activeInHierarchy || col.isTrigger)
                    continue;
                if (IsExcluded(col.transform, excluded))
                    continue;
                if (col is MeshCollider) meshCount++;
                else if (col is BoxCollider) boxCount++;
                result.Add(col);
            }
            return result;
        }

        private static bool TryGetLocalColliderBounds(List<Collider> colliders, Transform root, out Bounds localBounds)
        {
            localBounds = new Bounds();
            if (root == null || colliders == null || colliders.Count == 0)
                return false;
            bool has = false;
            Vector3 min = Vector3.zero;
            Vector3 max = Vector3.zero;
            for (int i = 0; i < colliders.Count; i++)
            {
                var col = colliders[i];
                if (col == null)
                    continue;
                Bounds wb = col.bounds;
                Vector3 wc = wb.center;
                Vector3 we = wb.extents;
                for (int c = 0; c < 8; c++)
                {
                    Vector3 corner = new Vector3(
                        wc.x + ((c & 1) == 0 ? -we.x : we.x),
                        wc.y + ((c & 2) == 0 ? -we.y : we.y),
                        wc.z + ((c & 4) == 0 ? -we.z : we.z));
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
            localBounds.SetMinMax(min, max);
            return true;
        }

        private static bool RaycastOwn(Transform root, List<Collider> colliders, Vector3 localOrigin, Vector3 localDir,
            float maxDistance, out SurfaceHit best)
        {
            best = new SurfaceHit();
            if (root == null || colliders == null || colliders.Count == 0 || maxDistance <= 0f)
                return false;
            Vector3 worldDelta = root.TransformDirection(localDir * maxDistance);
            float worldMax = worldDelta.magnitude;
            if (worldMax < 0.0001f)
                return false;
            var ray = new Ray(root.TransformPoint(localOrigin), worldDelta / worldMax);
            float bestWorldDistance = float.MaxValue;
            bool found = false;
            for (int i = 0; i < colliders.Count; i++)
            {
                var col = colliders[i];
                if (col == null)
                    continue;
                RaycastHit hit;
                try
                {
                    if (!col.Raycast(ray, out hit, worldMax))
                        continue;
                }
                catch
                {
                    continue;
                }
                if (hit.distance >= bestWorldDistance)
                    continue;
                Vector3 lp = root.InverseTransformPoint(hit.point);
                Vector3 ln = root.InverseTransformDirection(hit.normal);
                if (ln.sqrMagnitude < 0.000001f)
                    continue;
                ln.Normalize();
                best.Point = lp;
                best.Normal = ln;
                best.Distance = hit.distance;
                bestWorldDistance = hit.distance;
                found = true;
            }
            return found;
        }

        // -----------------------------------------------------------------
        // Roof sampling
        // -----------------------------------------------------------------

        private static void SampleRoofHits(Transform root, List<Collider> colliders, bool hasColliderBounds,
            Bounds colliderBounds, Vector3 min, Vector3 max, float groundY, List<SurfaceHit> hits,
            out int sampleCount, out float cellArea)
        {
            hits.Clear();
            sampleCount = 0;
            float sx = max.x - min.x;
            float sz = max.z - min.z;
            float spanX = Mathf.Max(0.5f, sx * 0.88f);
            float spanZ = Mathf.Max(0.5f, sz * 0.88f);
            int nx = Mathf.Clamp(Mathf.RoundToInt(spanX / 2.2f) + 1, 7, 21);
            int nz = Mathf.Clamp(Mathf.RoundToInt(spanZ / 2.2f) + 1, 7, 21);
            float xMin = (min.x + max.x) * 0.5f - spanX * 0.5f;
            float xMax = xMin + spanX;
            float zMin = (min.z + max.z) * 0.5f - spanZ * 0.5f;
            float zMax = zMin + spanZ;
            float stepX = nx > 1 ? spanX / (nx - 1) : spanX;
            float stepZ = nz > 1 ? spanZ / (nz - 1) : spanZ;
            cellArea = Mathf.Max(0.5f, Mathf.Max(stepX, 0.5f) * Mathf.Max(stepZ, 0.5f));

            float colliderTop = hasColliderBounds ? colliderBounds.max.y : max.y;
            float colliderBottom = hasColliderBounds ? colliderBounds.min.y : min.y;
            float rayStartY = Mathf.Max(max.y, colliderTop) + 2f;
            float rayMinY = Mathf.Min(min.y, colliderBottom);
            float maxDistance = rayStartY - rayMinY + 2f;

            for (int ix = 0; ix < nx; ix++)
            {
                float x = nx > 1 ? Mathf.Lerp(xMin, xMax, (float)ix / (nx - 1)) : (xMin + xMax) * 0.5f;
                for (int iz = 0; iz < nz; iz++)
                {
                    float z = nz > 1 ? Mathf.Lerp(zMin, zMax, (float)iz / (nz - 1)) : (zMin + zMax) * 0.5f;
                    sampleCount++;
                    SurfaceHit hit;
                    if (!RaycastOwn(root, colliders, new Vector3(x, rayStartY, z), Vector3.down, maxDistance, out hit))
                        continue;
                    if (hit.Normal.y < 0.55f)
                        continue;
                    if (hit.Point.y < groundY + 1f)
                        continue;
                    if (hit.Point.y > rayStartY + 0.5f)
                        continue;
                    hits.Add(hit);
                }
            }
        }

        private static bool SelectRoofAnchors(List<SurfaceHit> hits, Vector3 min, Vector3 max, float groundY,
            float cellArea, out Vector3 primary, out float roofY, out float primaryRadius, out Vector3 secondary,
            out bool hasSecondary, out float secondaryRadius)
        {
            primary = Vector3.zero;
            roofY = max.y - 0.25f;
            primaryRadius = 0f;
            secondary = Vector3.zero;
            hasSecondary = false;
            secondaryRadius = 0f;
            if (hits == null || hits.Count == 0)
                return false;

            hits.Sort((a, b) => b.Point.y.CompareTo(a.Point.y));
            float sx = max.x - min.x;
            float sz = max.z - min.z;
            float footprint = sx * sz;
            float minArea = Mathf.Clamp(footprint * 0.02f, 4f, 45f);
            int minHits = Mathf.Max(4, Mathf.CeilToInt(hits.Count * 0.03f));
            float bandHeight = Mathf.Clamp((max.y - groundY) * 0.04f, 1.5f, 4f);

            var plateaus = new List<Plateau>();
            CollectPlateaus(hits, bandHeight, minHits, minArea, cellArea, plateaus);
            if (plateaus.Count == 0)
            {
                CollectPlateaus(hits, bandHeight * 1.5f, Mathf.Max(3, (minHits * 3) / 4),
                    minArea * 0.4f, cellArea, plateaus);
            }
            if (plateaus.Count == 0)
                return false;

            var main = plateaus[0];
            roofY = main.Representative.y;
            primary = main.Representative + Vector3.up * RoofLift;
            primaryRadius = Mathf.Max(2f, main.Radius);

            float minSpacing = Mathf.Max(2f, Mathf.Min(sx, sz) * 0.10f);
            float minSqr = minSpacing * minSpacing;

            for (int i = 1; i < plateaus.Count; i++)
            {
                Vector3 rep = plateaus[i].Representative;
                float dx = rep.x - primary.x;
                float dz = rep.z - primary.z;
                if (dx * dx + dz * dz >= minSqr)
                {
                    secondary = rep + Vector3.up * RoofLift;
                    secondaryRadius = Mathf.Max(2f, plateaus[i].Radius);
                    hasSecondary = true;
                    break;
                }
            }
            if (!hasSecondary)
            {
                float bestSqr = minSqr;
                int bestIdx = -1;
                for (int i = main.Start; i < main.End; i++)
                {
                    Vector3 p = hits[i].Point;
                    float dx = p.x - primary.x;
                    float dz = p.z - primary.z;
                    float sqr = dx * dx + dz * dz;
                    if (sqr > bestSqr)
                    {
                        bestSqr = sqr;
                        bestIdx = i;
                    }
                }
                if (bestIdx >= 0)
                {
                    secondary = hits[bestIdx].Point + Vector3.up * RoofLift;
                    secondaryRadius = Mathf.Max(2f, main.Radius * 0.65f);
                    hasSecondary = true;
                }
            }
            return true;
        }

        private static void CollectPlateaus(List<SurfaceHit> sortedHits, float bandHeight, int minHits,
            float minArea, float cellArea, List<Plateau> result)
        {
            result.Clear();
            int i = 0;
            while (i < sortedHits.Count)
            {
                float topY = sortedHits[i].Point.y;
                int end = i;
                while (end < sortedHits.Count && sortedHits[end].Point.y >= topY - bandHeight)
                    end++;
                int count = end - i;
                float area = count * cellArea;
                if (count >= minHits && area >= minArea)
                {
                    float sumX = 0f;
                    float sumZ = 0f;
                    float minX = float.MaxValue, maxX = float.MinValue;
                    float minZ = float.MaxValue, maxZ = float.MinValue;
                    for (int k = i; k < end; k++)
                    {
                        Vector3 hp = sortedHits[k].Point;
                        sumX += hp.x;
                        sumZ += hp.z;
                        if (hp.x < minX) minX = hp.x;
                        if (hp.x > maxX) maxX = hp.x;
                        if (hp.z < minZ) minZ = hp.z;
                        if (hp.z > maxZ) maxZ = hp.z;
                    }
                    sumX /= count;
                    sumZ /= count;
                    float bestSqr = float.MaxValue;
                    int best = i;
                    for (int k = i; k < end; k++)
                    {
                        float dx = sortedHits[k].Point.x - sumX;
                        float dz = sortedHits[k].Point.z - sumZ;
                        float sqr = dx * dx + dz * dz;
                        if (sqr < bestSqr)
                        {
                            bestSqr = sqr;
                            best = k;
                        }
                    }
                    float radius = Mathf.Max(maxX - minX, maxZ - minZ) * 0.5f;
                    result.Add(new Plateau
                    {
                        Start = i,
                        End = end,
                        Count = count,
                        Representative = sortedHits[best].Point,
                        Area = area,
                        Radius = radius
                    });
                }
                i = end;
            }
        }

        // -----------------------------------------------------------------
        // Wall sampling
        // -----------------------------------------------------------------

        private static List<WallZone> SampleWallZones(Transform root, List<Collider> colliders, bool hasColliderBounds,
            Bounds colliderBounds, Vector3 min, Vector3 max, float groundY, float roofY, float roofHeight,
            int layers, float cx, float cz, System.Random rng, out int totalHits, out bool usedFallback)
        {
            totalHits = 0;
            usedFallback = false;
            if (colliders == null || colliders.Count == 0 || roofY <= groundY + 0.5f)
            {
                usedFallback = true;
                return BuildWallFallback(min, max, layers, cx, cz, groundY, roofHeight);
            }

            int zoneCount = layers * 4;
            var zones = new WallZone[zoneCount];
            for (int i = 0; i < zoneCount; i++)
                zones[i] = new WallZone { Side = i / layers, Layer = i % layers };

            float wallBottom = groundY + roofHeight * 0.06f;
            float wallTop = roofY - roofHeight * 0.05f;
            if (wallTop <= wallBottom + 0.2f)
            {
                wallBottom = groundY + 0.2f;
                wallTop = Mathf.Max(wallBottom + 0.2f, roofY - 0.2f);
            }
            int heightSamples = Mathf.Max(3, layers * 3);
            float heightStep = heightSamples > 1 ? (wallTop - wallBottom) / (heightSamples - 1) : 0f;

            float sx = max.x - min.x;
            float sz = max.z - min.z;
            float minX = min.x, maxX = max.x, minZ = min.z, maxZ = max.z;
            if (hasColliderBounds)
            {
                minX = Mathf.Min(minX, colliderBounds.min.x);
                maxX = Mathf.Max(maxX, colliderBounds.max.x);
                minZ = Mathf.Min(minZ, colliderBounds.min.z);
                maxZ = Mathf.Max(maxZ, colliderBounds.max.z);
            }
            float xStartPlus = maxX + 2f;
            float xStartMinus = minX - 2f;
            float zStartPlus = maxZ + 2f;
            float zStartMinus = minZ - 2f;
            float xRayLength = (xStartPlus - xStartMinus) + 1f;
            float zRayLength = (zStartPlus - zStartMinus) + 1f;

            const float lateralInset = 0.07f;
            for (int side = 0; side < 4; side++)
            {
                float sideWidth = side < 2 ? sz : sx;
                int lateralSamples = Mathf.Clamp(Mathf.RoundToInt(sideWidth / 2.5f), 7, 13);
                float lateralMin = side < 2 ? min.z + sz * lateralInset : min.x + sx * lateralInset;
                float lateralMax = side < 2 ? max.z - sz * lateralInset : max.x - sx * lateralInset;
                float lateralStep = lateralSamples > 1 ? (lateralMax - lateralMin) / (lateralSamples - 1) : 0f;
                float cellArea = Mathf.Max(0.01f, Mathf.Max(lateralStep, 0.1f) * Mathf.Max(heightStep, 0.1f));

                for (int l = 0; l < lateralSamples; l++)
                {
                    float lateral = lateralSamples > 1
                        ? Mathf.Lerp(lateralMin, lateralMax, (float)l / (lateralSamples - 1))
                        : (lateralMin + lateralMax) * 0.5f;
                    for (int h = 0; h < heightSamples; h++)
                    {
                        float y = heightSamples > 1
                            ? Mathf.Lerp(wallBottom, wallTop, (float)h / (heightSamples - 1))
                            : (wallBottom + wallTop) * 0.5f;
                        Vector3 origin;
                        Vector3 dir;
                        float maxDist;
                        switch (side)
                        {
                            case 0:
                                origin = new Vector3(xStartPlus, y, lateral);
                                dir = Vector3.left;
                                maxDist = xRayLength;
                                break;
                            case 1:
                                origin = new Vector3(xStartMinus, y, lateral);
                                dir = Vector3.right;
                                maxDist = xRayLength;
                                break;
                            case 2:
                                origin = new Vector3(lateral, y, zStartPlus);
                                dir = Vector3.back;
                                maxDist = zRayLength;
                                break;
                            default:
                                origin = new Vector3(lateral, y, zStartMinus);
                                dir = Vector3.forward;
                                maxDist = zRayLength;
                                break;
                        }

                        SurfaceHit hit;
                        if (!RaycastOwn(root, colliders, origin, dir, maxDist, out hit))
                            continue;
                        Vector3 n = hit.Normal;
                        if (Mathf.Abs(n.y) > 0.75f)
                            continue;
                        if (!IsOutwardForSide(n, side))
                            continue;
                        Vector3 p = hit.Point;
                        if (p.y < groundY + 0.2f || p.y > roofY + 0.3f)
                            continue;

                        // Clamp proxy collider hits to the visible render bounds so oversized collision
                        // meshes/boxes do not leave wall flames floating away from the facade.
                        p.x = Mathf.Clamp(p.x, min.x + 0.02f, max.x - 0.02f);
                        p.z = Mathf.Clamp(p.z, min.z + 0.02f, max.z - 0.02f);
                        p.y = Mathf.Clamp(p.y, groundY + 0.2f, Mathf.Max(groundY + 0.2f, roofY - 0.1f));

                        Vector3 horizontal = new Vector3(n.x, 0f, n.z);
                        if (horizontal.sqrMagnitude < 0.000001f)
                            continue;
                        horizontal.Normalize();

                        float frac = Mathf.Clamp01((p.y - groundY) / roofHeight);
                        int layer = Mathf.Clamp((int)(frac * layers), 0, layers - 1);
                        var zone = zones[side * layers + layer];
                        zone.Points.Add(p);
                        zone.Normals.Add(horizontal);
                        zone.HitCount++;
                        zone.Area += cellArea;
                        totalHits++;
                    }
                }
            }

            var valid = new List<WallZone>();
            for (int i = 0; i < zoneCount; i++)
            {
                var zone = zones[i];
                if (zone.HitCount < 2 || zone.Points.Count == 0)
                    continue;
                Vector3 sum = Vector3.zero;
                for (int j = 0; j < zone.Points.Count; j++)
                    sum += zone.Points[j];
                Vector3 center = sum / zone.Points.Count;
                float bestSqr = float.MaxValue;
                int bestIdx = 0;
                for (int j = 0; j < zone.Points.Count; j++)
                {
                    float dx = zone.Points[j].x - center.x;
                    float dy = zone.Points[j].y - center.y;
                    float dz = zone.Points[j].z - center.z;
                    float sqr = dx * dx + dy * dy + dz * dz;
                    if (sqr < bestSqr)
                    {
                        bestSqr = sqr;
                        bestIdx = j;
                    }
                }
                zone.BestPos = zone.Points[bestIdx];
                zone.BestNormal = zone.Normals[bestIdx];
                zone.Has = true;

                // Size the wall-side flame sheet from the zone's sampled lateral span and layer height.
                float latMin = float.MaxValue;
                float latMax = float.MinValue;
                float yMin = float.MaxValue;
                float yMax = float.MinValue;
                for (int j = 0; j < zone.Points.Count; j++)
                {
                    Vector3 pt = zone.Points[j];
                    float lateralCoord = zone.Side < 2 ? pt.z : pt.x;
                    if (lateralCoord < latMin) latMin = lateralCoord;
                    if (lateralCoord > latMax) latMax = lateralCoord;
                    if (pt.y < yMin) yMin = pt.y;
                    if (pt.y > yMax) yMax = pt.y;
                }
                float sheetWidth = Mathf.Clamp((latMax - latMin) + 2.5f, 4.5f, 18f);
                float sheetHeight = Mathf.Clamp((roofHeight / layers) * 0.85f, 4.5f, 12f);
                zone.FireScale = Mathf.Max(sheetWidth / WallFireTemplateWidth, sheetHeight / WallFireTemplateHeight);

                // Pre-sample randomized validated points within this zone so different buildings/sheets do not
                // line up on the ray-grid centroids.
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    float lateral = NextFloat(rng, latMin, latMax);
                    float sampleY = NextFloat(rng, yMin, yMax);
                    Vector3 candidatePoint, candidateNormal;
                    if (TrySampleWallPoint(root, colliders, zone.Side, lateral, sampleY,
                            xStartPlus, xStartMinus, zStartPlus, zStartMinus, xRayLength, zRayLength,
                            min, max, groundY, roofY, out candidatePoint, out candidateNormal))
                    {
                        zone.CandidatePoints.Add(candidatePoint);
                        zone.CandidateNormals.Add(candidateNormal);
                    }
                }
                if (zone.CandidatePoints.Count == 0)
                {
                    zone.CandidatePoints.Add(zone.BestPos);
                    zone.CandidateNormals.Add(zone.BestNormal);
                }
                valid.Add(zone);
            }

            if (valid.Count == 0)
            {
                usedFallback = true;
                return BuildWallFallback(min, max, layers, cx, cz, groundY, roofHeight);
            }
            return valid;
        }

        private static bool TrySampleWallPoint(Transform root, List<Collider> colliders, int side, float lateral, float y,
            float xStartPlus, float xStartMinus, float zStartPlus, float zStartMinus, float xRayLength, float zRayLength,
            Vector3 min, Vector3 max, float groundY, float roofY, out Vector3 point, out Vector3 normal)
        {
            point = Vector3.zero;
            normal = Vector3.zero;
            Vector3 origin;
            Vector3 dir;
            float maxDist;
            switch (side)
            {
                case 0:
                    origin = new Vector3(xStartPlus, y, lateral);
                    dir = Vector3.left;
                    maxDist = xRayLength;
                    break;
                case 1:
                    origin = new Vector3(xStartMinus, y, lateral);
                    dir = Vector3.right;
                    maxDist = xRayLength;
                    break;
                case 2:
                    origin = new Vector3(lateral, y, zStartPlus);
                    dir = Vector3.back;
                    maxDist = zRayLength;
                    break;
                default:
                    origin = new Vector3(lateral, y, zStartMinus);
                    dir = Vector3.forward;
                    maxDist = zRayLength;
                    break;
            }
            SurfaceHit hit;
            if (!RaycastOwn(root, colliders, origin, dir, maxDist, out hit))
                return false;
            if (Mathf.Abs(hit.Normal.y) > 0.75f || !IsOutwardForSide(hit.Normal, side))
                return false;
            Vector3 p = hit.Point;
            if (p.y < groundY + 0.2f || p.y > roofY + 0.3f)
                return false;
            p.x = Mathf.Clamp(p.x, min.x + 0.02f, max.x - 0.02f);
            p.z = Mathf.Clamp(p.z, min.z + 0.02f, max.z - 0.02f);
            p.y = Mathf.Clamp(p.y, groundY + 0.2f, Mathf.Max(groundY + 0.2f, roofY - 0.1f));
            Vector3 horizontal = new Vector3(hit.Normal.x, 0f, hit.Normal.z);
            if (horizontal.sqrMagnitude < 0.000001f)
                return false;
            horizontal.Normalize();
            point = p;
            normal = horizontal;
            return true;
        }

        private static bool IsOutwardForSide(Vector3 normal, int side)
        {
            switch (side)
            {
                case 0:
                    return normal.x >= 0.35f && Mathf.Abs(normal.x) >= Mathf.Abs(normal.z);
                case 1:
                    return normal.x <= -0.35f && Mathf.Abs(normal.x) >= Mathf.Abs(normal.z);
                case 2:
                    return normal.z >= 0.35f && Mathf.Abs(normal.z) >= Mathf.Abs(normal.x);
                default:
                    return normal.z <= -0.35f && Mathf.Abs(normal.z) >= Mathf.Abs(normal.x);
            }
        }

        private static List<WallZone> BuildWallFallback(Vector3 min, Vector3 max, int layers, float cx, float cz,
            float groundY, float roofHeight)
        {
            float y = groundY + roofHeight * 0.62f;
            Vector3[] positions =
            {
                new Vector3(max.x + 0.8f, y, cz),
                new Vector3(min.x - 0.8f, y, cz),
                new Vector3(cx, y, max.z + 0.8f),
                new Vector3(cx, y, min.z - 0.8f)
            };
            Vector3[] normals =
            {
                Vector3.right, Vector3.left, Vector3.forward, Vector3.back
            };
            var valid = new List<WallZone>(4);
            for (int s = 0; s < 4; s++)
            {
                valid.Add(new WallZone
                {
                    Side = s,
                    Layer = layers - 1,
                    Area = 1f,
                    HitCount = 1,
                    BestPos = positions[s],
                    BestNormal = normals[s],
                    FireScale = 1f,
                    Has = true
                });
            }
            return valid;
        }

        private static List<WallZone> SelectWallZones(List<WallZone> valid, MapBuildingArchetype archetype,
            System.Random rng, out int stage2Count, out int stage3Count)
        {
            int validCount = valid.Count;
            int cap = archetype == MapBuildingArchetype.HighRise ? 12 :
                      (archetype == MapBuildingArchetype.MidRise ? 8 : 5);
            stage3Count = Mathf.Min(validCount, cap);
            stage2Count = Mathf.Clamp(Mathf.RoundToInt(validCount * 0.35f), 1, Mathf.Max(1, stage3Count));
            stage2Count = Mathf.Min(stage2Count, stage3Count);

            var selected = new List<WallZone>(stage3Count);
            if (validCount == 0)
                return selected;

            int maxLayerCount;
            MaxLayer(valid, out maxLayerCount);
            int layers = maxLayerCount + 1;
            var sideSelected = new int[4];
            var layerSelected = new int[layers];
            var used = new bool[validCount];

            for (int t = 0; t < stage3Count; t++)
            {
                int bestIdx = -1;
                float bestScore = -1f;
                for (int i = 0; i < validCount; i++)
                {
                    if (used[i]) continue;
                    var z = valid[i];
                    float jitter = 0.82f + 0.36f * NextFloat(rng, 0f, 1f);
                    float score = (z.Area * jitter) /
                                  ((1f + 0.9f * sideSelected[z.Side]) * (1f + 0.20f * layerSelected[z.Layer]));
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestIdx = i;
                    }
                }
                if (bestIdx < 0) break;
                used[bestIdx] = true;
                var pick = valid[bestIdx];
                sideSelected[pick.Side]++;
                layerSelected[pick.Layer]++;
                selected.Add(pick);
            }
            stage3Count = selected.Count;
            stage2Count = Mathf.Min(stage2Count, stage3Count);
            return selected;
        }

        private static void MaxLayer(List<WallZone> zones, out int maxLayer)
        {
            maxLayer = 0;
            for (int i = 0; i < zones.Count; i++)
                if (zones[i].Layer > maxLayer) maxLayer = zones[i].Layer;
        }

        // -----------------------------------------------------------------
        // Renderer bounds / dependent objects
        // -----------------------------------------------------------------

        private static List<Transform> CollectDependentChildren(MapBuilding building)
        {
            var result = new List<Transform>();
            if (building == null || DependentObjectsField == null)
                return result;
            try
            {
                var deps = DependentObjectsField.GetValue(building) as System.Collections.IEnumerable;
                if (deps == null) return result;
                foreach (object obj in deps)
                {
                    var go = obj as GameObject;
                    if (go != null) result.Add(go.transform);
                }
            }
            catch
            {
                // ignore dependency reflection issues
            }
            return result;
        }

        private static bool IsExcluded(Transform t, List<Transform> excluded)
        {
            if (t == null || excluded == null || excluded.Count == 0)
                return false;
            for (int i = 0; i < excluded.Count; i++)
            {
                var e = excluded[i];
                if (e != null && (t == e || t.IsChildOf(e)))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Legacy world-AABB-to-local bounds pass (also used for smoke anchors and archetype tiering).
        /// </summary>
        private static bool TryGetLocalBounds(Transform root, List<Transform> excluded, out Bounds localBounds)
        {
            localBounds = new Bounds();
            if (root == null)
                return false;

            var renderers = root.GetComponentsInChildren<MeshRenderer>(true);
            bool has = false;
            Vector3 min = Vector3.zero;
            Vector3 max = Vector3.zero;

            for (int i = 0; i < renderers.Length; i++)
            {
                var renderer = renderers[i];
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                    continue;
                if (IsExcluded(renderer.transform, excluded))
                    continue;
                Bounds wb = renderer.bounds;
                Vector3 wc = wb.center;
                Vector3 we = wb.extents;
                for (int c = 0; c < 8; c++)
                {
                    Vector3 corner = new Vector3(
                        wc.x + ((c & 1) == 0 ? -we.x : we.x),
                        wc.y + ((c & 2) == 0 ? -we.y : we.y),
                        wc.z + ((c & 4) == 0 ? -we.z : we.z));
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
            localBounds.SetMinMax(min, max);
            return true;
        }

        /// <summary>
        /// Tighter root-local render bounds from each renderer's localBounds (no vertex access);
        /// avoids the yaw-rotation inflation of the legacy world-AABB pass.
        /// </summary>
        private static bool TryGetTightLocalBounds(Transform root, List<Transform> excluded, out Bounds localBounds)
        {
            localBounds = new Bounds();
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
            Matrix4x4 worldToRoot = root.worldToLocalMatrix;
            bool has = false;
            Vector3 min = Vector3.zero;
            Vector3 max = Vector3.zero;
            for (int i = 0; i < renderers.Length; i++)
            {
                var renderer = renderers[i];
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                    continue;
                if (IsExcluded(renderer.transform, excluded))
                    continue;
                Bounds lb;
                try
                {
                    lb = renderer.localBounds;
                }
                catch
                {
                    continue;
                }
                if (lb.size.sqrMagnitude < 0.0001f)
                    continue;
                Matrix4x4 m = worldToRoot * renderer.transform.localToWorldMatrix;
                Vector3 lc = lb.center;
                Vector3 le = lb.extents;
                for (int c = 0; c < 8; c++)
                {
                    Vector3 corner = new Vector3(
                        lc.x + ((c & 1) == 0 ? -le.x : le.x),
                        lc.y + ((c & 2) == 0 ? -le.y : le.y),
                        lc.z + ((c & 4) == 0 ? -le.z : le.z));
                    Vector3 lp = m.MultiplyPoint3x4(corner);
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
            localBounds.SetMinMax(min, max);
            return true;
        }
    }
}
