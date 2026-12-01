using System.Collections.Generic;
using System.Text;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace FullyAutomaticOmniCrafter
{
    /// <summary>
    /// 工作代理任务日志窗口：显示代理每接到的一条任务，用于快速定位异常循环派发。
    ///
    /// 只读观察，不改变任何调度行为；所有数据来自 OmniWorkJournal 的运行期环形缓冲。
    /// 快照每 30 帧重建一次，列表按视口虚拟化绘制。
    /// </summary>
    public sealed class Window_OmniWorkJournal : Window
    {
        private const float MinWidth = 420f;
        private const float MinHeight = 260f;
        private const float DefaultWidth = 760f;
        private const float DefaultHeight = 440f;
        private const float RowHeight = 26f;
        private const int RefreshFrameInterval = 30;
        private const int LoopWindowTicks = 1800;
        private const int LoopThreshold = 3;
        private const int RecentStatsTicks = 3600;
        private const int FastFailTicks = 5;

        private readonly List<OmniWorkSnapshot> rows = new List<OmniWorkSnapshot>();
        private readonly Dictionary<string, int> loopCounts = new Dictionary<string, int>();

        private Vector2 scrollPosition;
        private int lastRefreshFrame = -RefreshFrameInterval;
        private Rect lastSavedRect;
        private bool rectDirty;
        private bool autoScroll = true;
        private bool onlyAbnormal;

        private int statWork;
        private int statNonWork;
        private int statFailed;
        private int statLoopGroups;
        private int statOpen;
        private int abnormalCount;

        public override Vector2 InitialSize
        {
            get
            {
                OmniCrafterSettings settings = OmniCrafterMod.Settings;
                float width = settings != null && settings.omniWorkJournalWidth > 0f
                    ? settings.omniWorkJournalWidth
                    : DefaultWidth;
                float height = settings != null && settings.omniWorkJournalHeight > 0f
                    ? settings.omniWorkJournalHeight
                    : DefaultHeight;
                return new Vector2(width, height);
            }
        }

        public Window_OmniWorkJournal()
        {
            layer = WindowLayer.GameUI;
            forcePause = false;
            absorbInputAroundWindow = false;
            closeOnAccept = false;
            closeOnCancel = true;
            closeOnClickedOutside = false;
            preventCameraMotion = false;
            doCloseButton = true;
            doCloseX = true;
            draggable = true;
            resizeable = true;
            onlyOneOfTypeAllowed = true;
        }

        protected override void SetInitialSizeAndPosition()
        {
            OmniCrafterSettings settings = OmniCrafterMod.Settings;
            float width = settings != null && settings.omniWorkJournalWidth > 0f
                ? settings.omniWorkJournalWidth
                : DefaultWidth;
            float height = settings != null && settings.omniWorkJournalHeight > 0f
                ? settings.omniWorkJournalHeight
                : DefaultHeight;
            float x = settings != null && settings.omniWorkJournalX >= 0f
                ? settings.omniWorkJournalX
                : (UI.screenWidth - width) * 0.5f;
            float y = settings != null && settings.omniWorkJournalY >= 0f
                ? settings.omniWorkJournalY
                : UI.screenHeight * 0.22f;

            windowRect = ClampRect(new Rect(x, y, width, height));
            lastSavedRect = windowRect;
        }

        public override void WindowOnGUI()
        {
            base.WindowOnGUI();

            Rect clamped = ClampRect(windowRect);
            if (clamped != windowRect)
                windowRect = clamped;

            if (windowRect != lastSavedRect)
                rectDirty = true;

            // 拖动/缩放结束后再写配置，避免每帧写盘。
            if (rectDirty && !Input.GetMouseButton(0))
                PersistRect();
        }

        public override void PostClose()
        {
            if (rectDirty)
                PersistRect();
            base.PostClose();
        }

        public override void DoWindowContents(Rect inRect)
        {
            RefreshRows();
            int now = Find.TickManager?.TicksGame ?? 0;

            Text.Font = GameFont.Small;
            float y = 0f;
            Widgets.Label(new Rect(0f, y, inRect.width, 24f),
                "OmniWorkstation_JournalTitle".Translate());
            y += 30f;

            float bx = 0f;
            if (Widgets.ButtonText(new Rect(bx, y, 96f, 26f),
                    "OmniWorkstation_JournalClear".Translate()))
            {
                OmniWorkJournal.ClearAll();
                rows.Clear();
                abnormalCount = 0;
                lastRefreshFrame = -RefreshFrameInterval;
            }
            bx += 102f;

            if (Widgets.ButtonText(new Rect(bx, y, 132f, 26f),
                    (autoScroll ? "[x] " : "[ ] ") +
                    "OmniWorkstation_JournalAutoScroll".Translate()))
                autoScroll = !autoScroll;
            bx += 138f;

            if (Widgets.ButtonText(new Rect(bx, y, 136f, 26f),
                    (onlyAbnormal ? "[x] " : "[ ] ") +
                    "OmniWorkstation_JournalOnlyAbnormal".Translate()))
                onlyAbnormal = !onlyAbnormal;
            bx += 142f;

            if (Widgets.ButtonText(new Rect(bx, y, 96f, 26f),
                    "OmniWorkstation_JournalExport".Translate()))
                ExportToLog();

            y += 32f;
            Widgets.Label(new Rect(0f, y, inRect.width, 20f),
                "OmniWorkstation_JournalStats".Translate(
                    statWork, statNonWork, statFailed, statLoopGroups, statOpen));
            y += 26f;

            float listHeight = Mathf.Max(40f, inRect.height - y - (doCloseButton ? 40f : 4f));
            Rect outRect = new Rect(0f, y, inRect.width, listHeight);
            int visibleCount = onlyAbnormal ? abnormalCount : rows.Count;
            float contentHeight = Mathf.Max(outRect.height, visibleCount * RowHeight + 2f);
            Rect viewRect = new Rect(0f, 0f, outRect.width - 16f, contentHeight);

            if (autoScroll && Event.current.type == EventType.Repaint &&
                contentHeight > outRect.height)
                scrollPosition.y = contentHeight - outRect.height;

            Widgets.BeginScrollView(outRect, ref scrollPosition, viewRect);
            float viewTop = scrollPosition.y - RowHeight * 2f;
            float viewBottom = scrollPosition.y + outRect.height + RowHeight * 2f;
            float ry = 0f;
            for (int i = 0; i < rows.Count; i++)
            {
                OmniWorkSnapshot row = rows[i];
                if (onlyAbnormal && !row.abnormal) continue;
                if (ry + RowHeight < viewTop)
                {
                    ry += RowHeight;
                    continue;
                }
                if (ry > viewBottom) break;

                DrawRow(new Rect(0f, ry, viewRect.width, RowHeight), row, i, now);
                ry += RowHeight;
            }
            Widgets.EndScrollView();
        }

        private static void DrawRow(Rect rect, OmniWorkSnapshot row, int index, int now)
        {
            if ((index & 1) == 1)
                Widgets.DrawLightHighlight(rect);

            GUI.color = ColorFor(row);
            Widgets.LabelEllipses(rect, BuildLine(row, now));
            GUI.color = Color.white;
        }

        private static string BuildLine(OmniWorkSnapshot row, int now)
        {
            StringBuilder builder = new StringBuilder(160);
            builder.Append(FormatGameTime(row.startTick)).Append("  ");
            builder.Append(row.proxyName ?? "").Append("  [").Append(KindLabel(row)).Append("]  ");

            string source = SourceLabel(row);
            if (!source.NullOrEmpty())
                builder.Append(source).Append("  ·  ");

            string job = row.jobLabel ?? row.jobDefName;
            if (!job.NullOrEmpty())
                builder.Append(job);

            if (!row.targetSummary.NullOrEmpty())
                builder.Append("  ·  ").Append(row.targetSummary);

            builder.Append("  ·  ").Append(EndLabel(row, now));
            return builder.ToString();
        }

        private static Color ColorFor(OmniWorkSnapshot row)
        {
            if (row.loop) return new Color(1f, 0.4f, 0.4f);
            if (row.kind == OmniWorkEntryKind.Blocked) return new Color(0.7f, 0.7f, 0.7f);
            if (row.fastFail || (row.ended && row.endCondition != JobCondition.Succeeded))
                return new Color(1f, 0.85f, 0.4f);
            if (row.kind == OmniWorkEntryKind.NonWork) return new Color(0.8f, 0.65f, 1f);
            return Color.white;
        }

        private static string KindLabel(OmniWorkSnapshot row)
        {
            switch (row.kind)
            {
                case OmniWorkEntryKind.Work:
                    return "OmniWorkstation_JournalKindWork".Translate();
                case OmniWorkEntryKind.NonWork:
                    return "OmniWorkstation_JournalKindNonWork".Translate();
                default:
                    string reason;
                    switch (row.blockReason)
                    {
                        case OmniWorkBlockReason.Gear:
                            reason = "OmniWorkstation_JournalBlockedGear".Translate();
                            break;
                        case OmniWorkBlockReason.Entry:
                            reason = "OmniWorkstation_JournalBlockedEntry".Translate();
                            break;
                        case OmniWorkBlockReason.NonWork:
                            reason = "OmniWorkstation_JournalBlockedNonWork".Translate();
                            break;
                        default:
                            reason = "";
                            break;
                    }
                    return reason.NullOrEmpty()
                        ? "OmniWorkstation_JournalKindBlocked".Translate()
                        : "OmniWorkstation_JournalKindBlocked".Translate() + "(" + reason + ")";
            }
        }

        private static string SourceLabel(OmniWorkSnapshot row)
        {
            if (row.kind == OmniWorkEntryKind.Work)
                return row.workGiverDefName ?? "";

            string giver = row.giverTypeName ?? "";
            if (!row.thinkTreeName.NullOrEmpty())
                giver = giver.NullOrEmpty()
                    ? row.thinkTreeName
                    : giver + " @ " + row.thinkTreeName;
            return giver;
        }

        private static string EndLabel(OmniWorkSnapshot row, int now)
        {
            if (!row.ended)
            {
                return "OmniWorkstation_JournalEndRunning".Translate(
                    Mathf.Max(0, now - row.startTick));
            }
            return row.endCondition + " (" + (row.endTick - row.startTick) + ")";
        }

        private static string FormatGameTime(int tick)
        {
            int day = tick / GenDate.TicksPerDay + 1;
            int dayTick = tick % GenDate.TicksPerDay;
            int hour = dayTick * 24 / GenDate.TicksPerDay;
            int minute = dayTick * 24 * 60 / GenDate.TicksPerDay % 60;
            return "D" + day + " " + hour.ToString("00") + ":" + minute.ToString("00");
        }

        private void RefreshRows()
        {
            int frame = Time.frameCount;
            if (frame - lastRefreshFrame < RefreshFrameInterval) return;
            lastRefreshFrame = frame;

            OmniWorkJournal.Snapshot(rows);

            int now = Find.TickManager?.TicksGame ?? 0;
            loopCounts.Clear();
            statWork = 0;
            statNonWork = 0;
            statFailed = 0;
            statOpen = 0;

            for (int i = 0; i < rows.Count; i++)
            {
                OmniWorkSnapshot row = rows[i];
                if (!row.ended) statOpen++;

                if (row.startTick >= now - RecentStatsTicks)
                {
                    if (row.kind == OmniWorkEntryKind.Work) statWork++;
                    else statNonWork++;
                    if (row.ended && row.endCondition != JobCondition.Succeeded) statFailed++;
                }

                if (row.startTick >= now - LoopWindowTicks)
                {
                    string key = LoopKey(row);
                    loopCounts.TryGetValue(key, out int count);
                    loopCounts[key] = count + 1;
                }
            }

            statLoopGroups = 0;
            foreach (int count in loopCounts.Values)
            {
                if (count >= LoopThreshold)
                    statLoopGroups++;
            }

            abnormalCount = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                OmniWorkSnapshot row = rows[i];
                bool inLoopWindow = row.startTick >= now - LoopWindowTicks;
                bool loop = false;
                if (inLoopWindow)
                {
                    loopCounts.TryGetValue(LoopKey(row), out int count);
                    loop = count >= LoopThreshold;
                }

                bool fastFail = row.ended && row.endCondition != JobCondition.Succeeded &&
                                row.endTick - row.startTick < FastFailTicks;
                bool abnormal = loop || fastFail || row.kind != OmniWorkEntryKind.Work ||
                                (row.ended && row.endCondition != JobCondition.Succeeded);

                row.loop = loop;
                row.fastFail = fastFail;
                row.abnormal = abnormal;
                rows[i] = row;

                if (abnormal) abnormalCount++;
            }
        }

        private static string LoopKey(OmniWorkSnapshot row)
        {
            return row.proxyId + "|" + row.jobDefName + "|" + row.targetSummary;
        }

        private void ExportToLog()
        {
            int now = Find.TickManager?.TicksGame ?? 0;
            StringBuilder builder = new StringBuilder();
            builder.AppendLine("[OmniWorkJournal] " + now + " tick, " + rows.Count + " entries");
            for (int i = 0; i < rows.Count; i++)
            {
                OmniWorkSnapshot row = rows[i];
                builder.Append(FormatGameTime(row.startTick)).Append(" | ")
                    .Append(row.proxyName ?? "").Append(" | ")
                    .Append(row.kind).Append(" | ")
                    .Append(SourceLabel(row)).Append(" | ")
                    .Append(row.jobLabel ?? row.jobDefName ?? "").Append(" | ")
                    .Append(row.targetSummary ?? "").Append(" | ")
                    .Append(row.ended ? row.endCondition.ToString() : "running")
                    .Append(" (").Append(row.ended ? row.endTick - row.startTick : now - row.startTick)
                    .Append(" ticks)");
                if (row.loop) builder.Append(" [loop]");
                builder.AppendLine();
            }
            Log.Message(builder.ToString());
            Messages.Message("OmniWorkstation_JournalExported".Translate(),
                MessageTypeDefOf.NeutralEvent, false);
        }

        private void PersistRect()
        {
            OmniCrafterSettings settings = OmniCrafterMod.Settings;
            if (settings == null) return;

            Rect clamped = ClampRect(windowRect);
            windowRect = clamped;
            settings.omniWorkJournalX = clamped.x;
            settings.omniWorkJournalY = clamped.y;
            settings.omniWorkJournalWidth = clamped.width;
            settings.omniWorkJournalHeight = clamped.height;
            lastSavedRect = clamped;
            rectDirty = false;

            if (OmniCrafterMod.Instance != null)
                OmniCrafterMod.Instance.WriteSettings();
        }

        private static Rect ClampRect(Rect rect)
        {
            rect.width = Mathf.Clamp(rect.width, MinWidth,
                Mathf.Max(MinWidth, UI.screenWidth - 4f));
            rect.height = Mathf.Clamp(rect.height, MinHeight,
                Mathf.Max(MinHeight, UI.screenHeight - 4f));
            rect.x = Mathf.Clamp(rect.x, 2f, Mathf.Max(2f, UI.screenWidth - rect.width - 2f));
            rect.y = Mathf.Clamp(rect.y, 2f, Mathf.Max(2f, UI.screenHeight - rect.height - 2f));
            return rect;
        }
    }
}
