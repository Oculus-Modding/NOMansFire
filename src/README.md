# NO Mans Fire 0.6.1

NO Mans Fire is a BepInEx plugin for **Nuclear Option 0.35.x** that makes flammable buildings catch fire when damaged, burn with flames and smoke, and gradually lose HP until they are destroyed.

The mod adds no new buildings or placeable assets. All fire visuals are built at runtime from existing stock fire effects already present in the game. Smoke uses lightweight runtime-generated procedural puff textures and a minimal unlit material cloned from the stock unlit particle shader.

## Requirements

- Nuclear Option 0.35.x
- BepInEx 5.4.x (with the bundled Harmony runtime)

## Installation

1. Install BepInEx for Nuclear Option.
2. Place `NOMansFire.dll` in a subfolder of the BepInEx `plugins` directory.
3. Launch the game.

The plugin config is created automatically by BepInEx. All settings are available in the **F1 Configuration Manager** under the plugin's config sections.

For multiplayer sessions, all players must install the same NO Mans Fire version so the synchronized city fire-stage state matches across peers.

## Features

### Functional military buildings (singleplayer + multiplayer)

Every functional `Building` is now able to catch fire. Hand-tuned profiles remain for the original set (large/medium hangars, Vehicle Depot, Control Tower, Guard Tower, Radar Station, Fuel Depot, Storage Tank, Large Factory, Vertical Factory, Refinery Structure, Enrichment Plant), while every other building receives an auto-generated generic fire profile from its rendered bounds and critical parts.

Buildings ignite at three HP stages (default **65% / 35% / 15% HP**). Burning buildings lose HP over time and eventually destroy themselves if left alone. Hardened structures (bunkers, underground hangars, hardened aircraft shelters, dams, habitats, palace, pillbox, emplacements) are no longer excluded; they get a resistance multiplier so they ignite and burn more slowly. Ammo Dump keeps its existing staged cookoff, Storage Tank keeps its vanilla explosion, and buildings that already have vanilla wreck fires do not get a duplicate wreck fire.

Functional-building fires work in singleplayer and multiplayer. Burn damage is server-authoritative; visual fires derive from synced HP. Burning functional buildings spawn one lightweight smoke emitter and one ember emitter at their roof fire position, and their fire templates no longer include stock smoke particles.

### Vanilla map city buildings (singleplayer + multiplayer)

Every `MapBuilding` structure with building-like geometry is now eligible to burn - the previous name-prefix allowlist has been removed. Previously skipped utility buildings/structures, industrial/suburb variants, stadiums, terminals, towers, cranes and similar structures are auto-supported using collider-raycast fire plans with bounding-box fallbacks. Only non-building props such as tree rows, solar panel arrays and powerline spans are excluded; geometry minimums also skip tiny clutter. Use `General.DisabledBuildings` to opt out specific keys/names.

City buildings advance through three fire stages as their HP drops below **80% / 55% / 30%**:

| Stage | Visual |
|---|---|
| **1 — Light fire** | Randomized wall-side fire **or** roof/ceiling firebed (large buildings start with both) + light smoke + embers |
| **2 — Medium fire** | Wall-side flame sheets on roughly 35% of wall zones, one interior core fire, roof firebed added for wall-started buildings, tall smoke |
| **3 — Engulfed** | Wall-side flame sheets across sides and floors, stacked interior core fires, second roof firebed, heavy smoke |

Fire visuals include:

- **Collider-raycast placement:** roof and wall anchors are sampled from each building's own collision mesh or box collider. Roof firebeds are scaled from the measured roof area. Wall sheets and random placements are clamped to visual render bounds to avoid oversized collision proxies pushing flames away from the facade.
- **Interior core fires:** large rolling fire masses inside the building volume, using three variants (rolling fireball, rising jet/column, compact dense core). Building geometry hides the inner portion so flames appear to erupt from inside. Cores scale with footprint and building height; taller buildings burn higher, with highrises getting stacked cores.
- **Wall-side fire sheets:** five variants (wide sheet, tall licking tongues, turbulent puffs, wind-leaning streaks, low crackle). Placement, variant, scale and extra Stage-3 patches are randomized deterministically per building.
- **Roof firebeds:** two-layer roof fires (broad low rolling fire layer plus a taller plume) in three variants, scaled to the roof plateau.
- **Fire light:** one subtle, warm, flickering point light per burning building near its main fire, using stock fire-light settings. Active lights are capped and prioritized toward the largest visible fires.
- **Embers:** bright drifting embers at the active fire point on every visible LOD tier (one current-stage ember emitter per burning map building), using a cloned unlit glow material with emission boosted and soft-particle fade disabled for visibility. Functional military buildings also spawn embers at their roof fire position. City embers are enabled by default and toggleable live via `MapBuildings.EnableEmbers`.
- **Lightweight custom smoke:** one smoke emitter per burning building at any stage, replaced as the fire escalates instead of stacking three stock smoke columns. Smoke originates from the active fire - Stage 1 at the primary roof firebed, Stage 2 at the main interior core, Stage 3 at the upper core. Custom 64x64 procedural puff textures are rendered through a minimal unlit alpha-blended material cloned from the stock unlit flame material with emission and soft particles disabled. Each emitter uses a simple upward cone, start-speed rise, size/alpha curves and a small particle budget (14 / 22 / 30 max for Light / Tall / Heavy) with no force, velocity-limit, noise or collision modules. Three seeded variants (classic, drifting/sheared, billowing/turbulent) are shared per smoke level and height tier. If custom smoke assets fail to build, the mod falls back to the previously retuned stock smoke templates.
- **Collapse-following flames:** highrise/terminal/stadium debris that topples or falls carries the active roof, wall and core flames on the collapsing mesh until the collapse finishes. Smoke is extinguished at destruction. Static-rubble buildings extinguish immediately.
- **Performance budgeting:** city fires use a global detail system with relaxed budgets: up to 64 visible fires get full detail, the next 128 get medium detail, and up to 300 keep far detail (a primary roof fire, plus current-stage smoke and embers). Offscreen or over-budget fires are paused. Old-stage smoke and ember emitters are destroyed when a fire advances. Active city fire lights are capped at 32. City-building controller creation after large explosions is deferred across frames.
- **Active fire spread:** a server-authoritative `FireSpreadManager` keeps a spatial hash grid of all eligible map and functional buildings in stable Datum coordinates. Burning buildings apply exposure damage to nearby targets based on fire stage, building size, distance falloff, wind direction, optional line-of-sight, and target resistance. Exposure uses existing normalized fire damage/stage paths so damage, ignition, destruction and multiplayer sync work consistently across all building types. Map, functional and hardened buildings can all ignite one another.
- **Heat and vehicles:** existing radial heat pulses remain for nearby vehicles/units; building-to-building propagation is handled by the spread manager to avoid double damage.
- **Destruction:** burning city buildings use their normal armor and destruction flow. Falling highrises carry their flames as described above; static rubble leaves no detached or lingering wreck fire.
- **Multiplayer city fires:** city-building burn damage, heat pulses and damage-driven stages are server-authoritative and replicated to clients through an injected `SyncList` on each `MapBuildingSet`. Remote clients only apply visual fire stages, LOD and optional local embers/lights; they never run burn or heat simulation. Late joiners receive the current fire stages with the normal scene sync. Every peer must run the same mod version.
- **World on Fire (singleplayer only):** a staged screenshot hotkey (default **F9**, rebindable in the F1 Configuration Manager) selects all eligible city buildings within the configured `WorldOnFire.Radius` around the active camera (in front of and behind the camera) and cycles them through stages: first press ignites the batch at Stage 1, second advances the same batch to Stage 2, third advances to Stage 3, fourth starts a new Stage 1 batch while the previous batch continues burning out. Large batches are built over several frames using the deferred ignition budget. No HP is removed by the hotkey itself.

## Config overview

All options are editable in the BepInEx F1 Configuration Manager.

### General / Balance / Visuals

| Key | Default | Meaning |
|---|---|---|
| `General.Enabled` | `true` | Master switch |
| `General.DisabledBuildings` | empty | Comma-separated functional building keys that never catch fire |
| `General.DebugLogging` | `false` | Log template harvest, stage changes, ignition and fire-light diagnostics |
| `Balance.BurnRateMultiplier` | `1.0` | Functional-building burn speed multiplier |
| `Balance.HeatDamageMultiplier` | `1.0` | Functional-building heat damage multiplier |
| `Balance.HeatRadiusMultiplier` | `1.0` | Functional-building heat radius multiplier |
| `Balance.Stage1Percent` / `Stage2Percent` / `Stage3Percent` | `65` / `35` / `15` | Functional-building ignition thresholds |
| `Visuals.EnableWreckFires` | `true` | Lingering wreck fire after functional-building destruction |
| `Visuals.WreckFireDurationMultiplier` | `1.0` | Functional-building wreck-fire duration multiplier |

### Map city buildings

| Key | Default | Meaning |
|---|---|---|
| `MapBuildings.Enabled` | `true` | Enable vanilla city-building fires |
| `MapBuildings.Stage1Percent` / `Stage2Percent` / `Stage3Percent` | `80` / `55` / `30` | City-building ignition thresholds |
| `MapBuildings.BurnRateMultiplier` | `1.0` | City-building burn speed multiplier |
| `MapBuildings.HeatDamageMultiplier` | `1.0` | City-building heat damage multiplier |
| `MapBuildings.HeatRadiusMultiplier` | `1.0` | City-building heat radius multiplier |
| `MapBuildings.EnableEmbers` | `true` | Spawn drifting embers around city fires (live toggle) |

### Spread

| Key | Default | Meaning |
|---|---|---|
| `Spread.Enabled` | `true` | Enable building-to-building fire spread |
| `Spread.RangeMultiplier` | `1.0` | Multiplier for fire-spread range |
| `Spread.RateMultiplier` | `1.0` | Multiplier for exposure/ignition speed |
| `Spread.WindInfluence` | `0.6` | How strongly wind biases spread downwind |
| `Spread.RequireLineOfSight` | `false` | Require unobstructed line of sight for direct spread |

### World on Fire

| Key | Default | Meaning |
|---|---|---|
| `WorldOnFire.Enabled` | `true` | Enable the staged screenshot hotkey |
| `WorldOnFire.Hotkey` | `F9` | Keybind, rebindable in the F1 Configuration Manager |
| `WorldOnFire.Radius` | `700` | Radius (metres) around the active camera; all eligible city buildings inside are included in the batch |

## Limitations and notes

- **World on Fire is singleplayer-only:** the WOF hotkey and staged batch selection are completely disabled in multiplayer. Functional-building fires and vanilla city-building fires (damage-driven stages) support multiplayer with server-authoritative burn damage and visual sync.
- **Multiplayer mod requirement:** all peers must run the same NO Mans Fire version. City fire sync adds a synced list to `MapBuildingSet`, so clients without the matching mod version are unsupported for city fire sync.
- **Version-specific:** built for Nuclear Option 0.35.x. Major game updates can change stock fire prefabs, map object names or destruction behavior and may break visuals or gameplay.
- **Runtime-built visuals:** fire, ember and fallback smoke visuals are cloned and retuned from stock game prefabs at runtime. Primary smoke puff textures are generated procedurally at runtime and shaded with a minimal material cloned from the stock unlit particle shader. No new fire models or placeable objects are shipped. If stock source effects are missing, some derived visual variants may fall back or stay disabled.
- **Eligibility:** all functional `Building` units and all map structures with sufficiently large rendered geometry are eligible. Non-building props (tree rows, solar panel arrays, powerline spans) and tiny clutter are skipped. Custom modded buildings need recognizable renderers/colliders and compatible damage components to burn meaningfully.
- **Collision-proxy approximation:** city fire anchors rely on collision geometry rather than runtime render meshes. Box colliders and simplified collision meshes can be slightly larger or smoother than the visible building; anchors are clamped to visual bounds, but close inspection may show small placement approximations. Buildings with no usable colliders fall back to bounding-box anchors.
- **Performance-driven detail reduction:** large city-wide burns intentionally reduce distant fire detail, limit the number of drifting embers, pause hidden/offscreen emitters, and cap the number of fire lights. Fire spread uses a bounded per-tick spatial-grid budget; extremely dense cities can still be demanding, so tune `Spread.RangeMultiplier`/`Spread.RateMultiplier` if needed.
- **Smoke, embers and fire light sharing:** only one fire light, one lightweight smoke emitter and one current-stage ember emitter are used per burning building, and lights are limited to a prioritized subset of visible buildings. Smoke and embers are intentionally extinguished when a building is destroyed, including collapsing buildings, while flames may briefly ride collapsing debris.
- **Static rubble has no lingering fire:** buildings whose destroyed prefab has no collapsing/toppling component extinguish immediately on destruction. Collapse-following fires are only available for destruction prefabs that expose a collapsing mesh.
- **Functional-building profiles:** original hand-tuned profiles are preserved; other buildings use generated profiles based on bounds and critical-part HP. Hardened structures still burn but at a reduced rate and are harder to ignite by spread. Vanilla special destruction effects remain active and may overlap with mod fire visuals.
- **No warranty of compatibility with other mods:** plugins that replace stock fire effects, map buildings, destruction prefabs or lighting may interact unpredictably with runtime template harvesting and visual budgets.
