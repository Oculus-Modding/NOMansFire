using HarmonyLib;

namespace NOMansFire
{
    [HarmonyPatch(typeof(Building), "OnStartClient")]
    internal static class BuildingOnStartClientPatch
    {
        private static void Postfix(Building __instance)
        {
            NOMansFirePlugin.TryAttach(__instance);
        }
    }

    [HarmonyPatch(typeof(Building), "OnStartServer")]
    internal static class BuildingOnStartServerPatch
    {
        private static void Postfix(Building __instance)
        {
            NOMansFirePlugin.TryAttach(__instance);
        }
    }

    [HarmonyPatch(typeof(Building), "UnitDisabled")]
    internal static class BuildingUnitDisabledPatch
    {
        private static void Postfix(Building __instance, bool newState)
        {
            try
            {
                if (__instance == null)
                    return;
                var component = __instance.GetComponent<BurningBuilding>();
                if (component != null)
                    component.OnUnitDisabledChanged(newState);
            }
            catch (System.Exception ex)
            {
                NOMansFirePlugin.LogErrorOnce(false, "Building.UnitDisabled postfix", ex);
            }
        }
    }

    [HarmonyPatch(typeof(MapBuilding), "TakeDamage")]
    internal static class MapBuildingTakeDamagePatch
    {
        private static void Postfix(MapBuilding __instance)
        {
            NOMansFirePlugin.OnMapBuildingDamaged(__instance);
        }
    }

    [HarmonyPatch(typeof(MapBuilding), "Destruct")]
    internal static class MapBuildingDestructPatch
    {
        private static void Postfix(MapBuilding __instance)
        {
            NOMansFirePlugin.OnMapBuildingDestructed(__instance);
        }
    }
}
