using System;
using System.Collections.Generic;
using UnityEngine;

namespace NOMansFire
{
    public enum FireSize
    {
        Tiny = 0,
        Small = 1,
        Medium = 2,
        UpperMedium = 3,
        Large = 4
    }

    public sealed class FireAnchor
    {
        public Vector3 LocalPosition;
        public int Stage;
        public FireSize Size;
        public float Scale;

        public FireAnchor(float x, float y, float z, int stage, FireSize size, float scale)
        {
            LocalPosition = new Vector3(x, y, z);
            Stage = stage;
            Size = size;
            Scale = scale;
        }
    }

    public sealed class WreckFireSpec
    {
        public Vector3 LocalPosition;
        public FireSize Size;
        public float Scale;
        public float DurationSeconds;

        public WreckFireSpec(float x, float y, float z, FireSize size, float scale, float durationSeconds)
        {
            LocalPosition = new Vector3(x, y, z);
            Size = size;
            Scale = scale;
            DurationSeconds = durationSeconds;
        }
    }

    public sealed class BuildingFireProfile
    {
        public string Key;
        public float BurnDps;
        public float HeatDps;
        public float HeatRadius;
        public Vector3 HeatOrigin;
        public FireAnchor[] Anchors;
        public WreckFireSpec Wreck;
        public float SpreadResistance = 1f;
        public bool IsGenerated;
    }

    /// <summary>
    /// Per-building fire behavior. Anchor coordinates are prefab-root local space (see building mesh bounds).
    /// Ground-level anchors, HeatOrigin and Wreck already include the building's placement offset:
    /// a placed unit's root is raised by definition.spawnOffset.y, so local ground is y = -spawnOffset.y.
    /// BurnDps/HeatDps are calibrated in raw building HP per second at fire stage 2; the plugin converts
    /// them to a fireDamage value using each target part's fire armor and fire tolerance.
    /// </summary>
    public static class FireProfiles
    {
        private static readonly Dictionary<string, BuildingFireProfile> Profiles =
            new Dictionary<string, BuildingFireProfile>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, BuildingFireProfile> GeneratedProfiles =
            new Dictionary<string, BuildingFireProfile>(StringComparer.OrdinalIgnoreCase);

        static FireProfiles()
        {
            // Large aircraft hangar: 80 x 120 m footprint, arched roof top at local Y ~29.
            Add(new BuildingFireProfile
            {
                Key = "hangar_large1",
                BurnDps = 0.55f,
                HeatDps = 0.25f,
                HeatRadius = 20f,
                HeatOrigin = new Vector3(0f, 1.0f, 0f),
                Anchors = new[]
                {
                    new FireAnchor(0f, 29.5f, -18f, 1, FireSize.Medium, 1.0f),
                    new FireAnchor(0f, 29.5f, 18f, 2, FireSize.Medium, 1.0f),
                    new FireAnchor(64f, 0.8f, -15f, 3, FireSize.Large, 0.9f)
                },
                Wreck = new WreckFireSpec(0f, 1.0f, 0f, FireSize.Large, 0.9f, 75f)
            });

            // Medium aircraft hangar: roof top local Y ~14.
            Add(new BuildingFireProfile
            {
                Key = "hangar_med",
                BurnDps = 0.55f,
                HeatDps = 0.22f,
                HeatRadius = 16f,
                HeatOrigin = new Vector3(0f, 1.0f, 0f),
                Anchors = new[]
                {
                    new FireAnchor(0f, 14.4f, -6f, 1, FireSize.Medium, 0.85f),
                    new FireAnchor(0f, 14.4f, 8f, 2, FireSize.UpperMedium, 0.95f),
                    new FireAnchor(-41.5f, 0.6f, 0f, 3, FireSize.Large, 0.75f)
                },
                Wreck = new WreckFireSpec(0f, 1.0f, 0f, FireSize.Medium, 0.95f, 60f)
            });

            // Vehicle depot: above-ground shell top local Y ~12.5; vanilla wreck already has persistent smoke.
            Add(new BuildingFireProfile
            {
                Key = "VehicleDepot1",
                BurnDps = 0.60f,
                HeatDps = 0.25f,
                HeatRadius = 16f,
                HeatOrigin = new Vector3(0f, 1.0f, 0f),
                Anchors = new[]
                {
                    new FireAnchor(-12f, 12.8f, -12f, 1, FireSize.UpperMedium, 0.95f),
                    new FireAnchor(12f, 12.8f, 12f, 2, FireSize.Medium, 0.9f),
                    new FireAnchor(35.5f, 0.8f, 0f, 3, FireSize.Large, 0.8f)
                },
                Wreck = new WreckFireSpec(0f, 1.0f, 0f, FireSize.UpperMedium, 0.9f, 60f)
            });

            // Control tower: root pivot is mid-tower; cab top local Y ~33, base local Y ~0.8.
            Add(new BuildingFireProfile
            {
                Key = "controlTower1",
                BurnDps = 0.60f,
                HeatDps = 0.20f,
                HeatRadius = 12f,
                HeatOrigin = new Vector3(0f, -19.7f, 0f),
                Anchors = new[]
                {
                    new FireAnchor(0f, 33f, 0f, 1, FireSize.UpperMedium, 0.7f),
                    new FireAnchor(-11f, 24f, -5.5f, 2, FireSize.UpperMedium, 0.6f),
                    new FireAnchor(9.5f, -19.7f, 2.5f, 3, FireSize.Medium, 0.8f)
                },
                Wreck = new WreckFireSpec(0f, -19.7f, 0f, FireSize.Medium, 0.85f, 60f)
            });

            // Guard tower: root pivot is at/near the top platform; body extends down to local Y ~-21.7.
            Add(new BuildingFireProfile
            {
                Key = "guardTower1",
                BurnDps = 0.55f,
                HeatDps = 0.15f,
                HeatRadius = 8f,
                HeatOrigin = new Vector3(2.9f, -10f, 0f),
                Anchors = new[]
                {
                    new FireAnchor(0.5f, 1.6f, 0f, 1, FireSize.Small, 0.8f),
                    new FireAnchor(2.9f, -6f, 0f, 2, FireSize.Small, 0.9f),
                    new FireAnchor(2.9f, -9.5f, 0f, 3, FireSize.UpperMedium, 0.6f)
                },
                Wreck = new WreckFireSpec(2.9f, -9.8f, 0f, FireSize.Small, 0.8f, 45f)
            });

            // Radar station: vanilla wreck already has lingering fire + smoke, so no extra wreck fire.
            Add(new BuildingFireProfile
            {
                Key = "radarStation1",
                BurnDps = 0.60f,
                HeatDps = 0.22f,
                HeatRadius = 16f,
                HeatOrigin = new Vector3(-5f, -9.2f, -1.5f),
                Anchors = new[]
                {
                    new FireAnchor(0f, 22.5f, 0f, 1, FireSize.UpperMedium, 0.8f),
                    new FireAnchor(-19f, -9.2f, -1.5f, 2, FireSize.Medium, 0.85f),
                    new FireAnchor(9f, -9.2f, -1.5f, 3, FireSize.Large, 0.8f)
                },
                Wreck = null
            });

            // Fuel depot: burns fast; vanilla wreck already carries a large fuel fire + fireball.
            Add(new BuildingFireProfile
            {
                Key = "fuelTank1",
                BurnDps = 1.10f,
                HeatDps = 0.35f,
                HeatRadius = 26f,
                HeatOrigin = new Vector3(0f, -2.1f, 0f),
                Anchors = new[]
                {
                    new FireAnchor(0f, 11.3f, 0f, 1, FireSize.Medium, 1.0f),
                    new FireAnchor(16.2f, -2.3f, 0f, 2, FireSize.UpperMedium, 1.0f),
                    new FireAnchor(-16.2f, -2.3f, 0f, 3, FireSize.Large, 0.9f)
                },
                Wreck = null
            });

            // Storage tank: early fires on the tank roof; vanilla explosion + fire_storagetank still fire at low HP.
            Add(new BuildingFireProfile
            {
                Key = "storageTank",
                BurnDps = 0.90f,
                HeatDps = 0.40f,
                HeatRadius = 32f,
                HeatOrigin = new Vector3(0f, -1.0f, 13.5f),
                Anchors = new[]
                {
                    new FireAnchor(0f, 38.8f, 13.5f, 1, FireSize.Medium, 1.1f),
                    new FireAnchor(-35f, 38.8f, -20f, 2, FireSize.UpperMedium, 1.0f),
                    new FireAnchor(35f, 38.8f, 45f, 3, FireSize.Large, 1.0f)
                },
                Wreck = null
            });

            // Large factory: roof top local Y ~14.9, ground-level perimeter anchor at front wall.
            Add(new BuildingFireProfile
            {
                Key = "factory_large",
                BurnDps = 0.55f,
                HeatDps = 0.30f,
                HeatRadius = 26f,
                HeatOrigin = new Vector3(-20f, -9.7f, -20f),
                Anchors = new[]
                {
                    new FireAnchor(-60f, 15.3f, -15f, 1, FireSize.Medium, 1.05f),
                    new FireAnchor(30f, 15.3f, 10f, 2, FireSize.Medium, 1.0f),
                    new FireAnchor(-20f, 15.3f, 40f, 3, FireSize.Large, 1.0f)
                },
                Wreck = new WreckFireSpec(-60f, -9.7f, -71f, FireSize.Large, 0.9f, 90f)
            });

            // Vertical factory: tall tower, top local Y ~49; lower wall anchor near wall lamps at local Y ~-17.5.
            Add(new BuildingFireProfile
            {
                Key = "factory_tall",
                BurnDps = 0.55f,
                HeatDps = 0.28f,
                HeatRadius = 22f,
                HeatOrigin = new Vector3(-48.7f, -24.25f, 0f),
                Anchors = new[]
                {
                    new FireAnchor(20f, 49.6f, 18f, 1, FireSize.Medium, 1.0f),
                    new FireAnchor(-12f, 45f, 0f, 2, FireSize.UpperMedium, 1.0f),
                    new FireAnchor(-48.7f, -17.5f, 15.5f, 3, FireSize.Large, 0.9f)
                },
                Wreck = null
            });

            // Refinery: stack tops at local Y ~32; high tower at local Y ~88. Vanilla fireball fires at death.
            Add(new BuildingFireProfile
            {
                Key = "refinery_main",
                BurnDps = 0.80f,
                HeatDps = 0.40f,
                HeatRadius = 30f,
                HeatOrigin = new Vector3(0f, -32f, 0f),
                Anchors = new[]
                {
                    new FireAnchor(7f, 32f, 38.7f, 1, FireSize.Medium, 1.0f),
                    new FireAnchor(-50f, 88f, -11f, 2, FireSize.Medium, 0.95f),
                    new FireAnchor(-104f, 32f, 38.7f, 3, FireSize.Large, 0.9f)
                },
                Wreck = null
            });

            // Enrichment plant: wide industrial roof at local Y ~44.7, ground perimeter anchor at local Y ~0.8.
            Add(new BuildingFireProfile
            {
                Key = "enrichmentPlant1",
                BurnDps = 0.55f,
                HeatDps = 0.30f,
                HeatRadius = 26f,
                HeatOrigin = new Vector3(0f, -9.2f, 30f),
                Anchors = new[]
                {
                    new FireAnchor(-103f, 45.2f, 58f, 1, FireSize.Medium, 1.0f),
                    new FireAnchor(15f, 45.2f, 58f, 2, FireSize.Medium, 1.0f),
                    new FireAnchor(125f, 45.2f, 58f, 3, FireSize.Large, 0.9f)
                },
                Wreck = new WreckFireSpec(0f, -9.2f, 64f, FireSize.Large, 0.9f, 90f)
            });
        }

        private static void Add(BuildingFireProfile profile)
        {
            Profiles[profile.Key] = profile;
        }

        public static bool TryGet(string key, out BuildingFireProfile profile)
        {
            if (string.IsNullOrEmpty(key))
            {
                profile = null;
                return false;
            }
            if (Profiles.TryGetValue(key, out profile))
                return true;
            return GeneratedProfiles.TryGetValue(key, out profile);
        }

        /// <summary>
        /// Returns an existing profile or auto-generates and caches a generic profile from the building's
        /// rendered bounds and critical parts so every functional building can burn.
        /// </summary>
        public static BuildingFireProfile GetOrCreateGeneric(string key, Transform root, List<UnitPart> parts)
        {
            if (string.IsNullOrEmpty(key) || root == null)
                return null;
            BuildingFireProfile existing;
            if (TryGet(key, out existing))
                return existing;

            Bounds bounds;
            if (!TryGetLocalBounds(root, out bounds))
                return null;
            Vector3 min = bounds.min;
            Vector3 max = bounds.max;
            float sx = max.x - min.x;
            float sy = max.y - min.y;
            float sz = max.z - min.z;
            if (sx < 1f || sz < 1f || sy < 1.5f)
                return null;

            float cx = (min.x + max.x) * 0.5f;
            float cz = (min.z + max.z) * 0.5f;
            float footprint = sx * sz;
            float dim = Mathf.Sqrt(footprint);
            float scale = Mathf.Clamp(dim / 22f, 0.75f, 1.5f);
            bool large = footprint > 450f;
            float groundY = min.y + Mathf.Max(0.7f, sy * 0.04f);
            float topY = max.y - 0.35f;

            string lower = key.ToLowerInvariant();
            bool hardened = lower.Contains("bunker") || lower.Contains("hardened") || lower.Contains("shelter") ||
                            lower.Contains("dam") || lower.Contains("habitat") || lower.Contains("palace") ||
                            lower.Contains("pillbox") || lower.Contains("emplacement") || lower.Contains("fortif");
            float resistance = hardened ? 0.45f : 1f;

            float totalHp = 0f;
            if (parts != null)
            {
                for (int i = 0; i < parts.Count; i++)
                {
                    var part = parts[i];
                    if (part != null && part.hitPoints > 0f)
                        totalHp += part.hitPoints;
                }
            }
            if (totalHp <= 0f) totalHp = 150f;
            float burnDps = Mathf.Clamp(totalHp / 300f, 0.35f, 2.0f) * resistance;
            float heatDps = Mathf.Clamp(0.20f + dim * 0.002f, 0.18f, 0.38f) * resistance;
            float heatRadius = Mathf.Clamp(dim * 0.55f, 12f, 30f);

            var anchors = new List<FireAnchor>(5);
            // Stage 1: roof/upper fire.
            anchors.Add(new FireAnchor(cx, topY, cz, 1, large ? FireSize.Medium : FireSize.Small, scale * 1.1f));
            // Stage 2: two upper-side fires.
            anchors.Add(new FireAnchor(cx - sx * 0.28f, max.y - sy * 0.18f, cz - sz * 0.25f, 2,
                FireSize.Medium, scale * 0.95f));
            anchors.Add(new FireAnchor(cx + sx * 0.28f, max.y - sy * 0.18f, cz + sz * 0.25f, 2,
                FireSize.Medium, scale * 0.95f));
            // Stage 3: larger roof fire plus lower/side fire.
            anchors.Add(new FireAnchor(cx, max.y - 0.15f, cz, 3, large ? FireSize.Large : FireSize.Medium, scale * 0.95f));
            anchors.Add(new FireAnchor(cx + sx * 0.34f, groundY + sy * 0.15f, cz - sz * 0.34f, 3,
                FireSize.Medium, scale * 0.9f));

            var profile = new BuildingFireProfile
            {
                Key = key,
                BurnDps = burnDps,
                HeatDps = heatDps,
                HeatRadius = heatRadius,
                HeatOrigin = new Vector3(cx, groundY, cz),
                Anchors = anchors.ToArray(),
                Wreck = new WreckFireSpec(cx, groundY, cz, large ? FireSize.Large : FireSize.Medium,
                    Mathf.Clamp(scale * 0.8f, 0.6f, 0.95f), 55f),
                SpreadResistance = resistance,
                IsGenerated = true
            };
            GeneratedProfiles[key] = profile;
            var cfg = NOMansFirePlugin.ModConfig;
            if (cfg != null && cfg.DebugLogging.Value && NOMansFirePlugin.Log != null)
                NOMansFirePlugin.Log.LogInfo("NO Mans Fire: generated generic fire profile for " + key +
                    " (size=" + sx.ToString("F1") + "x" + sy.ToString("F1") + "x" + sz.ToString("F1") +
                    ", burnDps=" + burnDps.ToString("F2") + ", heatR=" + heatRadius.ToString("F1") + ")");
            return profile;
        }

        private static bool TryGetLocalBounds(Transform root, out Bounds localBounds)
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
            bool has = false;
            Vector3 min = Vector3.zero;
            Vector3 max = Vector3.zero;
            for (int i = 0; i < renderers.Length; i++)
            {
                var renderer = renderers[i];
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                    continue;
                Bounds wb = renderer.bounds;
                Vector3 c = wb.center;
                Vector3 e = wb.extents;
                for (int k = 0; k < 8; k++)
                {
                    Vector3 corner = new Vector3(
                        c.x + ((k & 1) == 0 ? -e.x : e.x),
                        c.y + ((k & 2) == 0 ? -e.y : e.y),
                        c.z + ((k & 4) == 0 ? -e.z : e.z));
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

        public static IEnumerable<BuildingFireProfile> All
        {
            get
            {
                var list = new List<BuildingFireProfile>(Profiles.Values);
                list.AddRange(GeneratedProfiles.Values);
                return list;
            }
        }

        public static int AllCount
        {
            get { return Profiles.Count + GeneratedProfiles.Count; }
        }
    }
}
