using System.Collections.Generic;
using UnityEngine;

namespace NOMansFire
{
    internal enum FireLodTier
    {
        Off = 0,
        Far = 1,
        Medium = 2,
        Full = 3
    }

    /// <summary>
    /// Global LOD and light budget manager for burning map city buildings. Keeps full detail for the
    /// largest on-screen fires, medium detail for the next tier, cheap roof+smoke detail for the rest
    /// (up to a global cap), and pauses emitters for off-screen or over-budget buildings.
    /// </summary>
    internal static class MapFireLod
    {
        private const float TickInterval = 0.4f;
        private const int MaxFullBuildings = 64;
        private const int MaxMediumBuildings = 128;
        private const int MaxFarBuildings = 300;
        private const int MaxActiveFireLights = 32;

        private static readonly List<BurningMapBuilding> Buildings = new List<BurningMapBuilding>();
        private static readonly List<BurningMapBuilding> VisibleCandidates = new List<BurningMapBuilding>();
        private static readonly HashSet<BurningMapBuilding> LightWinners = new HashSet<BurningMapBuilding>();
        private static readonly Plane[] FrustumPlanes = new Plane[6];
        private static readonly System.Comparison<BurningMapBuilding> ScreenRadiusComparison = CompareByScreenRadius;
        private static float _nextTickTime;
        private static int _lastLoggedVisible = -1;
        private static int _lastLoggedFull = -1;
        private static int _lastLoggedMedium = -1;
        private static int _lastLoggedFar = -1;
        private static int _lastLoggedLights = -1;

        internal static void Register(BurningMapBuilding building)
        {
            if (building == null)
                return;
            if (!Buildings.Contains(building))
                Buildings.Add(building);
        }

        internal static void Unregister(BurningMapBuilding building)
        {
            if (building != null)
                Buildings.Remove(building);
        }

        internal static void Tick()
        {
            if (Time.unscaledTime < _nextTickTime)
                return;
            _nextTickTime = Time.unscaledTime + TickInterval;

            for (int i = Buildings.Count - 1; i >= 0; i--)
            {
                var b = Buildings[i];
                if (b == null || b.IsDead)
                    Buildings.RemoveAt(i);
            }
            if (Buildings.Count == 0)
                return;

            Camera cam = FindCamera();
            if (cam == null)
                return;
            try
            {
                GeometryUtility.CalculateFrustumPlanes(cam, FrustumPlanes);
            }
            catch
            {
                return;
            }

            for (int i = 0; i < Buildings.Count; i++)
            {
                var b = Buildings[i];
                if (b != null)
                    b.EvaluateLod(cam, FrustumPlanes);
            }

            VisibleCandidates.Clear();
            for (int i = 0; i < Buildings.Count; i++)
            {
                var b = Buildings[i];
                if (b == null || !b.HasActiveFire || b.LodScreenRadius <= 0f)
                    continue;
                VisibleCandidates.Add(b);
            }
            VisibleCandidates.Sort(ScreenRadiusComparison);

            int count = VisibleCandidates.Count;
            int fullEnd = Mathf.Min(MaxFullBuildings, count);
            int mediumEnd = Mathf.Min(MaxFullBuildings + MaxMediumBuildings, count);
            int farEnd = Mathf.Min(MaxFullBuildings + MaxMediumBuildings + MaxFarBuildings, count);
            for (int i = 0; i < count; i++)
            {
                FireLodTier tier = i < fullEnd ? FireLodTier.Full :
                                   (i < mediumEnd ? FireLodTier.Medium :
                                   (i < farEnd ? FireLodTier.Far : FireLodTier.Off));
                VisibleCandidates[i].SetRequestedLodTier(tier);
            }
            for (int i = 0; i < Buildings.Count; i++)
            {
                var b = Buildings[i];
                if (b != null && b.HasActiveFire)
                    b.ApplyRequestedLodTier();
            }

            int lightCount = Mathf.Min(MaxActiveFireLights, count);
            LightWinners.Clear();
            for (int i = 0; i < lightCount; i++)
                LightWinners.Add(VisibleCandidates[i]);
            for (int i = 0; i < Buildings.Count; i++)
            {
                var b = Buildings[i];
                if (b == null)
                    continue;
                bool desired = b.HasActiveFire && LightWinners.Contains(b);
                if (b.FireLightGranted != desired)
                    b.SetFireLightGranted(desired);
            }

            var cfg = NOMansFirePlugin.ModConfig;
            if (cfg != null && cfg.DebugLogging.Value && NOMansFirePlugin.Log != null)
            {
                if (count != _lastLoggedVisible || lightCount != _lastLoggedLights ||
                    fullEnd != _lastLoggedFull || (mediumEnd - fullEnd) != _lastLoggedMedium ||
                    (farEnd - mediumEnd) != _lastLoggedFar)
                {
                    _lastLoggedVisible = count;
                    _lastLoggedFull = fullEnd;
                    _lastLoggedMedium = mediumEnd - fullEnd;
                    _lastLoggedFar = farEnd - mediumEnd;
                    _lastLoggedLights = lightCount;
                    NOMansFirePlugin.Log.LogInfo("NO Mans Fire: [firelights] visibleBurning=" + count +
                        " full=" + fullEnd + " medium=" + (mediumEnd - fullEnd) +
                        " far=" + (farEnd - mediumEnd) + " off=" + (count - farEnd) +
                        " lights=" + lightCount);
                }
            }
        }

        private static int CompareByScreenRadius(BurningMapBuilding a, BurningMapBuilding b)
        {
            return b.LodScreenRadius.CompareTo(a.LodScreenRadius);
        }

        private static Camera FindCamera()
        {
            Camera cam = Camera.main;
            if (cam != null && cam.isActiveAndEnabled)
                return cam;
            cam = null;
            var cameras = Camera.allCameras;
            for (int i = 0; i < cameras.Length; i++)
            {
                var c = cameras[i];
                if (c != null && c.isActiveAndEnabled && (cam == null || c.depth > cam.depth))
                    cam = c;
            }
            return cam;
        }
    }
}
