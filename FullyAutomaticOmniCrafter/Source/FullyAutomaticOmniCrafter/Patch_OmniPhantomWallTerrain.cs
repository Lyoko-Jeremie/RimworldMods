using System;
using HarmonyLib;
using RimWorld;
using Verse;

namespace FullyAutomaticOmniCrafter
{
    /// <summary>
    /// 增加hook，使得OmniPhantomWall2和OmniPhantomWall可以建造在任何地形上。
    /// 拦截 GenConstruct.CanBuildOnTerrain，对本 Mod 的幻影墙始终返回 true。
    /// </summary>
    [HarmonyPatch(typeof(GenConstruct), "CanBuildOnTerrain")]
    public static class Patch_GenConstruct_CanBuildOnTerrain
    {
        [HarmonyPrefix]
        public static bool Prefix(BuildableDef entDef, ref bool __result)
        {
            if (entDef == null) return true;

            // 检查是否为本 Mod 的幻影墙类建筑
            if (IsOmniPhantomWall(entDef))
            {
                __result = true;
                return false; // 跳过原版地形检查
            }

            return true;
        }

        private static bool IsOmniPhantomWall(BuildableDef def)
        {
            // StartsWith("OmniPhantomWall") 已覆盖 OmniPhantomWall2 及其变体，
            // 不需要再单独判断第二个前缀（原来的第二个条件永远不会被单独命中）。
            if (def.defName.StartsWith("OmniPhantomWall"))
                return true;

            // 检查建筑类并支持子类；复用统一判定，避免重复 IsAssignableFrom。
            ThingDef thingDef = def as ThingDef;
            return thingDef != null
                && ThingDef_AffectsRegions_Patch.IsPhantomWallThingClass(thingDef.thingClass);
        }
    }
}
