using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace FullyAutomaticOmniCrafter
{
    /// <summary>
    /// 寻路诊断入口：在建筑菜单中选择一种诊断模式。
    /// 重写 ProcessInput 且不调用 base，避免本工具成为 DesignatorManager 的常驻设计器抢占地图点击；
    /// 真正的鼠标交互交给原版 Targeter 光标选择器完成。
    /// </summary>
    public class Designator_PathfindDiagnostic : Designator
    {
        public Designator_PathfindDiagnostic()
        {
            defaultLabel = "PFD_Label".Translate();
            defaultDesc = "PFD_Desc".Translate();
            icon = PhantomWall2DesignatorTex.IconSelectPreset;
            activateSound = SoundDefOf.Tick_Tiny;
            useMouseIcon = false;
        }

        public override void ProcessInput(Event ev)
        {
            if (!CheckCanInteract())
                return;

            activateSound.PlayOneShotOnCamera();
            // 重写 ProcessInput 后不会再走 DesignatorManager.Select(this)，需主动取消旧设计器，
            // 否则旧设计器仍会优先处理地图点击（DesignatorManager 先于 Targeter）。
            Find.DesignatorManager.Deselect();

            List<FloatMenuOption> options = new List<FloatMenuOption>();
            options.Add(new FloatMenuOption("PFD_ModeSingle".Translate(), delegate
            {
                PathfindDiagnosticController.Start(PathfindDiagnosticMode.Single);
            }));
            options.Add(new FloatMenuOption("PFD_ModeVanilla".Translate(), delegate
            {
                PathfindDiagnosticController.Start(PathfindDiagnosticMode.VanillaSelection);
            }));
            options.Add(new FloatMenuOption("PFD_ModeCursor".Translate(), delegate
            {
                PathfindDiagnosticController.Start(PathfindDiagnosticMode.CursorAccumulation);
            }));
            options.Add(new FloatMenuOption("PFD_ModeHybrid".Translate(), delegate
            {
                PathfindDiagnosticController.Start(PathfindDiagnosticMode.Hybrid);
            }));
            options.Add(new FloatMenuOption("PFD_ModeRules".Translate(), delegate
            {
                PathfindDiagnosticController.Start(PathfindDiagnosticMode.PassabilityRules);
            }));
            Find.WindowStack.Add(new FloatMenu(options));
        }

        public override AcceptanceReport CanDesignateCell(IntVec3 c)
        {
            return false;
        }

        public override void DesignateSingleCell(IntVec3 c)
        {
        }
    }
}
