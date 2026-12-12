using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace FullyAutomaticOmniCrafter
{
    /// <summary>
    /// 复制体标记。原版 <c>Pawn.Notify_DuplicatedFrom</c> 在 GenSpawn 之前调用，
    /// 此时 pawn 没有 Map、不能就地销毁，只能先记下来，等 SpawnSetup 或维护周期转交销毁队列。
    /// </summary>
    internal static class OmniWorkProxyDuplicateTracker
    {
        private static readonly Dictionary<Pawn, int> Marked = new Dictionary<Pawn, int>();
        private const int MarkLifetimeTicks = 600;

        internal static void Mark(Pawn pawn)
        {
            if (pawn == null || pawn.Destroyed) return;
            int now = Find.TickManager?.TicksGame ?? 0;
            Marked[pawn] = now;
        }

        /// <summary>取走标记；返回 true 表示该 pawn 是复制体。</summary>
        internal static bool TryTake(Pawn pawn)
        {
            if (pawn == null) return false;
            return Marked.Remove(pawn);
        }

        internal static bool IsMarked(Pawn pawn)
        {
            return pawn != null && Marked.ContainsKey(pawn);
        }

        internal static void ClearAll()
        {
            Marked.Clear();
        }

        /// <summary>清理长时间没有 Spawn 的标记，避免异常路径留下强引用。</summary>
        internal static void Prune(int now)
        {
            if (Marked.Count == 0) return;
            List<Pawn> stale = null;
            foreach (KeyValuePair<Pawn, int> pair in Marked)
            {
                if (pair.Key == null || pair.Key.Destroyed || now - pair.Value > MarkLifetimeTicks)
                {
                    if (stale == null) stale = new List<Pawn>();
                    stale.Add(pair.Key);
                }
            }
            if (stale == null) return;
            for (int i = 0; i < stale.Count; i++) Marked.Remove(stale[i]);
        }
    }

    /// <summary>只做标记，不改变原版复制结果；真正销毁由 MapComponent 的 tick 栈执行。</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.Notify_DuplicatedFrom))]
    internal static class Patch_OmniWorkProxy_NotifyDuplicated
    {
        [HarmonyPostfix]
        private static void Postfix(Pawn __instance, Pawn source)
        {
            if (!OmniWorkProxyUtility.IsProxy(__instance)) return;
            // 只处理“代理被复制”。复制体本身也是代理 kindDef，source 是原代理。
            if (!OmniWorkProxyUtility.IsProxy(source)) return;
            OmniWorkProxyDuplicateTracker.Mark(__instance);
        }
    }
}
