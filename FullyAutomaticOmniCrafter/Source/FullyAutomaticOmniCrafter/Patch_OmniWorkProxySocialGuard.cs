using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace FullyAutomaticOmniCrafter
{
    /// <summary>
    /// 实时拦截：代理不参与任何“自愿加入”的 Lord（婚礼、派对、远行队等）。
    /// 这是主路径；即便第三方绕过，Lord.AddPawnInternal 的纵深拦截仍会拒绝。
    /// </summary>
    [HarmonyPatch(typeof(ThinkNode_JoinVoluntarilyJoinableLord),
        nameof(ThinkNode_JoinVoluntarilyJoinableLord.TryIssueJobPackage))]
    internal static class Patch_OmniWorkProxy_JoinVoluntarilyJoinableLord
    {
        [HarmonyPrefix]
        private static bool Prefix(Pawn pawn, ref ThinkResult __result)
        {
            if (!OmniWorkProxyUtility.IsProxy(pawn)) return true;
            OmniWorkProxyUtility.ClearLordMembership(pawn);
            __result = ThinkResult.NoJob;
            return false;
        }
    }

    /// <summary>
    /// 纵深防御：无论 AddPawn 还是 AddPawns（LordMaker），最终都汇聚到 AddPawnInternal。
    /// 代理不允许成为任何 Lord 的成员；合法跨层工作不依赖 Lord。
    /// </summary>
    [HarmonyPatch(typeof(Lord), "AddPawnInternal",
        new[] { typeof(Pawn), typeof(bool) })]
    internal static class Patch_OmniWorkProxy_BlockLordAddPawn
    {
        [HarmonyPrefix]
        private static bool Prefix(Pawn p)
        {
            return !OmniWorkProxyUtility.IsProxy(p);
        }
    }
}
