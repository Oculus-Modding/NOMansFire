using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Mirage;
using Mirage.Collections;
using UnityEngine;

namespace NOMansFire
{
    /// <summary>
    /// Multiplayer synchronization for vanilla map-building fire stages. Injects an extra SyncList&lt;bool&gt;
    /// (two bits per building, stage 0-3) into each existing MapBuildingSet NetworkBehaviour so stage changes
    /// replicate automatically, including initial state for late joiners. Server is authoritative; remote
    /// clients only apply visual stages.
    /// </summary>
    internal static class MapFireNetwork
    {
        internal sealed class SetState
        {
            public MapBuildingSet Set;
            public SyncList<bool> FireStageBits;
            public MapBuilding[] MapBuildings;
            public bool IsServer;
            public float NextFlushTime;
            public readonly Dictionary<int, int> PendingByIndex = new Dictionary<int, int>();
            public readonly Queue<int> PendingIndices = new Queue<int>();
        }

        private sealed class ClientUpdate
        {
            public SetState State;
            public int Index;
            public int Stage;
        }

        private const float FlushInterval = 0.1f;
        private const int MaxStageWritesPerFlush = 64;
        private const int MaxClientUpdatesPerFrame = 4;

        private static readonly ConditionalWeakTable<MapBuildingSet, SetState> States =
            new ConditionalWeakTable<MapBuildingSet, SetState>();
        private static readonly List<SetState> ServerStates = new List<SetState>();
        private static readonly MethodInfo InitSyncObjectMethod =
            typeof(NetworkBehaviour).GetMethod("InitSyncObject", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly Dictionary<long, ClientUpdate> PendingClientUpdates = new Dictionary<long, ClientUpdate>();
        private static readonly Queue<long> PendingClientOrder = new Queue<long>();
        private static bool _initSyncErrorLogged;
        private static int _clientProcessFrame = -1;
        private static int _clientProcessed;

        internal static SetState EnsureState(MapBuildingSet set)
        {
            if (set == null)
                return null;
            SetState state;
            if (States.TryGetValue(set, out state))
                return state;

            var bits = new SyncList<bool>();
            state = new SetState { Set = set, FireStageBits = bits };
            try
            {
                if (InitSyncObjectMethod == null)
                    throw new MissingMethodException("NetworkBehaviour.InitSyncObject");
                InitSyncObjectMethod.Invoke(set, new object[] { bits });
            }
            catch (Exception ex)
            {
                if (!_initSyncErrorLogged && NOMansFirePlugin.Log != null)
                {
                    _initSyncErrorLogged = true;
                    NOMansFirePlugin.Log.LogError("NO Mans Fire: failed to register multiplayer fire-stage sync list on " +
                        set.name + ": " + ex);
                }
            }
            bits.OnSet += (index, oldValue, newValue) => OnFireStageBitChanged(state, index, newValue);
            States.Add(set, state);
            return state;
        }

        private static int ReadStage(SetState state, int buildingIndex)
        {
            if (state == null || state.FireStageBits == null)
                return 0;
            int bit = buildingIndex * 2;
            if (bit < 0 || bit + 1 >= state.FireStageBits.Count)
                return 0;
            int stage = 0;
            if (state.FireStageBits[bit]) stage |= 1;
            if (state.FireStageBits[bit + 1]) stage |= 2;
            return stage;
        }

        internal static void InitializeServerSet(MapBuildingSet set)
        {
            if (set == null)
                return;
            var state = EnsureState(set);
            if (state == null)
                return;
            state.IsServer = true;
            state.MapBuildings = set.GetComponentsInChildren<MapBuilding>();
            state.PendingByIndex.Clear();
            state.PendingIndices.Clear();
            state.NextFlushTime = 0f;
            try
            {
                state.FireStageBits.Clear();
                int count = state.MapBuildings != null ? state.MapBuildings.Length : 0;
                for (int i = 0; i < count; i++)
                {
                    state.FireStageBits.Add(false);
                    state.FireStageBits.Add(false);
                }
            }
            catch (Exception ex)
            {
                if (NOMansFirePlugin.Log != null)
                    NOMansFirePlugin.Log.LogWarning("NO Mans Fire: failed to initialize fire-stage sync list: " + ex.Message);
            }
            if (!ServerStates.Contains(state))
                ServerStates.Add(state);
            var cfg = NOMansFirePlugin.ModConfig;
            if (cfg != null && cfg.DebugLogging.Value && NOMansFirePlugin.Log != null)
                NOMansFirePlugin.Log.LogInfo("NO Mans Fire: [firenet] server sync ready on " + set.name +
                    " (" + (state.MapBuildings != null ? state.MapBuildings.Length : 0) + " building(s))");
        }

        internal static void RefreshClientSet(MapBuildingSet set)
        {
            if (set == null)
                return;
            var state = EnsureState(set);
            if (state == null)
                return;
            state.IsServer = set.IsServer;
            state.MapBuildings = set.GetComponentsInChildren<MapBuilding>();
            if (set.IsServer || state.MapBuildings == null)
                return;
            int count = Mathf.Min(state.MapBuildings.Length, state.FireStageBits.Count / 2);
            for (int i = 0; i < count; i++)
            {
                int stage = ReadStage(state, i);
                if (stage > 0)
                    EnqueueClientUpdate(state, i, stage);
            }
            var cfg = NOMansFirePlugin.ModConfig;
            if (cfg != null && cfg.DebugLogging.Value && NOMansFirePlugin.Log != null)
                NOMansFirePlugin.Log.LogInfo("NO Mans Fire: [firenet] client sync ready on " + set.name +
                    " (" + count + " building(s), stages=" + state.FireStageBits.Count + ")");
        }

        internal static void RefreshBuildingArray(MapBuildingSet set)
        {
            if (set == null)
                return;
            var state = EnsureState(set);
            if (state != null)
                state.MapBuildings = set.GetComponentsInChildren<MapBuilding>();
        }

        private static void OnFireStageBitChanged(SetState state, int bitIndex, bool newValue)
        {
            if (state == null || state.IsServer || state.Set == null || state.MapBuildings == null)
                return;
            int buildingIndex = bitIndex >> 1;
            if (buildingIndex < 0 || buildingIndex >= state.MapBuildings.Length)
                return;
            int stage = ReadStage(state, buildingIndex);
            EnqueueClientUpdate(state, buildingIndex, stage);
        }

        private static long MakeKey(SetState state, int index)
        {
            int id = state != null && state.Set != null ? state.Set.GetInstanceID() : 0;
            return ((long)id << 32) | (uint)index;
        }

        private static void EnqueueClientUpdate(SetState state, int index, int stage)
        {
            if (state == null || state.Set == null)
                return;
            long key = MakeKey(state, index);
            ClientUpdate existing;
            if (PendingClientUpdates.TryGetValue(key, out existing))
            {
                existing.Stage = stage;
                return;
            }
            PendingClientUpdates[key] = new ClientUpdate { State = state, Index = index, Stage = stage };
            PendingClientOrder.Enqueue(key);
        }

        /// <summary>Server: queue a stage change for a building (coalesced and rate-limited).</summary>
        internal static void PublishStage(MapBuildingSet set, int index, int stage)
        {
            if (set == null || index < 0)
                return;
            if (!NOMansFirePlugin.IsMultiplayer() || !NOMansFirePlugin.IsServerAuthority())
                return;
            SetState state;
            if (!States.TryGetValue(set, out state) || state == null || !state.IsServer)
                return;
            stage = Mathf.Clamp(stage, 0, 3);
            bool existed = state.PendingByIndex.ContainsKey(index);
            state.PendingByIndex[index] = stage;
            if (!existed)
                state.PendingIndices.Enqueue(index);
        }

        /// <summary>Server: flush queued stage changes into the synced bit list.</summary>
        internal static void FlushServerStages()
        {
            if (ServerStates.Count == 0)
                return;
            float now = Time.unscaledTime;
            for (int s = ServerStates.Count - 1; s >= 0; s--)
            {
                var state = ServerStates[s];
                if (state == null || state.Set == null)
                {
                    ServerStates.RemoveAt(s);
                    continue;
                }
                if (state.PendingIndices.Count == 0 || now < state.NextFlushTime)
                    continue;
                state.NextFlushTime = now + FlushInterval;
                int written = 0;
                while (state.PendingIndices.Count > 0 && written < MaxStageWritesPerFlush)
                {
                    int index = state.PendingIndices.Dequeue();
                    int stage;
                    if (!state.PendingByIndex.TryGetValue(index, out stage))
                        continue;
                    state.PendingByIndex.Remove(index);
                    int bit = index * 2;
                    if (bit < 0 || bit + 1 >= state.FireStageBits.Count)
                        continue;
                    bool lo = (stage & 1) != 0;
                    bool hi = (stage & 2) != 0;
                    if (state.FireStageBits[bit] != lo)
                        state.FireStageBits[bit] = lo;
                    if (state.FireStageBits[bit + 1] != hi)
                        state.FireStageBits[bit + 1] = hi;
                    written++;
                }
            }
        }

        /// <summary>Client: create visual controllers / apply received stages with a per-frame budget.</summary>
        internal static void ProcessClientUpdates()
        {
            if (PendingClientOrder.Count == 0)
                return;
            var cfg = NOMansFirePlugin.ModConfig;
            if (cfg == null || !cfg.Enabled.Value || !cfg.MapBuildingsEnabled.Value)
                return;
            int frame = Time.frameCount;
            if (_clientProcessFrame != frame)
            {
                _clientProcessFrame = frame;
                _clientProcessed = 0;
            }
            while (PendingClientOrder.Count > 0 && _clientProcessed < MaxClientUpdatesPerFrame)
            {
                _clientProcessed++;
                long key = PendingClientOrder.Dequeue();
                ClientUpdate upd;
                if (!PendingClientUpdates.TryGetValue(key, out upd))
                    continue;
                PendingClientUpdates.Remove(key);
                if (upd == null || upd.State == null || upd.State.Set == null || upd.State.IsServer)
                    continue;
                var map = upd.State.MapBuildings;
                if (map == null || upd.Index < 0 || upd.Index >= map.Length)
                    continue;
                var mb = map[upd.Index];
                if (mb == null)
                    continue;
                if (!MapBuildingFirePlans.IsSupportedName(mb.name) || !BurningMapBuilding.HasAssignedBuildingSet(mb))
                    continue;
                if (upd.Stage <= 0)
                {
                    var existing = mb.GetComponent<BurningMapBuilding>();
                    if (existing != null && existing.IsInitialized)
                        existing.ApplyNetworkStage(0);
                    continue;
                }
                var controller = BurningMapBuilding.GetOrCreateVisual(mb);
                if (controller != null)
                    controller.ApplyNetworkStage(upd.Stage);
            }
        }

        internal static void ResetSceneState()
        {
            PendingClientUpdates.Clear();
            PendingClientOrder.Clear();
            _clientProcessFrame = -1;
            _clientProcessed = 0;
            ServerStates.Clear();
        }
    }

    [HarmonyPatch(typeof(MapBuildingSet), MethodType.Constructor)]
    internal static class MapBuildingSetConstructorPatch
    {
        private static void Postfix(MapBuildingSet __instance)
        {
            MapFireNetwork.EnsureState(__instance);
        }
    }

    [HarmonyPatch(typeof(MapBuildingSet), "Awake")]
    internal static class MapBuildingSetAwakePatch
    {
        private static void Postfix(MapBuildingSet __instance)
        {
            MapFireNetwork.EnsureState(__instance);
        }
    }

    [HarmonyPatch(typeof(MapBuildingSet), "NetworkStart")]
    internal static class MapBuildingSetNetworkStartPatch
    {
        private static void Postfix(MapBuildingSet __instance)
        {
            MapFireNetwork.RefreshBuildingArray(__instance);
            FireSpreadManager.RegisterMapSet(__instance);
        }
    }

    [HarmonyPatch(typeof(MapBuildingSet), "OnStartServer")]
    internal static class MapBuildingSetOnStartServerPatch
    {
        private static void Postfix(MapBuildingSet __instance)
        {
            MapFireNetwork.InitializeServerSet(__instance);
        }
    }

    [HarmonyPatch(typeof(MapBuildingSet), "OnStartClient")]
    internal static class MapBuildingSetOnStartClientPatch
    {
        private static void Postfix(MapBuildingSet __instance)
        {
            MapFireNetwork.RefreshClientSet(__instance);
        }
    }
}
