using HarmonyLib;
using RimWorld;
using Verse;

namespace FullyAutomaticOmniCrafter
{
    /// <summary>
    /// 金属怪形污染：代理不得获得 MetalhorrorImplant。
    /// A1 拦 AddHediff（所有路径的最终汇聚点）；A2 拦 Infect（避免其内部强转 null）；
    /// A3 让 CanBeInfected 对代理直接返回 false；A4 兜住旧存档/第三方直写，在 Emerge 前移除。
    /// 真正需要“感染即销毁”的兜底在 MapComponent 维护周期。
    /// </summary>
    [HarmonyPatch(typeof(Pawn_HealthTracker), nameof(Pawn_HealthTracker.AddHediff),
        new[] { typeof(HediffDef), typeof(BodyPartRecord), typeof(DamageInfo?), typeof(DamageWorker.DamageResult) })]
    internal static class Patch_OmniWorkProxy_BlockMetalhorrorHediffDef
    {
        [HarmonyPrefix]
        private static bool Prefix(Pawn_HealthTracker __instance, Pawn ___pawn, HediffDef def,
            ref Hediff __result)
        {
            if (!ModsConfig.AnomalyActive) return true;
            if (def == null || def != HediffDefOf.MetalhorrorImplant) return true;
            if (!OmniWorkProxyUtility.IsProxy(___pawn)) return true;
            __result = null;
            return false;
        }
    }

    [HarmonyPatch(typeof(Pawn_HealthTracker), nameof(Pawn_HealthTracker.AddHediff),
        new[] { typeof(Hediff), typeof(BodyPartRecord), typeof(DamageInfo?), typeof(DamageWorker.DamageResult) })]
    internal static class Patch_OmniWorkProxy_BlockMetalhorrorHediff
    {
        [HarmonyPrefix]
        private static bool Prefix(Pawn ___pawn, Hediff hediff)
        {
            if (!ModsConfig.AnomalyActive) return true;
            if (hediff == null || hediff.def != HediffDefOf.MetalhorrorImplant) return true;
            return !OmniWorkProxyUtility.IsProxy(___pawn);
        }
    }

    [HarmonyPatch(typeof(MetalhorrorUtility), nameof(MetalhorrorUtility.Infect))]
    internal static class Patch_OmniWorkProxy_BlockMetalhorrorInfect
    {
        [HarmonyPrefix]
        private static bool Prefix(Pawn pawn)
        {
            return !OmniWorkProxyUtility.IsProxy(pawn);
        }
    }

    [HarmonyPatch(typeof(MetalhorrorUtility), nameof(MetalhorrorUtility.CanBeInfected))]
    internal static class Patch_OmniWorkProxy_MetalhorrorCanBeInfected
    {
        [HarmonyPostfix]
        private static void Postfix(Pawn pawn, ref bool __result)
        {
            if (OmniWorkProxyUtility.IsProxy(pawn)) __result = false;
        }
    }

    [HarmonyPatch(typeof(MetalhorrorUtility), nameof(MetalhorrorUtility.SpawnMetalhorror))]
    internal static class Patch_OmniWorkProxy_BlockMetalhorrorSpawn
    {
        [HarmonyPrefix]
        private static bool Prefix(Pawn infected, Hediff_MetalhorrorImplant hediff)
        {
            // 兜住“已 emerging 且到点”的直呼路径：它不经过 Emerge，A5 拦不到。
            if (!OmniWorkProxyUtility.IsProxy(infected)) return true;
            try
            {
                if (hediff != null && infected.health != null)
                    infected.health.RemoveHediff(hediff);
            }
            catch (System.Exception error)
            {
                Log.ErrorOnce("[OmniWorkstation] failed to remove metalhorror spawn source: " + error,
                    Gen.HashCombineInt(infected?.thingIDNumber ?? 0, 78120456));
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(Hediff_MetalhorrorImplant), nameof(Hediff_MetalhorrorImplant.Emerge))]
    internal static class Patch_OmniWorkProxy_BlockMetalhorrorEmerge
    {
        [HarmonyPrefix]
        private static bool Prefix(Hediff_MetalhorrorImplant __instance)
        {
            if (!OmniWorkProxyUtility.IsProxy(__instance?.pawn)) return true;
            try
            {
                if (__instance.pawn?.health != null)
                    __instance.pawn.health.RemoveHediff(__instance);
            }
            catch (System.Exception error)
            {
                Log.ErrorOnce("[OmniWorkstation] failed to remove metalhorror implant: " + error,
                    Gen.HashCombineInt(__instance.pawn?.thingIDNumber ?? 0, 78120455));
            }
            return false;
        }
    }
}
