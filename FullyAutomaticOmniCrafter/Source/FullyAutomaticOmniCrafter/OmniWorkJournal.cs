using System;
using System.Collections.Generic;
using System.Reflection;
using RimWorld;
using Verse;
using Verse.AI;

namespace FullyAutomaticOmniCrafter
{
    /// <summary>代理接到的任务分类。</summary>
    internal enum OmniWorkEntryKind
    {
        /// <summary>由 WorkGiver 派发的真实工作。</summary>
        Work,
        /// <summary>非 WorkGiver 派发、且不是原版空闲名单的任务（典型是第三方空闲 ThinkNode）。</summary>
        NonWork,
        /// <summary>被本项目取消的任务。</summary>
        Blocked
    }

    /// <summary>被取消任务的原因。</summary>
    internal enum OmniWorkBlockReason
    {
        None,
        Gear,
        Entry,
        NonWork
    }

    /// <summary>
    /// 供 UI 使用的只读快照行。值类型，避免 UI 持有会被环形缓冲复用的 Entry 引用。
    /// </summary>
    internal struct OmniWorkSnapshot
    {
        public int seq;
        public int startTick;
        public int endTick;
        public bool ended;
        public JobCondition endCondition;
        public OmniWorkEntryKind kind;
        public OmniWorkBlockReason blockReason;
        public int proxyId;
        public string proxyName;
        public string mapLabel;
        public string jobDefName;
        public string jobLabel;
        public string workGiverDefName;
        public string targetSummary;
        public string giverTypeName;
        public string thinkTreeName;

        // 以下字段由窗口在刷新时计算，不属于日志本体。
        public bool loop;
        public bool fastFail;
        public bool abnormal;
    }

    /// <summary>
    /// 工作代理任务日志：运行期内存环形缓冲，不写入存档。
    ///
    /// 只记录"任务启动/结束"这类低频事件；记录时固化代理名、地图名、目标摘要等字符串，
    /// 不持有 Pawn/Thing 强引用，也不保存 Job 引用（Job 会归还原版对象池复用）。
    /// </summary>
    internal static class OmniWorkJournal
    {
        internal const int Capacity = 512;
        private const int TargetSummaryMaxLength = 60;

        private sealed class Entry
        {
            public int seq;
            public int proxyId;
            public int startTick;
            public int endTick;
            public bool ended;
            public JobCondition endCondition;
            public OmniWorkEntryKind kind;
            public OmniWorkBlockReason blockReason;
            public string proxyName;
            public string mapLabel;
            public JobDef jobDef;
            public WorkGiverDef workGiver;
            public string jobLabel;
            public string targetSummary;
            public string giverTypeName;
            public string thinkTreeName;
        }

        private static readonly Entry[] entries = new Entry[Capacity];
        private static readonly Dictionary<int, int> openSlots = new Dictionary<int, int>();
        private static readonly Assembly VanillaAssembly = typeof(ThinkNode).Assembly;

        private static int nextSlot;
        private static int seq;
        private static int version;

        /// <summary>日志版本号；每次写入/清空递增，供 UI 判断是否需要重建快照。</summary>
        internal static int Version => version;

        /// <summary>记录一次任务启动。原版空闲名单内的 Wait/Goto 等不记录，避免刷屏。</summary>
        internal static void RecordStarted(Pawn pawn, Job job)
        {
            if (pawn == null || pawn.Destroyed || job?.def == null) return;
            if (MapComponent_OmniWorkstation.IsIdleJob(job)) return;
            OmniWorkEntryKind kind = job.workGiverDef != null
                ? OmniWorkEntryKind.Work
                : OmniWorkEntryKind.NonWork;
            WriteEntry(pawn, job, kind, OmniWorkBlockReason.None);
        }

        /// <summary>记录一次被本项目取消的任务。</summary>
        internal static void RecordBlocked(Pawn pawn, Job job, OmniWorkBlockReason reason)
        {
            if (pawn == null || pawn.Destroyed || job?.def == null) return;
            WriteEntry(pawn, job, OmniWorkEntryKind.Blocked, reason);
        }

        /// <summary>回填最近一条未结束记录的结束条件与持续时间。</summary>
        internal static void RecordEnded(Pawn pawn, Job job, JobCondition condition)
        {
            if (pawn == null || pawn.Destroyed || job?.def == null) return;
            if (MapComponent_OmniWorkstation.IsIdleJob(job)) return;
            if (!openSlots.TryGetValue(pawn.thingIDNumber, out int slot)) return;

            Entry entry = entries[slot];
            if (entry == null || entry.ended || entry.jobDef != job.def) return;

            entry.ended = true;
            entry.endTick = CurrentTick;
            entry.endCondition = condition;
            openSlots.Remove(pawn.thingIDNumber);
            version++;
        }

        /// <summary>
        /// 判定是否应当拒绝当前任务：开关开启、非玩家强制、非 WorkGiver、
        /// 不在原版空闲名单、非娱乐，且来源是第三方 ThinkNode。
        /// </summary>
        internal static bool ShouldRejectNonWork(Pawn pawn, Job job)
        {
            OmniCrafterSettings settings = OmniCrafterMod.Settings;
            if (settings == null || !settings.rejectNonWorkProxyJobs) return false;
            if (pawn == null || job?.def == null) return false;

            // 玩家在代理身上手动指定的任务永远尊重。
            if (job.playerForced) return false;
            if (job.workGiverDef != null) return false;
            if (MapComponent_OmniWorkstation.IsIdleJob(job)) return false;
            if (job.def.joyKind != null) return false;

            // 只拦第三方 ThinkNode：原版节点（Wander 等）保持原样，避免误伤。
            ThinkNode giver = job.jobGiver;
            if (giver == null) return false;
            if (giver.GetType().Assembly == VanillaAssembly) return false;
            return true;
        }

        /// <summary>把环形缓冲按时间从旧到新复制到快照列表。</summary>
        internal static void Snapshot(List<OmniWorkSnapshot> into)
        {
            if (into == null) return;
            into.Clear();
            for (int i = 0; i < Capacity; i++)
            {
                int slot = (nextSlot + i) % Capacity;
                Entry entry = entries[slot];
                if (entry == null || entry.seq <= 0) continue;

                OmniWorkSnapshot row = new OmniWorkSnapshot
                {
                    seq = entry.seq,
                    startTick = entry.startTick,
                    endTick = entry.endTick,
                    ended = entry.ended,
                    endCondition = entry.endCondition,
                    kind = entry.kind,
                    blockReason = entry.blockReason,
                    proxyId = entry.proxyId,
                    proxyName = entry.proxyName,
                    mapLabel = entry.mapLabel,
                    jobDefName = entry.jobDef?.defName,
                    jobLabel = entry.jobLabel,
                    workGiverDefName = entry.workGiver?.defName,
                    targetSummary = entry.targetSummary,
                    giverTypeName = entry.giverTypeName,
                    thinkTreeName = entry.thinkTreeName
                };
                into.Add(row);
            }
        }

        /// <summary>清空日志。新游戏/读档时由静态缓存清理门面调用。</summary>
        internal static void ClearAll()
        {
            for (int i = 0; i < entries.Length; i++)
            {
                Entry entry = entries[i];
                if (entry == null) continue;
                entry.seq = 0;
                entry.ended = true;
                entry.proxyId = 0;
            }
            openSlots.Clear();
            nextSlot = 0;
            version++;
        }

        private static void WriteEntry(Pawn pawn, Job job, OmniWorkEntryKind kind,
            OmniWorkBlockReason reason)
        {
            // 同一代理上一次任务若没有走 EndCurrentJob（第三方直接换 Job 等），
            // 先把它标成被打断，避免日志里留下永远“进行中”的幽灵行。
            if (openSlots.TryGetValue(pawn.thingIDNumber, out int previousSlot))
            {
                Entry previous = entries[previousSlot];
                if (previous != null && !previous.ended)
                {
                    previous.ended = true;
                    previous.endTick = CurrentTick;
                    previous.endCondition = JobCondition.InterruptForced;
                }
                openSlots.Remove(pawn.thingIDNumber);
            }

            int slot = nextSlot;
            nextSlot = (nextSlot + 1) % Capacity;

            Entry entry = entries[slot];
            if (entry == null)
            {
                entry = new Entry();
                entries[slot] = entry;
            }
            else if (!entry.ended && entry.proxyId != 0 &&
                     openSlots.TryGetValue(entry.proxyId, out int oldSlot) && oldSlot == slot)
            {
                // 该槽位被覆盖时，若旧条目仍是某个代理的"未结束"记录，先解除索引，避免错配。
                openSlots.Remove(entry.proxyId);
            }

            entry.seq = ++seq;
            entry.proxyId = pawn.thingIDNumber;
            entry.startTick = CurrentTick;
            entry.endTick = -1;
            entry.ended = false;
            entry.endCondition = JobCondition.None;
            entry.kind = kind;
            entry.blockReason = reason;
            entry.proxyName = SafeLabel(pawn);
            entry.mapLabel = MapLabel(pawn);
            entry.jobDef = job.def;
            entry.workGiver = job.workGiverDef;
            entry.jobLabel = JobLabel(job);
            entry.targetSummary = BuildTargetSummary(job);
            entry.giverTypeName = job.jobGiver?.GetType().Name;
            entry.thinkTreeName = job.jobGiverThinkTree?.defName;

            openSlots[pawn.thingIDNumber] = slot;
            version++;
        }

        private static int CurrentTick => Find.TickManager?.TicksGame ?? 0;

        private static string SafeLabel(Pawn pawn)
        {
            string label = pawn.LabelShort;
            return label.NullOrEmpty() ? pawn.thingIDNumber.ToString() : label;
        }

        private static string MapLabel(Pawn pawn)
        {
            Map map = pawn.MapHeld ?? pawn.Map;
            string label = map?.Parent?.LabelShort;
            return label.NullOrEmpty() ? "?" : label;
        }

        private static string JobLabel(Job job)
        {
            string label = job.def?.label;
            return label.NullOrEmpty() ? job.def?.defName : label;
        }

        private static string BuildTargetSummary(Job job)
        {
            string a = DescribeTarget(job.targetA);
            string b = DescribeTarget(job.targetB);
            string c = DescribeTarget(job.targetC);

            string result = a;
            if (!b.NullOrEmpty())
                result = result.NullOrEmpty() ? b : result + " · " + b;
            if (!c.NullOrEmpty())
                result = result.NullOrEmpty() ? c : result + " · " + c;
            if (result.NullOrEmpty()) return null;

            return result.Length > TargetSummaryMaxLength
                ? result.Substring(0, TargetSummaryMaxLength - 3) + "..."
                : result;
        }

        private static string DescribeTarget(LocalTargetInfo target)
        {
            if (!target.IsValid) return null;

            Thing thing = target.Thing;
            if (thing != null)
            {
                if (thing.Destroyed) return null;
                string label = thing.LabelShort;
                return label.NullOrEmpty() ? thing.def?.defName : label;
            }

            return target.Cell.IsValid ? target.Cell.ToString() : null;
        }
    }
}
