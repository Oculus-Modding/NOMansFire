using System;
using System.Collections.Generic;
using UnityEngine;

namespace NOMansFire
{
    internal static class FireTuning
    {
        internal static readonly float[] StageBurnFactor = { 0f, 0.6f, 1.0f, 1.4f };
        internal static readonly float[] StageHeatFactor = { 0f, 0.4f, 0.75f, 1.0f };
        internal static readonly float[] StageHeatRadiusFactor = { 0f, 0.55f, 0.8f, 1.0f };

        private const int MaxHeatTargetsPerPulse = 64;
        private static readonly Collider[] HeatOverlapBuffer = new Collider[256];

        internal static AnimationCurve Curve(params float[] timeValuePairs)
        {
            int count = timeValuePairs.Length / 2;
            if (count < 2)
                throw new ArgumentException("Curve needs at least two keys");
            var keys = new Keyframe[count];
            for (int i = 0; i < count; i++)
            {
                float time = timeValuePairs[i * 2];
                float value = timeValuePairs[i * 2 + 1];
                float slope;
                if (i == 0)
                    slope = (timeValuePairs[3] - value) / Mathf.Max(0.0001f, timeValuePairs[2] - time);
                else if (i == count - 1)
                    slope = (value - timeValuePairs[(count - 2) * 2 + 1]) / Mathf.Max(0.0001f, time - timeValuePairs[(count - 2) * 2]);
                else
                    slope = (timeValuePairs[(i + 1) * 2 + 1] - timeValuePairs[(i - 1) * 2 + 1]) /
                            Mathf.Max(0.0001f, timeValuePairs[(i + 1) * 2] - timeValuePairs[(i - 1) * 2]);
                keys[i] = new Keyframe(time, value, slope, slope);
            }
            return new AnimationCurve(keys);
        }

        internal static Gradient AlphaGradient(params float[] timeAlphaPairs)
        {
            var alphaKeys = new GradientAlphaKey[timeAlphaPairs.Length / 2];
            for (int i = 0; i < alphaKeys.Length; i++)
                alphaKeys[i] = new GradientAlphaKey(timeAlphaPairs[i * 2 + 1], timeAlphaPairs[i * 2]);
            var gradient = new Gradient();
            gradient.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                alphaKeys);
            return gradient;
        }

        /// <summary>
        /// Applies fire damage calibrated to a desired raw HP-per-second rate, compensating for the target's
        /// fire armor and fire tolerance. Must only be called on the server/singleplayer authority.
        /// </summary>
        internal static bool ApplyNormalizedFireDamage(IDamageable target, float desiredHpPerSecond)
        {
            if (target == null || desiredHpPerSecond <= 0f)
                return false;
            ArmorProperties armor = target.GetArmorProperties();
            if (armor == null)
                return false;
            float tolerance = Mathf.Max(armor.fireTolerance, 0.01f);
            float fireDamage = armor.fireArmor + desiredHpPerSecond * tolerance;
            if (fireDamage <= armor.fireArmor)
                return false;
            target.TakeDamage(0f, 0f, 1f, fireDamage, 0f, PersistentID.None);
            return true;
        }

        /// <summary>
        /// Applies one heat tick to IDamageable colliders inside a sphere, skipping the source itself and
        /// disabled units. Each target is hit at most once per pulse and per-target errors are isolated.
        /// </summary>
        internal static void PulseHeatDamage(IDamageable source, Unit sourceUnit, Vector3 center, float radius, float heatDps, HashSet<IDamageable> hits)
        {
            if (radius <= 0.01f || heatDps <= 0f)
                return;
            int colliderCount;
            try
            {
                colliderCount = Physics.OverlapSphereNonAlloc(center, radius, HeatOverlapBuffer, ~0, QueryTriggerInteraction.Ignore);
            }
            catch (Exception ex)
            {
                NOMansFirePlugin.LogHeatError(ex);
                return;
            }

            hits.Clear();
            int processed = 0;
            try
            {
                for (int i = 0; i < colliderCount && processed < MaxHeatTargetsPerPulse; i++)
                {
                    var collider = HeatOverlapBuffer[i];
                    if (collider == null)
                        continue;
                    try
                    {
                        IDamageable target;
                        if (!collider.TryGetComponent<IDamageable>(out target) || target == null)
                            continue;
                        if (source != null && ReferenceEquals(target, source))
                            continue;
                        // Building-to-building spread is handled by FireSpreadManager; this radial pulse
                        // remains for nearby vehicles/other units.
                        if (target is MapBuilding)
                            continue;
                        Unit targetUnit = target.GetUnit();
                        if (targetUnit is Building)
                            continue;
                        if (targetUnit != null && (targetUnit == sourceUnit || targetUnit.disabled))
                            continue;
                        if (!hits.Add(target))
                            continue;
                        processed++;
                        ApplyNormalizedFireDamage(target, heatDps);
                    }
                    catch (Exception ex)
                    {
                        NOMansFirePlugin.LogHeatError(ex);
                    }
                }
            }
            finally
            {
                hits.Clear();
            }
        }
    }
}
