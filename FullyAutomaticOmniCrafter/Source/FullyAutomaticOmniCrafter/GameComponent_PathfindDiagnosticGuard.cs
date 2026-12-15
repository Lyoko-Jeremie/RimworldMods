using UnityEngine;
using Verse;

namespace FullyAutomaticOmniCrafter
{
    /// <summary>
    /// 寻路诊断工具的静态状态守卫。
    /// 1. 新建 Game 时（构造函数）清空旧游戏残留的路径与静态状态。
    /// 2. 每帧检查 Targeter 回调心跳：全局 Targeter 被其它命令直接 BeginTargeting 覆盖时，
    ///    原版不会调用本工具的 actionWhenFinished，这里在心跳中断后释放池化路径并复位。
    /// RimWorld 的 Game.FillComponents 会用反射自动实例化所有 GameComponent 子类，无需手动注册。
    /// </summary>
    public sealed class GameComponent_PathfindDiagnosticGuard : GameComponent
    {
        public GameComponent_PathfindDiagnosticGuard(Game game)
        {
            PathfindDiagnosticController.NotifyNewGame();
        }

        public override void GameComponentUpdate()
        {
            PathfindDiagnosticController.TickGuard();
        }
    }
}
