using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace FullyAutomaticOmniCrafter
{
    /// <summary>
    /// RJW（rim.job.world）兼容：该 Mod 的性器官是 Hediff，不是原版 BodyPartRecord，
    /// 因此 Sanitize 不能把它当普通第三方 hediff 删除，RestorePart 也修不了它。
    /// 当前只做“保留已有实例，并在 RestorePart 误删后补回”；不主动给没有器官的代理添加。
    /// </summary>
    internal static class OmniWorkProxyRJWCompat
    {
        public struct SexPartSnapshot
        {
            public HediffDef def;
            public BodyPartRecord part;
        }

        private static bool initialized;
        private static bool active;
        private static Type sexPartCompType;

        private static bool Init()
        {
            if (initialized) return active;
            initialized = true;
            if (!ModsConfig.IsActive("rim.job.world"))
            {
                active = false;
                return false;
            }
            sexPartCompType = AccessTools.TypeByName("rjw.HediffComp_SexPart");
            active = sexPartCompType != null;
            return active;
        }

        public static bool Active => Init();

        public static bool IsSexPart(Hediff hediff)
        {
            if (!Active || hediff == null) return false;
            if (!(hediff is HediffWithComps withComps) || withComps.comps == null) return false;
            List<HediffComp> comps = withComps.comps;
            for (int i = 0; i < comps.Count; i++)
            {
                HediffComp comp = comps[i];
                if (comp != null && sexPartCompType.IsInstanceOfType(comp)) return true;
            }
            return false;
        }

        public static void CaptureSexParts(Pawn pawn, List<SexPartSnapshot> into)
        {
            if (into == null) return;
            if (!Active || pawn?.health?.hediffSet == null) return;
            List<Hediff> hediffs = pawn.health.hediffSet.hediffs;
            for (int i = 0; i < hediffs.Count; i++)
            {
                Hediff hediff = hediffs[i];
                if (!IsSexPart(hediff)) continue;
                into.Add(new SexPartSnapshot { def = hediff.def, part = hediff.Part });
            }
        }

        public static bool RestoreSexParts(Pawn pawn, List<SexPartSnapshot> snapshots)
        {
            if (!Active || pawn?.health?.hediffSet == null || snapshots == null || snapshots.Count == 0)
                return false;
            bool changed = false;
            for (int i = 0; i < snapshots.Count; i++)
            {
                SexPartSnapshot snapshot = snapshots[i];
                if (snapshot.def == null) continue;
                if (HasSexPartAt(pawn, snapshot.def, snapshot.part)) continue;
                try
                {
                    pawn.health.AddHediff(snapshot.def, snapshot.part);
                    changed = true;
                }
                catch (Exception error)
                {
                    Log.ErrorOnce("[OmniWorkstation] failed to restore RJW sex part: " + error,
                        Gen.HashCombineInt(pawn.thingIDNumber, 61822307));
                }
            }
            return changed;
        }

        private static bool HasSexPartAt(Pawn pawn, HediffDef def, BodyPartRecord part)
        {
            List<Hediff> hediffs = pawn.health.hediffSet.hediffs;
            for (int i = 0; i < hediffs.Count; i++)
            {
                Hediff hediff = hediffs[i];
                if (hediff != null && hediff.def == def && hediff.Part == part) return true;
            }
            return false;
        }
    }
}
