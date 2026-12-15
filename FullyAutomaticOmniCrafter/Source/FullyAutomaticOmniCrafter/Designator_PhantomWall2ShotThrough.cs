using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace FullyAutomaticOmniCrafter
{
    /// <summary>
    /// 二代万能幻影墙「隔墙射击规则」独立设置工具。
    ///
    /// 与通行规则工具 Designator_PhantomWall2Passability 平行但完全独立：
    ///   • 只设置/查看是否允许我方射击（直射、光束与曲射）穿过；
    ///   • 只写入每面墙自己的 allowFriendlyShotsThrough 布尔值；
    ///   • 不读写 OmniPhantomWall2_PassabilitySettings、全局 customPassabilitySettings；
    ///   • 不触发任何区域/房间重建或寻路刷新；
    ///   • 工具激活时用固定两色叠加层显示全图二代墙的射击规则。
    /// </summary>
    public class Designator_PhantomWall2ShotThrough : Designator
    {
        /// <summary>叠加层与面板使用的固定颜色：青绿=允许我方穿射，橙红=禁止射击穿过。</summary>
        private static readonly Color AllowedColor = new Color(0.20f, 0.95f, 0.55f);
        private static readonly Color BlockedColor = new Color(1f, 0.35f, 0.25f);

        // 每帧复用，避免逐帧为高亮分组分配新列表。
        private readonly List<IntVec3> allowedCells = new List<IntVec3>();
        private readonly List<IntVec3> blockedCells = new List<IntVec3>();

        private Building_OmniPhantomWall2 mouseOverWall;

        /// <summary>当前操作模式：true=允许我方穿射，false=禁止所有射击穿过。默认允许。</summary>
        private bool allowFriendlyShots = true;

        /// <summary>启用二维拖拽（区域框选）。</summary>
        public override DrawStyleCategoryDef DrawStyleCategory => DrawStyleCategoryDefOf.FilledRectangle;

        public Designator_PhantomWall2ShotThrough()
        {
            defaultLabel = "OPW_SetShotThrough".Translate();
            defaultDesc = "OPW_SetShotThroughDesc".Translate();
            icon = PhantomWall2DesignatorTex.IconSelectPreset;
            soundDragSustain = SoundDefOf.Designate_DragStandard;
            soundDragChanged = SoundDefOf.Designate_DragStandard_Changed;
            soundSucceeded = SoundDefOf.Designate_Claim;
            useMouseIcon = true;
            // 不绑定快捷键：Misc11 已由通行规则工具占用，避免冲突。
        }

        /// <summary>判断某格是否可以被本工具作用（只接受未迷雾遮挡的二代墙）。</summary>
        public override AcceptanceReport CanDesignateCell(IntVec3 c)
        {
            if (!c.InBounds(Map))
                return false;
            if (c.Fogged(Map))
                return false;

            if (!(c.GetEdifice(Map) is Building_OmniPhantomWall2))
                return "OPW_NotPhantomWall".Translate();

            return true;
        }

        /// <summary>判断某 Thing 是否可以被本工具作用（只接受二代墙）。</summary>
        public override AcceptanceReport CanDesignateThing(Thing t)
            => t is Building_OmniPhantomWall2;

        public override void DesignateSingleCell(IntVec3 c)
        {
            if (c.GetEdifice(Map) is Building_OmniPhantomWall2 wall)
                wall.SetAllowFriendlyShotsThrough(allowFriendlyShots);
        }

        public override void DesignateThing(Thing t)
        {
            if (t is Building_OmniPhantomWall2 wall)
                wall.SetAllowFriendlyShotsThrough(allowFriendlyShots);
        }

        /// <summary>
        /// 批量框选：逐墙写入独立射击开关。仅改布尔值，不关闭/重建区域更新器，
        /// 不重建区域，也不强制重新寻路。
        /// </summary>
        public override void DesignateMultiCell(IEnumerable<IntVec3> cells)
        {
            int count = 0;
            Map map = Map;

            foreach (IntVec3 cell in cells)
            {
                if (!CanDesignateCell(cell).Accepted)
                    continue;

                if (cell.GetEdifice(map) is Building_OmniPhantomWall2 wall)
                {
                    wall.SetAllowFriendlyShotsThrough(allowFriendlyShots);
                    count++;
                }
            }

            if (count > 0)
            {
                string modeLabel = (allowFriendlyShots
                    ? "OPW_ShotThrough_ShortAllow"
                    : "OPW_ShotThrough_ShortBlock").Translate();
                Messages.Message(
                    "OPW_ShotThrough_Applied".Translate(count, modeLabel),
                    MessageTypeDefOf.TaskCompletion,
                    false);
            }

            Finalize(count > 0);
        }

        /// <summary>鼠标附件显示当前模式简称。</summary>
        public override void DrawMouseAttachments()
        {
            string label = (allowFriendlyShots
                ? "OPW_ShotThrough_ShortAllow"
                : "OPW_ShotThrough_ShortBlock").Translate();
            GenUI.DrawMouseAttachment(icon, label);
        }

        /// <summary>
        /// 工具激活期间每帧更新：记录鼠标下的二代墙，并用固定两色叠加层显示
        /// 全图二代墙各自是否允许穿射。不改任何墙的 RegionType/房间染色。
        /// </summary>
        public override void SelectedUpdate()
        {
            GenUI.RenderMouseoverBracket();

            Map map = Map;
            if (map == null)
                return;

            IntVec3 mouseCell = UI.MouseCell();
            mouseOverWall = mouseCell.InBounds(map)
                ? mouseCell.GetEdifice(map) as Building_OmniPhantomWall2
                : null;

            allowedCells.Clear();
            blockedCells.Clear();

            List<Thing> allThings = map.listerThings.AllThings;
            for (int i = 0; i < allThings.Count; i++)
            {
                if (!(allThings[i] is Building_OmniPhantomWall2 wall))
                    continue;

                if (PhantomWallCombatRules.AllowsShotThrough(wall))
                    allowedCells.Add(wall.Position);
                else
                    blockedCells.Add(wall.Position);
            }

            if (allowedCells.Count > 0)
                GenDraw.DrawFieldEdges(allowedCells, AllowedColor);
            if (blockedCells.Count > 0)
                GenDraw.DrawFieldEdges(blockedCells, BlockedColor);
        }

        /// <summary>
        /// 鼠标悬停时在左侧显示该墙独立的射击规则面板，只列隔墙射击状态，不显示通行规则。
        /// 使用独立 ImmediateWindow ID，避免与通行工具信息面板冲突。
        /// </summary>
        public static void DrawWallInfo(Building_OmniPhantomWall2 wall)
        {
            if (wall == null)
                return;

            const float width = 320f;
            const float height = 81f;
            Rect rect = new Rect(20f, (UI.screenHeight / 2f) - (height / 2f), width, height);

            Find.WindowStack.ImmediateWindow(89237411, rect, WindowLayer.GameUI, () =>
            {
                if (wall == null || wall.Destroyed)
                    return;

                Rect innerRect = rect.AtZero().ContractedBy(10f);
                Text.Font = GameFont.Small;
                Text.Anchor = TextAnchor.UpperLeft;

                Widgets.Label(
                    new Rect(innerRect.x, innerRect.y, innerRect.width, 26f),
                    "OPW_ShotThrough_WallTitle".Translate());

                GUI.color = wall.allowFriendlyShotsThrough ? AllowedColor : BlockedColor;
                Widgets.Label(
                    new Rect(innerRect.x + 10f, innerRect.y + 30f, innerRect.width - 10f, 26f),
                    "• " + wall.GetShotThroughSummary());

                GUI.color = Color.white;
                Text.Font = GameFont.Small;
            }, true, false, 0.7f);
        }

        /// <summary>右下方的两选一面板：只在本工具激活时显示。</summary>
        public override void DoExtraGuiControls(float leftX, float bottomY)
        {
            // 鼠标指向的二代墙：左侧只显示独立的隔墙射击规则面板。
            DrawWallInfo(mouseOverWall);

            const float width = 430f;
            const int optionCount = 2;
            const float rowStride = 26f;
            const float topHeaderHeight = 28f;
            const float windowPadding = 10f;
            float height = topHeaderHeight + optionCount * rowStride + windowPadding + 10f;

            Rect winRect = new Rect(leftX + 250f, UI.screenHeight - height - 60f, width, height);
            Find.WindowStack.ImmediateWindow(73625892, winRect, WindowLayer.GameUI, () =>
            {
                Rect rect = winRect.AtZero().ContractedBy(5f);
                Text.Font = GameFont.Small;

                Widgets.Label(
                    new Rect(rect.x, rect.y, rect.width, 24f),
                    "OPW_ShotThrough_Select".Translate());

                Rect optionArea = rect;
                optionArea.yMin += topHeaderHeight;
                float buttonHeight = 24f;
                float y = optionArea.y;

                Rect allowRect = new Rect(optionArea.x, y, optionArea.width, buttonHeight);
                if (Widgets.RadioButtonLabeled(
                    allowRect,
                    "OPW_ShotThrough_OptionAllow".Translate(),
                    allowFriendlyShots))
                {
                    allowFriendlyShots = true;
                    SoundDefOf.Click.PlayOneShotOnCamera();
                }

                y += buttonHeight + 2f;
                Rect blockRect = new Rect(optionArea.x, y, optionArea.width, buttonHeight);
                if (Widgets.RadioButtonLabeled(
                    blockRect,
                    "OPW_ShotThrough_OptionBlock".Translate(),
                    !allowFriendlyShots))
                {
                    allowFriendlyShots = false;
                    SoundDefOf.Click.PlayOneShotOnCamera();
                }
            });
        }

        public override bool AlwaysDoGuiControls => true;
    }
}
