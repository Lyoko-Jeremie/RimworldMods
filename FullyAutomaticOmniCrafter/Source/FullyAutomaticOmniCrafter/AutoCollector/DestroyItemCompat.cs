using RimWorld;
using Verse;

namespace FullyAutomaticOmniCrafter
{
    /// <summary>
    /// DestroyItem（工坊 2423311270，Garwel.DestroyItem）的特别适配。
    ///
    /// DestroyItem 用 Designation_DestroyItem 标注物品，由 WorkGiver_DestroyItem 派殖民者
    /// 走到物品旁、按 MeleeDPS × GeneralLaborSpeed 磨血销毁。问题在于该 WorkGiver 通过
    /// DesignationManager.SpawnedDesignationsOfDef 取候选，而该方法只返回
    /// target.Thing.Map == 本图的标注。物品一旦被收集器 DeSpawn 进超维存储/容器，
    /// Thing.Map 变为 null，销毁任务就永远不会产生（标注仍留在管理器里，取出后复活）。
    ///
    /// 因此收集器在搬运前直接按标注瞬间销毁。软依赖：不引用 DestroyItem.dll，
    /// 只解析其 Def；模组不存在时 Available 为 false，整条逻辑关闭。
    /// </summary>
    internal static class DestroyItemCompat
    {
        private const string DesignationDefName = "Designation_DestroyItem";

        private static DesignationDef designationDef;
        private static bool resolved;

        /// <summary>DestroyItem 的标注 Def 是否存在。首次解析后缓存。</summary>
        internal static bool Available
        {
            get
            {
                EnsureResolved();
                return designationDef != null;
            }
        }

        private static void EnsureResolved()
        {
            if (resolved)
            {
                return;
            }

            resolved = true;
            designationDef = DefDatabase<DesignationDef>.GetNamedSilentFail(DesignationDefName);
        }

        /// <summary>
        /// 物品是否带有 DestroyItem 的销毁标注。
        /// 与 DestroyItem 自带的 IsDesignatedForDestruction() 等价，O(1) 字典查询。
        /// </summary>
        internal static bool IsDesignatedForDestruction(Thing thing)
        {
            EnsureResolved();
            if (designationDef == null || thing == null || thing.Destroyed || !thing.Spawned)
            {
                return false;
            }

            Map map = thing.Map;
            return map != null && map.designationManager.DesignationOn(thing, designationDef) != null;
        }

        /// <summary>
        /// 若物品带有 DestroyItem 标注，则按该模组的瞬间销毁出口销毁并返回 true。
        ///
        /// 复刻 JobDriver_DestroyItem 的销毁分支：有 CompDissolution 的物品走溶解
        /// （保留垃圾袋等的毒气/污染，DestroyItem 明确不允许绕过），其余直接 Destroy。
        /// 按用户拍板：不产生 pawn 心情（尸体/胚胎）与 Record_ItemsDestroyed 记录。
        /// </summary>
        internal static bool TryDestroy(Thing thing)
        {
            if (!IsDesignatedForDestruction(thing))
            {
                return false;
            }

            thing.HitPoints = 0;

            CompDissolution dissolution = thing.TryGetComp<CompDissolution>();
            if (dissolution != null)
            {
                dissolution.TriggerDissolutionEvent(thing.stackCount);
            }
            else
            {
                thing.Destroy(DestroyMode.Vanish);
            }

            return true;
        }
    }
}
