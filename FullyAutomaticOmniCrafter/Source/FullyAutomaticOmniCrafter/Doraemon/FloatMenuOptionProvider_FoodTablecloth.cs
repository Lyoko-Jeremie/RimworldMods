using System;
using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace OuterrealmTech_Doraemon
{
    /// <summary>
    /// 右键美食桌布上的食物时提供“强制携带”选项。
    /// 原版 home 地图上的普通食物不会生成“拾取”菜单（只对保留药物生效），
    /// 这里按桌布格补充“携带一份/全部”，食物仍留在桌布格，由建筑自动补满。
    /// </summary>
    public class FloatMenuOptionProvider_FoodTableclothPickUp : FloatMenuOptionProvider
    {
        protected override bool Drafted => true;

        protected override bool Undrafted => true;

        protected override bool Multiselect => false;

        protected override bool AppliesInt(FloatMenuContext context)
        {
            Pawn pawn = context.FirstSelectedPawn;
            return pawn != null && pawn.Spawned;
        }

        public override IEnumerable<FloatMenuOption> GetOptionsFor(Thing clickedThing, FloatMenuContext context)
        {
            if (clickedThing == null || !clickedThing.Spawned)
            {
                yield break;
            }
            if (clickedThing.def.category != ThingCategory.Item || !clickedThing.def.EverHaulable)
            {
                yield break;
            }
            if (!(clickedThing.Map.haulDestinationManager.SlotGroupParentAt(clickedThing.Position) is Building_FoodTablecloth))
            {
                yield break;
            }
            Pawn pawn = context.FirstSelectedPawn;
            if (pawn == null || !pawn.Spawned || pawn.Map != clickedThing.Map)
            {
                yield break;
            }
            if (!pawn.CanReach(clickedThing, PathEndMode.ClosestTouch, Danger.Deadly))
            {
                yield return new FloatMenuOption(
                    "CannotPickUp".Translate(clickedThing.Label) + ": " + "NoPath".Translate(), null);
                yield break;
            }

            int count = clickedThing.stackCount;
            if (count > 1)
            {
                yield return MakeOption(pawn, clickedThing, 1,
                    "FoodTablecloth_PickUpOne".Translate(clickedThing.LabelNoCount));
            }
            yield return MakeOption(pawn, clickedThing, count,
                "FoodTablecloth_PickUpAll".Translate(clickedThing.Label));
        }

        private static FloatMenuOption MakeOption(Pawn pawn, Thing thing, int count, string label)
        {
            return new FloatMenuOption(label, () =>
            {
                if (thing.Destroyed || !thing.Spawned)
                {
                    return;
                }
                thing.SetForbidden(false);
                Job job = JobMaker.MakeJob(JobDefOf.TakeInventory, thing);
                job.count = count;
                job.checkEncumbrance = true;
                job.takeInventoryDelay = 120;
                pawn.jobs.TryTakeOrderedJob(job);
            }, MenuOptionPriority.High);
        }
    }
}
