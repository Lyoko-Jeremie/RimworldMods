using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Verse;

namespace FullyAutomaticOmniCrafter
{
    /// <summary>
    /// 缓存幻影墙 Region 的格子列表。
    /// 原版 Region.Cells 每次枚举都按 extentsClose 包围盒逐格比对；幻影墙 Region
    /// 数量多（数百段），脏化、房间更新、温度与屋顶计算都会反复枚举它。
    /// Region 的格子只在创建时写入、之后不变，因此可以在生命周期内物化一次，
    /// 把“每次 O(包围盒)”降为“取列表 O(1)”。
    /// </summary>
    [HarmonyPatch(typeof(Region), "get_Cells")]
    public static class Patch_RegionCellsCache
    {
        internal static readonly ConditionalWeakTable<Region, List<IntVec3>> CachedCells =
            new ConditionalWeakTable<Region, List<IntVec3>>();

        /// <summary>读取一份与当前 CellCount 一致的缓存；不一致视为未命中。</summary>
        internal static bool TryGetCachedCells(Region region, out List<IntVec3> cells)
        {
            if (!CachedCells.TryGetValue(region, out cells))
                return false;
            if (cells.Count != region.CellCount)
            {
                cells = null;
                return false;
            }
            return true;
        }

        /// <summary>缓存命中时直接返回列表，完全跳过原版按包围盒逐格扫描。</summary>
        public static bool Prefix(Region __instance, ref IEnumerable<IntVec3> __result)
        {
            if (__instance == null)
                return true;
            if (!RegionTypeUtility_GetExpectedRegionType_Patch.IsPhantomWallRegion(__instance.type))
                return true;

            List<IntVec3> cells;
            if (!TryGetCachedCells(__instance, out cells))
                return true;

            __result = cells;
            return false;
        }

        public static void Postfix(Region __instance, ref IEnumerable<IntVec3> __result)
        {
            // 只缓存幻影墙 Region：它们数量多、变更频繁；其它 Region 保持原版行为，
            // 避免为整张地图的 Region 付额外内存。
            if (__instance == null || __result == null)
                return;
            if (!RegionTypeUtility_GetExpectedRegionType_Patch.IsPhantomWallRegion(__instance.type))
                return;

            List<IntVec3> cells;
            if (!CachedCells.TryGetValue(__instance, out cells)
                || cells.Count != __instance.CellCount)
            {
                // CellCount 与列表长度不一致，说明缓存不完整（Region 尚在填充或
                // 原版缓存值过期），重新物化一次，保证返回的是完整格子集合。
                cells = new List<IntVec3>(__instance.CellCount);
                foreach (IntVec3 cell in __result)
                    cells.Add(cell);
                CachedCells.Remove(__instance);
                CachedCells.Add(__instance, cells);
            }

            __result = cells;
        }
    }

    /// <summary>
    /// 缓存命中时直接取格子列表首格作为 AnyCell。
    /// 原版 AnyCell 同样按 extentsClose 包围盒逐格查找；幻影墙 Region 的格子列表
    /// 一旦物化，首格就是合法的“区域内任一格”，语义与原版一致。
    /// </summary>
    [HarmonyPatch(typeof(Region), "get_AnyCell")]
    public static class Patch_RegionAnyCellCache
    {
        /// <summary>缓存命中时直接跳过原版按包围盒逐格查找。</summary>
        public static bool Prefix(Region __instance, ref IntVec3 __result)
        {
            if (__instance == null)
                return true;
            if (!RegionTypeUtility_GetExpectedRegionType_Patch.IsPhantomWallRegion(__instance.type))
                return true;

            List<IntVec3> cells;
            if (!Patch_RegionCellsCache.TryGetCachedCells(__instance, out cells) || cells.Count == 0)
                return true;

            __result = cells[0];
            return false;
        }
    }
}
