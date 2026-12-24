using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;

namespace NOMansFire
{
    public sealed class BurningConfig
    {
        // Functional buildings
        public readonly ConfigEntry<bool> Enabled;
        public readonly ConfigEntry<float> BurnRateMultiplier;
        public readonly ConfigEntry<float> HeatDamageMultiplier;
        public readonly ConfigEntry<float> HeatRadiusMultiplier;
        public readonly ConfigEntry<float> IgnitionStage1Percent;
        public readonly ConfigEntry<float> IgnitionStage2Percent;
        public readonly ConfigEntry<float> IgnitionStage3Percent;
        public readonly ConfigEntry<bool> EnableWreckFires;
        public readonly ConfigEntry<float> WreckFireDurationMultiplier;
        public readonly ConfigEntry<string> DisabledBuildings;
        public readonly ConfigEntry<bool> DebugLogging;

        // Vanilla map city buildings (singleplayer)
        public readonly ConfigEntry<bool> MapBuildingsEnabled;
        public readonly ConfigEntry<float> MapStage1Percent;
        public readonly ConfigEntry<float> MapStage2Percent;
        public readonly ConfigEntry<float> MapStage3Percent;
        public readonly ConfigEntry<float> MapBurnRateMultiplier;
        public readonly ConfigEntry<float> MapHeatDamageMultiplier;
        public readonly ConfigEntry<float> MapHeatRadiusMultiplier;
        public readonly ConfigEntry<bool> MapEmbersEnabled;

        // Fire spread between buildings
        public readonly ConfigEntry<bool> SpreadEnabled;
        public readonly ConfigEntry<float> SpreadRangeMultiplier;
        public readonly ConfigEntry<float> SpreadRateMultiplier;
        public readonly ConfigEntry<float> SpreadWindInfluence;
        public readonly ConfigEntry<bool> SpreadRequireLineOfSight;

        // "World on Fire" screenshot hotkey
        public readonly ConfigEntry<bool> WorldOnFireEnabled;
        public readonly ConfigEntry<KeyboardShortcut> WorldOnFireHotkey;
        public readonly ConfigEntry<float> WorldOnFireRadius;

        private readonly HashSet<string> _disabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private string _disabledRaw;

        public float Threshold1Hp { get; private set; }
        public float Threshold2Hp { get; private set; }
        public float Threshold3Hp { get; private set; }
        public float MapThreshold1Hp { get; private set; }
        public float MapThreshold2Hp { get; private set; }
        public float MapThreshold3Hp { get; private set; }

        public BurningConfig(ConfigFile file)
        {
            Enabled = file.Bind("General", "Enabled", true,
                "Master switch for building ignition, burning damage, and fire visuals.");
            BurnRateMultiplier = file.Bind("Balance", "BurnRateMultiplier", 1.0f,
                new ConfigDescription("Multiplier for how quickly burning buildings lose HP.", new AcceptableValueRange<float>(0.1f, 5f)));
            HeatDamageMultiplier = file.Bind("Balance", "HeatDamageMultiplier", 1.0f,
                new ConfigDescription("Multiplier for fire heat damage to nearby objects and buildings.", new AcceptableValueRange<float>(0f, 5f)));
            HeatRadiusMultiplier = file.Bind("Balance", "HeatRadiusMultiplier", 1.0f,
                new ConfigDescription("Multiplier for the radius around a burning building that receives heat damage.", new AcceptableValueRange<float>(0f, 3f)));
            IgnitionStage1Percent = file.Bind("Balance", "Stage1Percent", 65f,
                new ConfigDescription("HP percentage below which a building starts burning (small fires).", new AcceptableValueRange<float>(1f, 99f)));
            IgnitionStage2Percent = file.Bind("Balance", "Stage2Percent", 35f,
                new ConfigDescription("HP percentage below which a building adds larger fires.", new AcceptableValueRange<float>(1f, 98f)));
            IgnitionStage3Percent = file.Bind("Balance", "Stage3Percent", 15f,
                new ConfigDescription("HP percentage below which a building reaches major-fire stage.", new AcceptableValueRange<float>(1f, 97f)));
            EnableWreckFires = file.Bind("Visuals", "EnableWreckFires", true,
                "Spawn a lingering ground fire after a functional building is destroyed (only for buildings without a suitable vanilla wreck fire). Vanilla map city buildings always extinguish on destruction.");
            WreckFireDurationMultiplier = file.Bind("Visuals", "WreckFireDurationMultiplier", 1.0f,
                new ConfigDescription("Multiplier for lingering functional-building wreck-fire duration.", new AcceptableValueRange<float>(0.1f, 3f)));
            DisabledBuildings = file.Bind("General", "DisabledBuildings", "",
                "Comma-separated building jsonKeys that should never catch fire (e.g. hangar_med,guardTower1).");
            DebugLogging = file.Bind("General", "DebugLogging", false,
                "Log harvest, ignition, and burn-tick diagnostics to the BepInEx console.");

            // Vanilla map city buildings (singleplayer only).
            MapBuildingsEnabled = file.Bind("MapBuildings", "Enabled", true,
                "Burn existing vanilla map city buildings when damaged with three fire stages (singleplayer only). No new placeable buildings are added.");
            MapStage1Percent = file.Bind("MapBuildings", "Stage1Percent", 80f,
                new ConfigDescription("City-building HP percentage below which small fires start.", new AcceptableValueRange<float>(1f, 99f)));
            MapStage2Percent = file.Bind("MapBuildings", "Stage2Percent", 55f,
                new ConfigDescription("City-building HP percentage below which larger fires start.", new AcceptableValueRange<float>(1f, 98f)));
            MapStage3Percent = file.Bind("MapBuildings", "Stage3Percent", 30f,
                new ConfigDescription("City-building HP percentage below which major fires start.", new AcceptableValueRange<float>(1f, 97f)));
            MapBurnRateMultiplier = file.Bind("MapBuildings", "BurnRateMultiplier", 1.0f,
                new ConfigDescription("Multiplier for how quickly burning city buildings lose HP.", new AcceptableValueRange<float>(0.1f, 5f)));
            MapHeatDamageMultiplier = file.Bind("MapBuildings", "HeatDamageMultiplier", 1.0f,
                new ConfigDescription("Multiplier for heat damage from burning city buildings.", new AcceptableValueRange<float>(0f, 5f)));
            MapHeatRadiusMultiplier = file.Bind("MapBuildings", "HeatRadiusMultiplier", 1.0f,
                new ConfigDescription("Multiplier for the heat radius around burning city buildings.", new AcceptableValueRange<float>(0f, 3f)));
            MapEmbersEnabled = file.Bind("MapBuildings", "EnableEmbers", true,
                "Spawn drifting glowing embers around burning vanilla city-building fires. Can be toggled live in the F1 Configuration Manager.");

            SpreadEnabled = file.Bind("Spread", "Enabled", true,
                "Allow burning buildings to spread fire to nearby flammable buildings.");
            SpreadRangeMultiplier = file.Bind("Spread", "RangeMultiplier", 1.0f,
                new ConfigDescription("Multiplier for fire-spread range.", new AcceptableValueRange<float>(0.25f, 3f)));
            SpreadRateMultiplier = file.Bind("Spread", "RateMultiplier", 1.0f,
                new ConfigDescription("Multiplier for how quickly nearby buildings heat up and ignite from fire spread.", new AcceptableValueRange<float>(0f, 5f)));
            SpreadWindInfluence = file.Bind("Spread", "WindInfluence", 0.6f,
                new ConfigDescription("How strongly wind direction biases fire spread toward downwind buildings.", new AcceptableValueRange<float>(0f, 2f)));
            SpreadRequireLineOfSight = file.Bind("Spread", "RequireLineOfSight", false,
                "Require an unobstructed line of sight between source and target for direct fire spread.");

            WorldOnFireEnabled = file.Bind("WorldOnFire", "Enabled", true,
                "Enable the singleplayer staged-fire screenshot hotkey for nearby vanilla city buildings.");
            WorldOnFireHotkey = file.Bind("WorldOnFire", "Hotkey", new KeyboardShortcut(KeyCode.F9),
                "World on Fire keybind (singleplayer, rebindable in the BepInEx F1 Configuration Manager). Press 1: Stage 1, press 2: Stage 2, press 3: Stage 3, press 4: new batch at Stage 1.");
            WorldOnFireRadius = file.Bind("WorldOnFire", "Radius", 700f,
                new ConfigDescription("Radius (metres) around the active camera. All eligible city buildings inside this radius are included in the World on Fire batch.", new AcceptableValueRange<float>(50f, 5000f)));

            Refresh();
            Enabled.SettingChanged += OnSettingChanged;
            BurnRateMultiplier.SettingChanged += OnSettingChanged;
            HeatDamageMultiplier.SettingChanged += OnSettingChanged;
            HeatRadiusMultiplier.SettingChanged += OnSettingChanged;
            IgnitionStage1Percent.SettingChanged += OnSettingChanged;
            IgnitionStage2Percent.SettingChanged += OnSettingChanged;
            IgnitionStage3Percent.SettingChanged += OnSettingChanged;
            EnableWreckFires.SettingChanged += OnSettingChanged;
            WreckFireDurationMultiplier.SettingChanged += OnSettingChanged;
            DisabledBuildings.SettingChanged += OnSettingChanged;
            DebugLogging.SettingChanged += OnSettingChanged;
            MapBuildingsEnabled.SettingChanged += OnSettingChanged;
            MapStage1Percent.SettingChanged += OnSettingChanged;
            MapStage2Percent.SettingChanged += OnSettingChanged;
            MapStage3Percent.SettingChanged += OnSettingChanged;
            MapBurnRateMultiplier.SettingChanged += OnSettingChanged;
            MapHeatDamageMultiplier.SettingChanged += OnSettingChanged;
            MapHeatRadiusMultiplier.SettingChanged += OnSettingChanged;
            MapEmbersEnabled.SettingChanged += OnSettingChanged;
            SpreadEnabled.SettingChanged += OnSettingChanged;
            SpreadRangeMultiplier.SettingChanged += OnSettingChanged;
            SpreadRateMultiplier.SettingChanged += OnSettingChanged;
            SpreadWindInfluence.SettingChanged += OnSettingChanged;
            SpreadRequireLineOfSight.SettingChanged += OnSettingChanged;
            WorldOnFireEnabled.SettingChanged += OnSettingChanged;
            WorldOnFireHotkey.SettingChanged += OnSettingChanged;
            WorldOnFireRadius.SettingChanged += OnSettingChanged;
        }

        public void Dispose()
        {
            Enabled.SettingChanged -= OnSettingChanged;
            BurnRateMultiplier.SettingChanged -= OnSettingChanged;
            HeatDamageMultiplier.SettingChanged -= OnSettingChanged;
            HeatRadiusMultiplier.SettingChanged -= OnSettingChanged;
            IgnitionStage1Percent.SettingChanged -= OnSettingChanged;
            IgnitionStage2Percent.SettingChanged -= OnSettingChanged;
            IgnitionStage3Percent.SettingChanged -= OnSettingChanged;
            EnableWreckFires.SettingChanged -= OnSettingChanged;
            WreckFireDurationMultiplier.SettingChanged -= OnSettingChanged;
            DisabledBuildings.SettingChanged -= OnSettingChanged;
            DebugLogging.SettingChanged -= OnSettingChanged;
            MapBuildingsEnabled.SettingChanged -= OnSettingChanged;
            MapStage1Percent.SettingChanged -= OnSettingChanged;
            MapStage2Percent.SettingChanged -= OnSettingChanged;
            MapStage3Percent.SettingChanged -= OnSettingChanged;
            MapBurnRateMultiplier.SettingChanged -= OnSettingChanged;
            MapHeatDamageMultiplier.SettingChanged -= OnSettingChanged;
            MapHeatRadiusMultiplier.SettingChanged -= OnSettingChanged;
            MapEmbersEnabled.SettingChanged -= OnSettingChanged;
            SpreadEnabled.SettingChanged -= OnSettingChanged;
            SpreadRangeMultiplier.SettingChanged -= OnSettingChanged;
            SpreadRateMultiplier.SettingChanged -= OnSettingChanged;
            SpreadWindInfluence.SettingChanged -= OnSettingChanged;
            SpreadRequireLineOfSight.SettingChanged -= OnSettingChanged;
            WorldOnFireEnabled.SettingChanged -= OnSettingChanged;
            WorldOnFireHotkey.SettingChanged -= OnSettingChanged;
            WorldOnFireRadius.SettingChanged -= OnSettingChanged;
        }

        private void OnSettingChanged(object sender, EventArgs e)
        {
            Refresh();
        }

        public void Refresh()
        {
            NormalizeThresholds(IgnitionStage1Percent, IgnitionStage2Percent, IgnitionStage3Percent,
                out float f1, out float f2, out float f3);
            Threshold1Hp = f1;
            Threshold2Hp = f2;
            Threshold3Hp = f3;

            NormalizeThresholds(MapStage1Percent, MapStage2Percent, MapStage3Percent,
                out float m1, out float m2, out float m3);
            MapThreshold1Hp = m1;
            MapThreshold2Hp = m2;
            MapThreshold3Hp = m3;

            string raw = DisabledBuildings.Value ?? string.Empty;
            if (string.Equals(raw, _disabledRaw, StringComparison.Ordinal))
                return;
            _disabledRaw = raw;
            _disabled.Clear();
            foreach (string part in raw.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                _disabled.Add(part.Trim());
        }

        private static void NormalizeThresholds(ConfigEntry<float> a, ConfigEntry<float> b, ConfigEntry<float> c,
            out float t1, out float t2, out float t3)
        {
            t1 = Mathf.Clamp(a.Value, 2f, 99f);
            t2 = Mathf.Clamp(b.Value, 1f, t1 - 0.5f);
            t3 = Mathf.Clamp(c.Value, 0.25f, t2 - 0.5f);
        }

        public bool IsBuildingDisabled(string jsonKey)
        {
            return !string.IsNullOrEmpty(jsonKey) && _disabled.Contains(jsonKey);
        }
    }
}
