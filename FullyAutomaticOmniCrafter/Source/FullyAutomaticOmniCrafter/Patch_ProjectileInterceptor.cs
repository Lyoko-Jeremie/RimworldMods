using HarmonyLib;
using RimWorld;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using Verse;
using UnityEngine;
using Verse.AI;

namespace FullyAutomaticOmniCrafter
{

    [HarmonyPatch(typeof(OrbitalStrike), "Tick")]
    public static class Patch_OrbitalStrike_Tick
    {
        // ThreadLocal：每线程独立缓存，无锁无竞争。patch 可能被任意线程调用（tick/其他 Mod 线程）。
        private static readonly ThreadLocal<Map> cachedMap = new ThreadLocal<Map>();
        private static readonly ThreadLocal<OmniInterceptorTracker> cachedTracker = new ThreadLocal<OmniInterceptorTracker>();

        public static void Postfix(OrbitalStrike __instance)
        {
            if (!__instance.Spawned) return;
            Map map = __instance.Map;
            if (map == null) return;

            if (map != cachedMap.Value || cachedTracker.Value == null)
            {
                cachedMap.Value = map;
                cachedTracker.Value = map.GetComponent<OmniInterceptorTracker>();
            }

            if (cachedTracker.Value == null || cachedTracker.Value.allInterceptors.Count == 0) return;

            float radius = 0f;
            if (__instance is PowerBeam) radius = 15f;
            else if (__instance is Bombardment b) radius = b.impactAreaRadius + 8f; // 加上爆炸半径

            if (cachedTracker.Value.IsAreaProtected(__instance.Position, radius, __instance.instigator, out _))
            {
                __instance.Destroy();
            }
        }
    }


    [HarmonyPatch(typeof(Verb), "CanHitTargetFrom")]
    public static class Patch_Verb_LaunchProjectile_CanHitTargetFrom
    {
        private static readonly ThreadLocal<Map> cachedMap = new ThreadLocal<Map>();
        private static readonly ThreadLocal<OmniInterceptorTracker> cachedTracker = new ThreadLocal<OmniInterceptorTracker>();

        public static void Postfix(Verb __instance, IntVec3 root, LocalTargetInfo targ, ref bool __result)
        {
            if (!__result || !(__instance is Verb_LaunchProjectile)) return;
            
            Thing caster = __instance.caster;
            if (caster == null) return;
            Map map = caster.Map;
            if (map == null) return;

            if (map != cachedMap.Value || cachedTracker.Value == null)
            {
                cachedMap.Value = map;
                cachedTracker.Value = map.GetComponent<OmniInterceptorTracker>();
            }

            if (cachedTracker.Value == null || cachedTracker.Value.allInterceptors.Count == 0) return;

            // 如果攻击者是敌人，且目标位置受保护，拦截
            if (cachedTracker.Value.IsTargetProtected(targ.Thing, caster) || 
                (targ.HasThing == false && cachedTracker.Value.IsCellProtected(targ.Cell, caster, out _)))
            {
                __result = false;
                return;
            }

            // 如果攻击者自己就在受保护位置（敌方护盾内），也不能向外射击
            if (cachedTracker.Value.IsCellProtected(root, caster, out _))
            {
                __result = false;
                return;
            }
        }
    }

    [HarmonyPatch(typeof(Pawn_PathFollower), "CostToMoveIntoCell", typeof(Pawn), typeof(IntVec3))]
    public static class Patch_Pawn_PathFollower_CostToMoveIntoCell
    {
        private static readonly ThreadLocal<Map> cachedMap = new ThreadLocal<Map>();
        private static readonly ThreadLocal<OmniInterceptorTracker> cachedTracker = new ThreadLocal<OmniInterceptorTracker>();

        public static void Postfix(Pawn pawn, IntVec3 c, ref float __result)
        {
            if (__result >= 10000f) return;

            Map map = pawn.Map;
            if (map == null) return;

            if (map != cachedMap.Value || cachedTracker.Value == null)
            {
                cachedMap.Value = map;
                cachedTracker.Value = map.GetComponent<OmniInterceptorTracker>();
            }

            if (cachedTracker.Value == null || cachedTracker.Value.allInterceptors.Count == 0) return;

            if (cachedTracker.Value.IsCellProtected(c, pawn, out _))
            {
                __result = 10000f;
            }
        }
    }

    [HarmonyPatch(typeof(AttackTargetFinder), "BestAttackTarget")]
    public static class Patch_AttackTargetFinder_BestAttackTarget
    {
        private static readonly ThreadLocal<Map> cachedMap = new ThreadLocal<Map>();
        private static readonly ThreadLocal<OmniInterceptorTracker> cachedTracker = new ThreadLocal<OmniInterceptorTracker>();

        public static void Postfix(ref IAttackTarget __result, IAttackTargetSearcher searcher)
        {
            if (__result == null) return; // 性能优化：如果没有目标，不需要过滤

            Thing searcherThing = searcher.Thing;
            if (searcherThing == null) return;
            Map map = searcherThing.Map;
            if (map == null) return;

            if (map != cachedMap.Value || cachedTracker.Value == null)
            {
                cachedMap.Value = map;
                cachedTracker.Value = map.GetComponent<OmniInterceptorTracker>();
            }

            if (cachedTracker.Value == null || cachedTracker.Value.allInterceptors.Count == 0) return;

            // 如果已经有了目标，检查目标是否受保护（如果是敌人在攻击，则拦截）
            if (cachedTracker.Value.IsTargetProtected(__result.Thing, searcherThing))
            {
                __result = null;
                return;
            }

            // 额外逻辑：如果攻击者自己就在某个敌方护盾内，他也不能攻击任何人
            if (cachedTracker.Value.IsCellProtected(searcherThing.Position, searcherThing, out _))
            {
                __result = null;
            }
        }
    }

    [HarmonyPatch(typeof(Explosion), "StartExplosion")]
    public static class Patch_Explosion_StartExplosion
    {
        private static readonly ThreadLocal<Map> cachedMap = new ThreadLocal<Map>();
        private static readonly ThreadLocal<OmniInterceptorTracker> cachedTracker = new ThreadLocal<OmniInterceptorTracker>();

        public static bool Prefix(Explosion __instance)
        {
            Map map = __instance.Map;
            if (map == null) return true;

            if (map != cachedMap.Value || cachedTracker.Value == null)
            {
                cachedMap.Value = map;
                cachedTracker.Value = map.GetComponent<OmniInterceptorTracker>();
            }

            if (cachedTracker.Value == null || cachedTracker.Value.allInterceptors.Count == 0) return true;

            // 如果爆炸范围涉及受保护区域（且来源是敌人/无主），则抑制
            if (cachedTracker.Value.IsAreaProtected(__instance.Position, __instance.radius, __instance.instigator, out _))
            {
                return false;
            }

            return true;
        }
    }

    internal enum OmniSkyfallerOrigin
    {
        Unknown,
        Friendly,
        Hostile,
        BenignUnowned,
        HazardousUnowned
    }

    /// <summary>
    /// 记录原版 Thing/Faction 无法表达的投送来源。弱引用不会延长货物或 Pawn 的生命周期。
    /// </summary>
    internal static class OmniSkyfallerOriginRegistry
    {
        private sealed class OriginEntry
        {
            public OmniSkyfallerOrigin origin;
        }

        private static readonly ConditionalWeakTable<Thing, OriginEntry> origins =
            new ConditionalWeakTable<Thing, OriginEntry>();

        public static void Mark(Thing thing, OmniSkyfallerOrigin origin)
        {
            if (thing == null || origin == OmniSkyfallerOrigin.Unknown)
            {
                return;
            }

            origins.GetValue(thing, CreateEntry).origin = origin;
        }

        public static bool TryGet(Thing thing, out OmniSkyfallerOrigin origin)
        {
            if (thing != null && origins.TryGetValue(thing, out OriginEntry entry))
            {
                origin = entry.origin;
                return origin != OmniSkyfallerOrigin.Unknown;
            }

            origin = OmniSkyfallerOrigin.Unknown;
            return false;
        }

        private static OriginEntry CreateEntry(Thing thing)
        {
            return new OriginEntry();
        }
    }

    /// <summary>轨道商船交付没有阵营字段，必须在权威入口记录为合法无主投送。</summary>
    [HarmonyPatch(typeof(TradeUtility), nameof(TradeUtility.SpawnDropPod))]
    public static class Patch_TradeUtility_SpawnDropPod
    {
        public static void Prefix(Thing t)
        {
            OmniSkyfallerOriginRegistry.Mark(t, OmniSkyfallerOrigin.BenignUnowned);
        }
    }

    /// <summary>任务空投可能没有阵营；在任务信号实际触发时记录其语义来源。</summary>
    [HarmonyPatch(typeof(QuestPart_DropPods), nameof(QuestPart_DropPods.Notify_QuestSignalReceived))]
    public static class Patch_QuestPart_DropPods_Notify_QuestSignalReceived
    {
        public static void Prefix(QuestPart_DropPods __instance, Signal signal)
        {
            if (signal.tag != __instance.inSignal)
            {
                return;
            }

            OmniSkyfallerOrigin origin;
            if (__instance.joinPlayer || __instance.makePrisoners)
            {
                origin = OmniSkyfallerOrigin.Friendly;
            }
            else if (__instance.faction != null)
            {
                origin = __instance.faction.HostileTo(Faction.OfPlayer)
                    ? OmniSkyfallerOrigin.Hostile
                    : OmniSkyfallerOrigin.Friendly;
            }
            else
            {
                origin = OmniSkyfallerOrigin.BenignUnowned;
            }

            foreach (Thing thing in __instance.Things)
            {
                OmniSkyfallerOriginRegistry.Mark(thing, origin);
            }
        }
    }

    [HarmonyPatch(typeof(Skyfaller), "Tick")]
    public static class Patch_Skyfaller_Tick
    {
        private enum SkyfallerRelation
        {
            Pending,
            Friendly,
            Hostile,
            BenignUnowned,
            HazardousUnowned,
            Ambiguous
        }

        private sealed class SkyfallerRelationCacheEntry
        {
            public SkyfallerRelation relation = SkyfallerRelation.Pending;
            public int nextRetryAge;
            public int retryInterval = 1;
            public bool terminal;
        }

        // 只给可能被其他 Mod 延迟初始化的对象一个很短观察窗口；落点仍有充足时间被重定向。
        private const int PendingGraceTicks = 8;

        private static readonly ThreadLocal<Map> cachedMap = new ThreadLocal<Map>();
        private static readonly ThreadLocal<OmniInterceptorTracker> cachedTracker = new ThreadLocal<OmniInterceptorTracker>();
        private static readonly ConditionalWeakTable<Skyfaller, SkyfallerRelationCacheEntry> relationCache =
            new ConditionalWeakTable<Skyfaller, SkyfallerRelationCacheEntry>();

        public static void Postfix(Skyfaller __instance)
        {
            if (!__instance.Spawned) return;
            Map map = __instance.Map;
            if (map == null) return;

            if (map != cachedMap.Value || cachedTracker.Value == null)
            {
                cachedMap.Value = map;
                cachedTracker.Value = map.GetComponent<OmniInterceptorTracker>();
            }

            if (cachedTracker.Value == null || cachedTracker.Value.allInterceptors.Count == 0)
            {
                LogDecisionIfChanged(__instance, SkyfallerRelation.Pending, null, DecisionCode_NoShield,
                    "跳过：地图上没有任何护盾");
                return;
            }

            // Skyfaller 同时覆盖降落和起飞动画。明确属于玩家或非敌对派系的运输物必须放行。
            SkyfallerRelation relation = GetCachedRelation(__instance);
            if (relation == SkyfallerRelation.Pending
                || relation == SkyfallerRelation.Friendly
                || relation == SkyfallerRelation.BenignUnowned)
            {
                LogDecisionIfChanged(__instance, relation, null, DecisionCode_RelationPass,
                    "跳过：关系判定为 " + relation + "（非敌对，放行）");
                return;
            }

            // 敌对、危险无主物和最终仍无法确认来源的物体采用保守策略拦截。
            if (!cachedTracker.Value.IsCellWithinShield(__instance.Position, out var protector))
            {
                LogDecisionIfChanged(__instance, relation, null, DecisionCode_OutsideShield,
                    "跳过：落点不在任何护盾覆盖范围内", cachedTracker.Value);
                return;
            }

            if (!protector.interceptSkyfallers)
            {
                LogDecisionIfChanged(__instance, relation, protector, DecisionCode_InterceptDisabled,
                    "跳过：覆盖护盾关闭了空降物拦截（interceptSkyfallers=false）", cachedTracker.Value);
                return;
            }

            LogDecisionIfChanged(__instance, relation, protector, DecisionCode_Intercept,
                "拦截：满足全部条件，执行 RedirectOrDestroy");
            RedirectOrDestroy(__instance, protector);
        }

        // ===== 空投拦截诊断日志 =====
        // 默认开启，便于定位“为什么拦/不拦”；诊断结束后改为 false 并重新编译即可静默。
        public static bool DiagnosticLoggingEnabled = true;

        // 改为 true 会每 tick 打印一次判定（会刷屏），仅在排查落点/时序问题时临时使用。
        private const bool DiagnosticLogEveryTick = false;

        private const int DecisionCode_NoShield = 0;
        private const int DecisionCode_RelationPass = 1;
        private const int DecisionCode_OutsideShield = 2;
        private const int DecisionCode_InterceptDisabled = 3;
        private const int DecisionCode_Intercept = 4;

        private sealed class SkyfallerDiagnosticState
        {
            public int lastSignature;
            public bool hasLastSignature;
        }

        private static readonly ConditionalWeakTable<Skyfaller, SkyfallerDiagnosticState> diagnosticStates =
            new ConditionalWeakTable<Skyfaller, SkyfallerDiagnosticState>();

        private static SkyfallerDiagnosticState CreateDiagnosticState(Skyfaller skyfaller)
        {
            return new SkyfallerDiagnosticState();
        }

        /// <summary>
        /// 只在判定结果（关系、护盾、落点）发生变化时输出一条日志，避免每 tick 刷屏。
        /// </summary>
        private static void LogDecisionIfChanged(
            Skyfaller skyfaller,
            SkyfallerRelation relation,
            CompOmniProjectileInterceptor protector,
            int decisionCode,
            string decisionText,
            OmniInterceptorTracker tracker = null)
        {
            if (!DiagnosticLoggingEnabled)
            {
                return;
            }

            int signature = (int)relation;
            signature = signature * 397 + decisionCode;
            signature = signature * 397 + (protector != null ? protector.parent.thingIDNumber : 0);
            signature = signature * 397 + skyfaller.Position.x;
            signature = signature * 397 + skyfaller.Position.z;

            SkyfallerDiagnosticState state = diagnosticStates.GetValue(skyfaller, CreateDiagnosticState);
            if (!DiagnosticLogEveryTick && state.hasLastSignature && state.lastSignature == signature)
            {
                return;
            }
            state.lastSignature = signature;
            state.hasLastSignature = true;

            StringBuilder sb = new StringBuilder(512);
            sb.Append("[OmniSkyfallerDiag] tick=").Append(Find.TickManager.TicksGame);
            sb.Append(" | 判定=").Append(decisionText);
            sb.Append(" | relation=").Append(relation);
            sb.Append(" | 空降物=").Append(DescribeSkyfaller(skyfaller));
            sb.Append(" | 内容物=").Append(DescribeContainer(skyfaller.innerContainer));
            sb.Append(" | 护盾=").Append(protector != null ? DescribeProtector(protector) : "无");
            if (tracker != null)
            {
                sb.Append(" | 护盾清单=").Append(DescribeAllShields(tracker));
            }
            Log.Message(sb.ToString());
        }

        /// <summary>
        /// 输出关系判定最终落点的依据（每次 ResolveSkyfallerRelation 调用只产生一条）。
        /// </summary>
        private static void TraceResolve(
            Skyfaller skyfaller,
            string stage,
            SkyfallerRelation relation,
            string detail = null)
        {
            if (!DiagnosticLoggingEnabled)
            {
                return;
            }

            StringBuilder sb = new StringBuilder(320);
            sb.Append("[OmniSkyfallerDiag] tick=").Append(Find.TickManager.TicksGame);
            sb.Append(" | 关系判定=").Append(stage);
            sb.Append(" | relation=").Append(relation);
            sb.Append(" | 空降物=").Append(DescribeSkyfaller(skyfaller));
            sb.Append(" | 内容物=")
              .Append(skyfaller != null ? DescribeContainer(skyfaller.innerContainer) : "null");
            if (!string.IsNullOrEmpty(detail))
            {
                sb.Append(" | 依据=").Append(detail);
            }
            Log.Message(sb.ToString());
        }

        private static string DescribeSkyfaller(Skyfaller skyfaller)
        {
            if (skyfaller == null)
            {
                return "null";
            }

            ThingDef def = skyfaller.def;
            StringBuilder sb = new StringBuilder(160);
            sb.Append(def != null ? def.defName : "null");
            sb.Append('#').Append(skyfaller.thingIDNumber);
            sb.Append(" \"").Append(skyfaller.LabelShort).Append('"');
            sb.Append(" pos=").Append(skyfaller.Position);
            sb.Append(" faction=").Append(DescribeFaction(skyfaller.Faction));
            sb.Append(" age=").Append(skyfaller.ageTicks);
            sb.Append(" impact=").Append(skyfaller.ticksToImpact);
            sb.Append(" reversed=").Append(def?.skyfaller != null && def.skyfaller.reversed);
            return sb.ToString();
        }

        private static string DescribeFaction(Faction faction)
        {
            if (faction == null)
            {
                return "null";
            }

            return faction.Name
                + "[" + faction.def.defName
                + ", hostileToPlayer=" + faction.HostileTo(Faction.OfPlayer) + "]";
        }

        private static string DescribeContainer(ThingOwner container)
        {
            if (container == null)
            {
                return "null";
            }

            if (container.Count == 0)
            {
                return "empty(0)";
            }

            StringBuilder sb = new StringBuilder(256);
            sb.Append('[').Append(container.Count).Append("] ");
            int limit = Mathf.Min(container.Count, 6);
            for (int i = 0; i < limit; i++)
            {
                if (i > 0)
                {
                    sb.Append("; ");
                }

                Thing thing = container[i];
                AppendThingBrief(sb, thing);
            }

            if (container.Count > limit)
            {
                sb.Append("; ...+").Append(container.Count - limit);
            }

            return sb.ToString();
        }

        private static void AppendThingBrief(StringBuilder sb, Thing thing)
        {
            if (thing == null)
            {
                sb.Append("null");
                return;
            }

            sb.Append(thing.def != null ? thing.def.defName : "null");
            if (thing.stackCount > 1)
            {
                sb.Append('x').Append(thing.stackCount);
            }

            if (thing is Pawn pawn)
            {
                sb.Append(" Pawn=\"").Append(pawn.LabelShort).Append('"');
            }

            sb.Append(" faction=").Append(DescribeFaction(thing.Faction));

            if (OmniSkyfallerOriginRegistry.TryGet(thing, out OmniSkyfallerOrigin origin))
            {
                sb.Append(" origin=").Append(origin);
            }

            if (thing is ActiveTransporter transporter && transporter.Contents != null)
            {
                ThingDef sentDef = transporter.Contents.sentTransporterDef;
                sb.Append(" sentTransporterDef=").Append(sentDef != null ? sentDef.defName : "null");
            }

            CompShuttle shuttleComp = thing.TryGetComp<CompShuttle>();
            if (shuttleComp != null)
            {
                sb.Append(" CompShuttle(player=").Append(shuttleComp.IsPlayerShuttle)
                    .Append(", permit=").Append(shuttleComp.permitShuttle).Append(')');
            }
        }

        private static string DescribeThingBrief(Thing thing)
        {
            StringBuilder sb = new StringBuilder(96);
            AppendThingBrief(sb, thing);
            return sb.ToString();
        }

        private static string DescribeProtector(CompOmniProjectileInterceptor protector)
        {
            if (protector == null)
            {
                return "无";
            }

            Thing parent = protector.parent;
            StringBuilder sb = new StringBuilder(160);
            sb.Append(parent.def != null ? parent.def.defName : "null");
            sb.Append('#').Append(parent.thingIDNumber);
            sb.Append(" pos=").Append(parent.Position);
            sb.Append(" radius=").Append(protector.Radius.ToString("F1"));
            sb.Append(" active=").Append(protector.Active);
            sb.Append(" shieldEnabled=").Append(protector.shieldEnabled);
            sb.Append(" interceptSkyfallers=").Append(protector.interceptSkyfallers);
            return sb.ToString();
        }

        /// <summary>
        /// 打印地图上全部护盾的简要状态，便于判断“落点为什么不在护盾内/为什么取到的是另一个护盾”。
        /// </summary>
        private static string DescribeAllShields(OmniInterceptorTracker tracker)
        {
            if (tracker == null || tracker.allInterceptors.Count == 0)
            {
                return "无";
            }

            StringBuilder sb = new StringBuilder(256);
            int limit = Mathf.Min(tracker.allInterceptors.Count, 8);
            for (int i = 0; i < limit; i++)
            {
                if (i > 0)
                {
                    sb.Append("; ");
                }

                CompOmniProjectileInterceptor inter = tracker.allInterceptors[i];
                if (inter == null || inter.parent == null)
                {
                    sb.Append("null");
                    continue;
                }

                sb.Append(inter.parent.def != null ? inter.parent.def.defName : "null");
                sb.Append('#').Append(inter.parent.thingIDNumber);
                sb.Append('@').Append(inter.parent.Position);
                sb.Append(" r=").Append(inter.Radius.ToString("F1"));
                sb.Append(" active=").Append(inter.Active);
                sb.Append(" shieldEnabled=").Append(inter.shieldEnabled);
                sb.Append(" interceptSkyfallers=").Append(inter.interceptSkyfallers);
            }

            if (tracker.allInterceptors.Count > limit)
            {
                sb.Append("; ...+").Append(tracker.allInterceptors.Count - limit);
            }

            return sb.ToString();
        }

        private static SkyfallerRelationCacheEntry CreateRelationCacheEntry(Skyfaller skyfaller)
        {
            return new SkyfallerRelationCacheEntry();
        }

        private static SkyfallerRelation GetCachedRelation(Skyfaller skyfaller)
        {
            SkyfallerRelationCacheEntry entry = relationCache.GetValue(
                skyfaller,
                CreateRelationCacheEntry);
            if (entry.terminal)
            {
                return entry.relation;
            }

            if (skyfaller.ageTicks < entry.nextRetryAge)
            {
                return SkyfallerRelation.Pending;
            }

            SkyfallerRelation resolved = ResolveSkyfallerRelation(skyfaller);
            if (resolved == SkyfallerRelation.Pending || resolved == SkyfallerRelation.Ambiguous)
            {
                if (skyfaller.ageTicks < PendingGraceTicks)
                {
                    entry.relation = SkyfallerRelation.Pending;
                    entry.nextRetryAge = skyfaller.ageTicks + entry.retryInterval;
                    entry.retryInterval = entry.retryInterval < 4 ? entry.retryInterval * 2 : 4;
                    return SkyfallerRelation.Pending;
                }

                resolved = SkyfallerRelation.Ambiguous;
            }

            entry.relation = resolved;
            entry.terminal = true;
            return resolved;
        }

        private static SkyfallerRelation ResolveSkyfallerRelation(Skyfaller skyfaller)
        {
            // reversed 表示离开地图；任何离场动画都不应被防空护盾重定向。
            if (skyfaller?.def?.skyfaller != null && skyfaller.def.skyfaller.reversed)
            {
                TraceResolve(skyfaller, "reversed", SkyfallerRelation.BenignUnowned,
                    "def.skyfaller.reversed=true，属于离场动画");
                return SkyfallerRelation.BenignUnowned;
            }

            SkyfallerRelation directRelation = RelationFromFaction(skyfaller?.Faction);
            if (directRelation != SkyfallerRelation.Ambiguous)
            {
                TraceResolve(skyfaller, "faction", directRelation,
                    "skyfaller.Faction=" + DescribeFaction(skyfaller?.Faction));
                return directRelation;
            }

            ThingOwner container = skyfaller?.innerContainer;
            if (container == null || container.Count == 0)
            {
                SkyfallerRelation emptyDefRelation = RelationFromFactionDropPodDef(skyfaller?.def, true);
                if (emptyDefRelation != SkyfallerRelation.Ambiguous)
                {
                    TraceResolve(skyfaller, "empty-def", emptyDefRelation,
                        "空容器；def 匹配派系 dropPodIncoming");
                    return emptyDefRelation;
                }

                if (skyfaller is IActiveTransporter)
                {
                    TraceResolve(skyfaller, "empty-transporter", SkyfallerRelation.Pending,
                        "空容器且为 IActiveTransporter，等待内容物装配后重判");
                    return SkyfallerRelation.Pending;
                }

                TraceResolve(skyfaller, "empty-hazardous", SkyfallerRelation.HazardousUnowned,
                    "空容器、无派系 def 匹配、非运输器");
                return SkyfallerRelation.HazardousUnowned;
            }

            SkyfallerRelation contentsRelation = SkyfallerRelation.Ambiguous;
            for (int i = 0; i < container.Count; i++)
            {
                SkyfallerRelation relation = ResolveTransportThingRelation(container[i], true);
                if (relation == SkyfallerRelation.Hostile)
                {
                    TraceResolve(skyfaller, "contents", SkyfallerRelation.Hostile,
                        "第 " + i + " 项=" + DescribeThingBrief(container[i]) + " 判定为敌对");
                    return SkyfallerRelation.Hostile;
                }

                if (relation == SkyfallerRelation.Friendly)
                {
                    contentsRelation = SkyfallerRelation.Friendly;
                }
                else if (relation == SkyfallerRelation.BenignUnowned
                         && contentsRelation == SkyfallerRelation.Ambiguous)
                {
                    contentsRelation = SkyfallerRelation.BenignUnowned;
                }
            }

            if (contentsRelation != SkyfallerRelation.Ambiguous)
            {
                TraceResolve(skyfaller, "contents", contentsRelation, "内容物聚合结果");
                return contentsRelation;
            }

            SkyfallerRelation defRelation = RelationFromFactionDropPodDef(skyfaller?.def, true);
            if (defRelation != SkyfallerRelation.Ambiguous)
            {
                TraceResolve(skyfaller, "def", defRelation,
                    "内容物未知；def 匹配派系 dropPodIncoming");
                return defRelation;
            }

            // 原版的正常 ShuttleIncoming 不承担敌袭；显式敌对阵营已优先判定，载荷可能是俘虏，不能作为敌意依据。
            if (skyfaller is ShuttleIncoming)
            {
                TraceResolve(skyfaller, "shuttle-incoming", SkyfallerRelation.BenignUnowned,
                    "原版 ShuttleIncoming 不承担敌袭，按无主良性放行");
                return SkyfallerRelation.BenignUnowned;
            }

            SkyfallerRelation fallback = skyfaller is IActiveTransporter
                ? SkyfallerRelation.Ambiguous
                : SkyfallerRelation.HazardousUnowned;
            TraceResolve(skyfaller, "fallback", fallback,
                skyfaller is IActiveTransporter
                    ? "无法确认来源的运输器，宽限期后按 Ambiguous 保守拦截"
                    : "无法确认来源的非运输器，按危险无主拦截");
            return fallback;
        }

        private static SkyfallerRelation ResolveTransportThingRelation(Thing thing, bool isCarrier)
        {
            if (thing == null)
            {
                return SkyfallerRelation.Ambiguous;
            }

            if (OmniSkyfallerOriginRegistry.TryGet(thing, out OmniSkyfallerOrigin origin))
            {
                return RelationFromOrigin(origin);
            }

            SkyfallerRelation directRelation = RelationFromFaction(thing.Faction);
            if (directRelation != SkyfallerRelation.Ambiguous)
            {
                return directRelation;
            }

            CompShuttle shuttleComp = thing.TryGetComp<CompShuttle>();
            if (shuttleComp != null)
            {
                // requiredPawns/实际载荷可能包含待押送的敌对俘虏，不能据此把穿梭机判为敌对。
                return shuttleComp.IsPlayerShuttle || shuttleComp.permitShuttle
                    ? SkyfallerRelation.Friendly
                    : SkyfallerRelation.Ambiguous;
            }

            if (!(thing is ActiveTransporter transporter) || transporter.Contents == null)
            {
                return SkyfallerRelation.Ambiguous;
            }

            ActiveTransporterInfo info = transporter.Contents;
            Thing shuttle = info.GetShuttle();
            if (shuttle != null)
            {
                SkyfallerRelation shuttleRelation = ResolveTransportThingRelation(shuttle, true);
                if (shuttleRelation != SkyfallerRelation.Ambiguous
                    && shuttleRelation != SkyfallerRelation.Pending)
                {
                    return shuttleRelation;
                }
            }

            // 原版玩家运输仓在 CompLaunchable.TryLaunch 中记录发射器 Def，
            // 敌袭空投则通过派系的 dropPodIncoming 创建，不设置该字段。
            if (isCarrier && info.sentTransporterDef != null)
            {
                return SkyfallerRelation.Friendly;
            }

            ThingOwner innerContainer = info.innerContainer;
            if (innerContainer == null)
            {
                return SkyfallerRelation.Pending;
            }

            SkyfallerRelation contentsRelation = SkyfallerRelation.Ambiguous;
            for (int i = 0; i < innerContainer.Count; i++)
            {
                Thing containedThing = innerContainer[i];
                if (containedThing == shuttle)
                {
                    continue;
                }

                SkyfallerRelation relation = ResolveTransportThingRelation(containedThing, false);
                if (relation == SkyfallerRelation.Hostile)
                {
                    return SkyfallerRelation.Hostile;
                }

                if (relation == SkyfallerRelation.Friendly)
                {
                    contentsRelation = SkyfallerRelation.Friendly;
                }
                else if (relation == SkyfallerRelation.BenignUnowned
                         && contentsRelation == SkyfallerRelation.Ambiguous)
                {
                    contentsRelation = SkyfallerRelation.BenignUnowned;
                }
            }

            if (contentsRelation != SkyfallerRelation.Ambiguous)
            {
                return contentsRelation;
            }

            return RelationFromFactionDropPodDef(thing.def, false);
        }

        private static SkyfallerRelation RelationFromOrigin(OmniSkyfallerOrigin origin)
        {
            switch (origin)
            {
                case OmniSkyfallerOrigin.Friendly:
                    return SkyfallerRelation.Friendly;
                case OmniSkyfallerOrigin.Hostile:
                    return SkyfallerRelation.Hostile;
                case OmniSkyfallerOrigin.BenignUnowned:
                    return SkyfallerRelation.BenignUnowned;
                case OmniSkyfallerOrigin.HazardousUnowned:
                    return SkyfallerRelation.HazardousUnowned;
                default:
                    return SkyfallerRelation.Ambiguous;
            }
        }

        private static SkyfallerRelation RelationFromFaction(Faction faction)
        {
            if (faction == null)
            {
                return SkyfallerRelation.Ambiguous;
            }

            return faction.HostileTo(Faction.OfPlayer)
                ? SkyfallerRelation.Hostile
                : SkyfallerRelation.Friendly;
        }

        private static SkyfallerRelation RelationFromFactionDropPodDef(ThingDef thingDef, bool incoming)
        {
            if (thingDef == null || Find.FactionManager == null)
            {
                return SkyfallerRelation.Ambiguous;
            }

            SkyfallerRelation result = SkyfallerRelation.Ambiguous;
            var factions = Find.FactionManager.AllFactionsListForReading;
            for (int i = 0; i < factions.Count; i++)
            {
                Faction faction = factions[i];
                ThingDef factionThingDef = incoming
                    ? faction.def.dropPodIncoming
                    : faction.def.dropPodActive;
                if (factionThingDef != thingDef)
                {
                    continue;
                }

                SkyfallerRelation relation = RelationFromFaction(faction);
                if (relation == SkyfallerRelation.Hostile)
                {
                    return SkyfallerRelation.Hostile;
                }

                if (relation == SkyfallerRelation.Friendly)
                {
                    result = SkyfallerRelation.Friendly;
                }
            }

            return result;
        }

        private static void RedirectOrDestroy(Skyfaller skyfaller, CompOmniProjectileInterceptor protector)
        {
            Map map = skyfaller.Map;
            float radius = protector.Radius;
            IntVec3 center = protector.parent.Position;

            // 尝试在护盾半径外寻找最近的有效空地
            // 简单逻辑：沿着从中心到落点的向量往外推，直到超出半径
            Vector3 direction = (skyfaller.Position - center).ToVector3();
            if (direction.sqrMagnitude < 0.001f)
            {
                direction = Vector3.forward;
            }
            direction.Normalize();

            IntVec3 targetCell = center + (direction * (radius + 2f)).ToIntVec3();

            // 如果超出地图边界，尝试在地图边缘寻找
            if (!targetCell.InBounds(map))
            {
                targetCell = skyfaller.Position; // 重置，准备进行更广泛的搜索
            }

            // 在目标位置附近寻找最近的落点
            var trackerLocal = map.GetComponent<OmniInterceptorTracker>();
            if (CellFinder.TryFindRandomCellNear(targetCell, map, Mathf.CeilToInt(radius) + 15,
                    c => c.InBounds(map) 
                         && c.Standable(map) // 必须可以站立（排除墙壁、山岩）
                         && !c.Roofed(map)   // 排除有屋顶的地方（空投仓不应落在屋顶下）
                         && (trackerLocal == null || !trackerLocal.IsCellProtected(c, null, out _)), // 不在任何护盾保护范围内（保守起见，searcher传null检查是否有敌方护盾拦截，或者说不落在任何护盾里）
                    out var foundCell))
            {
                IntVec3 originCell = skyfaller.Position;
                skyfaller.Position = foundCell;
                LogRedirectAction(skyfaller, protector, "重定向",
                    "from=" + originCell + " -> to=" + foundCell);
                Messages.Message("OmniInterceptor_SkyfallerRedirected".Translate(), skyfaller, MessageTypeDefOf.NeutralEvent);
            }
            else
            {
                // 实在找不到地方落（可能是全图盾），直接销毁
                LogRedirectAction(skyfaller, protector, "销毁",
                    "找不到可用落点，from=" + skyfaller.Position);
                Messages.Message("OmniInterceptor_SkyfallerDestroyed".Translate(skyfaller.LabelCap), MessageTypeDefOf.CautionInput);
                skyfaller.Destroy();
            }
        }

        private static void LogRedirectAction(
            Skyfaller skyfaller,
            CompOmniProjectileInterceptor protector,
            string action,
            string detail)
        {
            if (!DiagnosticLoggingEnabled)
            {
                return;
            }

            StringBuilder sb = new StringBuilder(384);
            sb.Append("[OmniSkyfallerDiag] tick=").Append(Find.TickManager.TicksGame);
            sb.Append(" | 动作=").Append(action);
            sb.Append(" | ").Append(detail);
            sb.Append(" | 空降物=").Append(DescribeSkyfaller(skyfaller));
            sb.Append(" | 内容物=").Append(DescribeContainer(skyfaller.innerContainer));
            sb.Append(" | 护盾=").Append(DescribeProtector(protector));
            Log.Message(sb.ToString());
        }
    }

}
