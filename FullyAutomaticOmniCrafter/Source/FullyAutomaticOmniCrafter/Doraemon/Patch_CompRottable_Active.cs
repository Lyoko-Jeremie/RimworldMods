using HarmonyLib;
using RimWorld;
using Verse;

namespace OuterrealmTech_Doraemon
{
    /// <summary>放在美食桌布格上的食物永不腐烂。</summary>
    [HarmonyPatch(typeof(CompRottable), nameof(CompRottable.Active), MethodType.Getter)]
    public static class Patch_CompRottable_Active
    {
        public static bool Prefix(CompRottable __instance, ref bool __result)
        {
            Thing parent = __instance.parent;
            if (parent == null || !parent.Spawned || parent.Map == null)
            {
                return true;
            }
            if (parent.Map.haulDestinationManager.SlotGroupParentAt(parent.Position) is Building_FoodTablecloth)
            {
                __result = false;
                return false;
            }
            return true;
        }
    }
}
