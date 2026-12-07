using RimWorld;
using UnityEngine;
using Verse;

namespace OuterrealmTech_Doraemon
{
    /// <summary>
    /// 哆啦A梦模块共用贴图，静态构造时预加载，避免运行时反复查找。
    /// </summary>
    [StaticConstructorOnStartup]
    public static class DoraemonTex
    {
        /// <summary>选择食物图标：桌布的选择食物按钮。</summary>
        public static readonly Texture2D SelectFood =
            ContentFinder<Texture2D>.Get("UI/Commands/Doraemon/ring", false) ?? BaseContent.WhiteTex;

        /// <summary>允许搬出图标：桌布的允许搬出按钮。</summary>
        public static readonly Texture2D AllowHaulAway =
            ContentFinder<Texture2D>.Get("UI/Commands/Doraemon/allow_haul_away", false) ?? BaseContent.WhiteTex;
    }
}
