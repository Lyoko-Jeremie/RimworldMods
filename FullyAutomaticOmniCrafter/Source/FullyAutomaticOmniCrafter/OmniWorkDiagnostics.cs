using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace FullyAutomaticOmniCrafter
{
    /// <summary>诊断行的目标类型：具体物体（scanThings）或地图格（scanCells）。</summary>
    public enum OmniWorkDiagnosticsRowKind : byte
    {
        Thing,
        Cell
    }

    /// <summary>
    /// 一条“当前地图上存在的工作”。由诊断探针调用原版 WorkGiver 的 ShouldSkip / Potential* /
    /// HasJobOn* 得到，不经过工作代理的筛选、工作范围与可达性判断，因此能覆盖代理当前不会去做的工作。
    /// </summary>
    public sealed class OmniWorkDiagnosticsRow
    {
        public WorkGiverDef GiverDef;
        public WorkTypeDef WorkType;
        public IntVec3 Cell;
        public Thing TargetThing;
        public OmniWorkDiagnosticsRowKind Kind;

        /// <summary>工作站工作范围之外（不拦截，仅标记）。</summary>
        public bool OutOfRange;

        /// <summary>工作站的工作类型筛选已关闭该工作类型（不拦截，仅标记）。</summary>
        public bool FilterDisabled;

        /// <summary>地图上没有任何已开启的工作站覆盖此格。</summary>
        public bool NoCoverage;

        /// <summary>目标已被其它单位预约。</summary>
        public bool Reserved;

        /// <summary>探针无法抵达；null 表示尚未计算（点击该行时才计算）。</summary>
        public bool? Unreachable;

        /// <summary>缓存的显示文本，扫描完成时构建一次。</summary>
        public string DisplayLabel;

        public string TargetLabel
        {
            get
            {
                if (Kind == OmniWorkDiagnosticsRowKind.Cell || TargetThing == null)
                    return "(" + Cell.x + ", " + Cell.z + ")";
                return TargetThing.LabelShortCap;
            }
        }
    }

    /// <summary>
    /// 工作诊断会话：由 Window_OmniWorkDiagnostics 打开时创建，关闭时销毁。
    /// 持有一个不进入代理池注册表的诊断探针，用它逐帧调用原版 WorkGiver 扫描当前地图的全部工作，
    /// 并把结果交给面板与地图覆盖层。整个类只在地图组件的主线程 tick / GUI 中运行。
    /// </summary>
    public sealed class OmniWorkDiagnostics : IDisposable
    {
        /// <summary>每 tick 扫描预算（毫秒）。单帧只做 1ms，避免大图扫全图时掉帧。</summary>
        private const int BudgetMs = 1;

        /// <summary>扫描超时：单轮扫描超过该 tick 数仍未完成则强制收尾，避免异常 WorkGiver 卡死会话。</summary>
        private const int ScanTimeoutTicks = 600;

        /// <summary>可选自动重扫间隔（tick）：1s / 3s / 5s / 10s。</summary>
        public static readonly int[] RescanIntervalOptions = { 60, 180, 300, 600 };

        /// <summary>当前自动重扫间隔（tick），由面板切换，默认 10 秒。</summary>
        public int RescanIntervalTicks { get; private set; } = 600;

        private static List<WorkGiverDef> cachedGivers;
        private static readonly Comparison<WorkGiverDef> GiverComparison = CompareGiver;

        private readonly MapComponent_OmniWorkstation component;
        private readonly Building_OmniWorkstation station;
        private readonly Map map;

        // 当前显示结果与扫描中的缓冲。扫描期间继续显示旧结果，完成后一次性替换，避免列表闪烁。
        private List<OmniWorkDiagnosticsRow> rows = new List<OmniWorkDiagnosticsRow>();
        private List<OmniWorkDiagnosticsRow> scanRows = new List<OmniWorkDiagnosticsRow>();
        private HashSet<int> workCellIndices = new HashSet<int>();
        private HashSet<int> scanCellIndices = new HashSet<int>();

        private int giverIndex;
        private bool giverActive;
        private WorkGiver_Scanner currentScanner;
        private IEnumerator<Thing> thingCursor;
        private IEnumerator<IntVec3> cellCursor;

        private bool scanning;
        private bool active;
        private bool overlayDirty;
        private int scanStartedTick;
        private int lastScanTick = -1;
        private int nextAutoScanTick;
        private int scanElapsedMs;
        private int lastScanMilliseconds;
        private int probeRetryTick;
        private bool rowsTruncated;

        private static readonly HashSet<Pawn> RuntimeProbes = new HashSet<Pawn>();

        /// <summary>运行中的诊断探针：不占池、不注册 registry，但必须豁免“未登记即销毁”。</summary>
        public static void RegisterRuntimeProbe(Pawn pawn)
        {
            if (pawn != null) RuntimeProbes.Add(pawn);
        }

        public static void UnregisterRuntimeProbe(Pawn pawn)
        {
            if (pawn != null) RuntimeProbes.Remove(pawn);
        }

        public static bool IsRuntimeProbe(Pawn pawn)
        {
            return pawn != null && !pawn.Destroyed && RuntimeProbes.Contains(pawn);
        }

        public static void ClearRuntimeProbes()
        {
            RuntimeProbes.Clear();
        }

        private Pawn probe;

        public IntVec3 SelectedCell = IntVec3.Invalid;
        public bool OverlayEnabled = true;

        public OmniWorkDiagnostics(MapComponent_OmniWorkstation component, Building_OmniWorkstation station)
        {
            this.component = component;
            this.station = station;
            this.map = component != null ? component.map : null;
        }

        public Map Map => map;
        public Building_OmniWorkstation Station => station;
        public List<OmniWorkDiagnosticsRow> Rows => rows;
        public bool Scanning => scanning;
        public bool Ready => lastScanTick >= 0;
        public int RemainingTicks => scanning ? -1 : Mathf.Max(0, nextAutoScanTick - CurrentTick());

        /// <summary>切换自动重扫间隔；切换后从当前 tick 重新计时。</summary>
        public void SetRescanInterval(int ticks)
        {
            RescanIntervalTicks = ticks < 60 ? 60 : ticks;
            nextAutoScanTick = CurrentTick() + RescanIntervalTicks;
        }
        public int LastScanMilliseconds => lastScanMilliseconds;
        public bool RowsTruncated => rowsTruncated;

        private int CurrentTick()
        {
            TickManager manager = Find.TickManager;
            return manager != null ? manager.TicksGame : 0;
        }

        /// <summary>工作站失效（被拆除、切图、地图卸载）后诊断会话必须一起结束。</summary>
        public bool IsStationValid()
        {
            return station != null && !station.Destroyed && station.Spawned && station.Map == map
                && map != null && component != null && component.map == map;
        }

        /// <summary>开始一轮扫描。旧结果保留到本轮完成。</summary>
        public void BeginScan()
        {
            if (!IsStationValid())
            {
                Stop();
                return;
            }

            scanRows.Clear();
            scanCellIndices.Clear();
            giverIndex = 0;
            giverActive = false;
            currentScanner = null;
            thingCursor = null;
            cellCursor = null;
            scanning = true;
            active = true;
            scanStartedTick = CurrentTick();
            scanElapsedMs = 0;
            rowsTruncated = false;
            // 探针的生成必须留到 tick 阶段：BeginScan 由窗口/Gizmo 在 OnGUI 阶段触发，
            // 而 Spawn Pawn 会改动地图集合，不能在 GUI 回调里做。
        }

        /// <summary>由地图组件每 tick 调用。</summary>
        public void Tick()
        {
            if (!active)
            {
                // 窗口关闭后探针在这里销毁：Stop 可能发生在 GUI 阶段，不能当场 Destroy。
                if (probe != null) DestroyProbe();
                return;
            }
            if (!IsStationValid())
            {
                Stop();
                return;
            }

            if (probe == null || probe.Destroyed || probe.Dead || probe.Downed
                || probe.Map != map || !probe.Spawned)
                EnsureProbe();

            int now = CurrentTick();
            if (scanning)
            {
                ScanStep(now);
                return;
            }

            if (now >= nextAutoScanTick) BeginScan();
        }

        private void EnsureProbe()
        {
            if (probe != null && !probe.Destroyed && !probe.Dead && !probe.Downed
                && probe.Spawned && probe.Map == map)
                return;

            int now = CurrentTick();
            if (now < probeRetryTick) return;
            probeRetryTick = now + 60;

            if (probe != null && !probe.Destroyed) DestroyProbe();
            probe = component != null ? component.CreateDiagnosticsProbe(station) : null;
        }

        private void ScanStep(int now)
        {
            // 探针可能因生成失败暂时缺席：保留“扫描中”，下一 tick 继续尝试；
            // 超过 10 秒仍未成功则结束本轮空扫描，避免面板永远停在“扫描中”。
            if (probe == null)
            {
                if (now - scanStartedTick > ScanTimeoutTicks) CompleteScan(now);
                return;
            }

            Stopwatch watch = Stopwatch.StartNew();
            while (watch.Elapsed.TotalMilliseconds < BudgetMs)
            {
                if (giverActive)
                {
                    if (thingCursor != null)
                    {
                        bool hasNext;
                        Thing thing = null;
                        try
                        {
                            hasNext = thingCursor.MoveNext();
                            if (hasNext) thing = thingCursor.Current;
                        }
                        catch (Exception error)
                        {
                            Log.ErrorOnce("[OmniWorkDiagnostics] WorkGiver thing enumeration failed: " + error, 197403301);
                            hasNext = false;
                        }
                        if (hasNext)
                        {
                            ConsiderThing(thing);
                            continue;
                        }
                        thingCursor = null;
                    }

                    if (cellCursor != null)
                    {
                        bool hasNext;
                        IntVec3 cell = IntVec3.Invalid;
                        try
                        {
                            hasNext = cellCursor.MoveNext();
                            if (hasNext) cell = cellCursor.Current;
                        }
                        catch (Exception error)
                        {
                            Log.ErrorOnce("[OmniWorkDiagnostics] WorkGiver cell enumeration failed: " + error, 197403302);
                            hasNext = false;
                        }
                        if (hasNext)
                        {
                            ConsiderCell(cell);
                            continue;
                        }
                        cellCursor = null;
                    }

                    giverActive = false;
                    currentScanner = null;
                    continue;
                }

                List<WorkGiverDef> givers = AllGivers();
                if (giverIndex >= givers.Count)
                {
                    CompleteScan(now);
                    return;
                }

                BeginGiver(givers[giverIndex]);
                giverIndex++;
            }

            scanElapsedMs += Mathf.Max(1, Mathf.RoundToInt((float)watch.Elapsed.TotalMilliseconds));
        }

        private void BeginGiver(WorkGiverDef def)
        {
            if (def == null || def.scanThings == false && def.scanCells == false) return;

            WorkGiver_Scanner scanner;
            try
            {
                scanner = def.Worker as WorkGiver_Scanner;
            }
            catch (Exception error)
            {
                Log.ErrorOnce("[OmniWorkDiagnostics] Failed to create WorkGiver " + def.defName + ": " + error, 197403303);
                return;
            }
            if (scanner == null) return;

            if (probe == null) return;

            try
            {
                if (scanner.ShouldSkip(probe)) return;
            }
            catch (Exception error)
            {
                Log.ErrorOnce("[OmniWorkDiagnostics] ShouldSkip failed for " + def.defName + ": " + error, 197403304);
                return;
            }

            bool hasWork = false;

            if (def.scanThings)
            {
                List<Thing> things = null;
                try
                {
                    IEnumerable<Thing> source = scanner.PotentialWorkThingsGlobal(probe);
                    if (source == null)
                    {
                        ThingRequest request = scanner.PotentialWorkThingRequest;
                        // 原版 JobGiver_Work 在 scanThings 时会直接向 lister 查询；未定义请求会抛异常，
                        // 这里跳过，避免把 mod 的不规范 WorkGiver 变成诊断报错。
                        if (!request.IsUndefined) source = map.listerThings.ThingsMatching(request);
                    }
                    // 第三方 PotentialWorkThingsGlobal 常是惰性迭代器（yield return）。必须在同一 tick
                    // 内实体化：跨 tick 继续 MoveNext 会撞上主线程在 tick 之间对集合的修改，抛
                    // "Collection was modified; enumeration operation may not execute"。
                    if (source != null) things = new List<Thing>(source);
                }
                catch (Exception error)
                {
                    Log.ErrorOnce("[OmniWorkDiagnostics] PotentialWorkThingsGlobal failed for " + def.defName + ": " + error, 197403305);
                }

                if (things != null && things.Count > 0)
                {
                    thingCursor = things.GetEnumerator();
                    hasWork = true;
                }
            }

            if (def.scanCells && !hasWork)
            {
                List<IntVec3> cells = null;
                try
                {
                    IEnumerable<IntVec3> source = scanner.PotentialWorkCellsGlobal(probe);
                    // 同上：惰性迭代器必须在同一 tick 内枚举完，不能跨 tick 持有枚举器。
                    if (source != null) cells = new List<IntVec3>(source);
                }
                catch (Exception error)
                {
                    Log.ErrorOnce("[OmniWorkDiagnostics] PotentialWorkCellsGlobal failed for " + def.defName + ": " + error, 197403306);
                }

                if (cells != null && cells.Count > 0)
                {
                    cellCursor = cells.GetEnumerator();
                    hasWork = true;
                }
            }

            if (hasWork)
            {
                giverActive = true;
                currentScanner = scanner;
            }
        }

        private void ConsiderThing(Thing thing)
        {
            if (thing == null || thing.Destroyed || !thing.Spawned || currentScanner == null) return;
            if (!thing.PositionHeld.InBounds(map)) return;

            bool hasJob;
            try
            {
                hasJob = currentScanner.HasJobOnThing(probe, thing, false);
            }
            catch (Exception error)
            {
                Log.ErrorOnce("[OmniWorkDiagnostics] HasJobOnThing failed for " + currentScanner.def.defName + ": " + error, 197403307);
                return;
            }
            if (!hasJob) return;

            AddRow(new OmniWorkDiagnosticsRow
            {
                GiverDef = currentScanner.def,
                WorkType = currentScanner.def.workType,
                Cell = thing.PositionHeld,
                TargetThing = thing,
                Kind = OmniWorkDiagnosticsRowKind.Thing
            });
        }

        private void ConsiderCell(IntVec3 cell)
        {
            if (currentScanner == null || !cell.InBounds(map)) return;

            bool hasJob;
            try
            {
                hasJob = currentScanner.HasJobOnCell(probe, cell, false);
            }
            catch (Exception error)
            {
                Log.ErrorOnce("[OmniWorkDiagnostics] HasJobOnCell failed for " + currentScanner.def.defName + ": " + error, 197403307);
                return;
            }
            if (!hasJob) return;

            AddRow(new OmniWorkDiagnosticsRow
            {
                GiverDef = currentScanner.def,
                WorkType = currentScanner.def.workType,
                Cell = cell,
                TargetThing = null,
                Kind = OmniWorkDiagnosticsRowKind.Cell
            });
        }

        private void AddRow(OmniWorkDiagnosticsRow row)
        {
            if (scanRows.Count >= 20000)
            {
                rowsTruncated = true;
                return;
            }
            scanRows.Add(row);
            if (row.Cell.InBounds(map)) scanCellIndices.Add(map.cellIndices.CellToIndex(row.Cell));
        }

        private void CompleteScan(int now)
        {
            scanning = false;
            lastScanTick = now;
            lastScanMilliseconds = scanElapsedMs;

            // 逐行补上下文标记并构建显示文本；一次性完成，之后面板只读缓存。
            for (int i = 0; i < scanRows.Count; i++)
            {
                OmniWorkDiagnosticsRow row = scanRows[i];
                if (!row.Cell.InBounds(map)) continue;
                row.OutOfRange = !station.Covers(row.Cell);
                row.FilterDisabled = row.WorkType != null
                    ? !station.AllowsWorkType(row.WorkType)
                    : !station.AllowsWorkType(null);
                row.NoCoverage = !component.HasOperationalStationCovering(row.Cell);
                if (probe != null)
                {
                    row.Reserved = row.Kind == OmniWorkDiagnosticsRowKind.Thing
                        ? row.TargetThing != null && row.TargetThing.Spawned && map.reservationManager.IsReserved(row.TargetThing)
                        : map.reservationManager.FirstRespectedReserver(row.Cell, probe) != null;
                }
                row.DisplayLabel = BuildDisplayLabel(row);
            }

            List<OmniWorkDiagnosticsRow> oldRows = rows;
            rows = scanRows;
            scanRows = oldRows;
            scanRows.Clear();

            HashSet<int> oldCells = workCellIndices;
            workCellIndices = scanCellIndices;
            scanCellIndices = oldCells;
            scanCellIndices.Clear();

            // 结果集合已换代：让覆盖层在下一次绘制时重建 mesh，否则会一直显示上一轮的格子。
            overlayDirty = true;
            nextAutoScanTick = now + RescanIntervalTicks;
        }

        private static string BuildDisplayLabel(OmniWorkDiagnosticsRow row)
        {
            StringBuilder builder = new StringBuilder(96);
            string workType = row.WorkType != null
                ? OmniWorkCatalog.WorkTypeLabel(row.WorkType)
                : "OmniWorkstation_UnclassifiedWork".Translate().ToString();
            builder.Append('[').Append(workType).Append("] ");
            builder.Append(row.GiverDef != null ? row.GiverDef.label.CapitalizeFirst() : "?");
            builder.Append(" → ");
            builder.Append(row.TargetLabel);

            if (row.OutOfRange) builder.Append("  · ").Append("OmniWorkstation_DiagnosticsOutOfRange".Translate());
            if (row.FilterDisabled) builder.Append("  · ").Append("OmniWorkstation_DiagnosticsFilterDisabled".Translate());
            if (row.NoCoverage) builder.Append("  · ").Append("OmniWorkstation_DiagnosticsNoCoverage".Translate());
            if (row.Reserved) builder.Append("  · ").Append("OmniWorkstation_DiagnosticsReserved".Translate());
            if (row.Unreachable == true) builder.Append("  · ").Append("OmniWorkstation_DiagnosticsUnreachable".Translate());
            return builder.ToString();
        }

        /// <summary>覆盖层查询：该格是否至少有一条工作记录。</summary>
        public bool HasWorkCell(int cellIndex)
        {
            return OverlayEnabled && workCellIndices.Contains(cellIndex);
        }

        /// <summary>由地图组件每帧调用：绘制覆盖层。</summary>
        public void UpdateOverlay(OmniWorkDiagnosticsOverlay overlay)
        {
            if (overlay == null) return;
            if (overlayDirty)
            {
                overlayDirty = false;
                overlay.Drawer.SetDirty();
            }
            overlay.Enabled = active && OverlayEnabled;
            if (!overlay.Enabled) return;
            overlay.Drawer.MarkForDraw();
            overlay.Drawer.CellBoolDrawerUpdate();
        }

        /// <summary>由地图组件的 GUI 钩子每帧调用：为选中行登记箭头。</summary>
        public void OnGUI()
        {
            if (!active) return;
            if (!SelectedCell.IsValid || !SelectedCell.InBounds(map)) return;
            TargetHighlighter.Highlight(new GlobalTargetInfo(SelectedCell, map), arrow: true, colonistBar: false);
        }

        /// <summary>选中一行：跳转镜头并让箭头持续指向该格。</summary>
        public void SelectRow(OmniWorkDiagnosticsRow row)
        {
            if (row == null || !row.Cell.InBounds(map)) return;
            SelectedCell = row.Cell;
            CameraJumper.TryJump(row.Cell, map);

            if (row.Unreachable == null && probe != null && !probe.Destroyed)
            {
                try
                {
                    row.Unreachable = !probe.CanReach(row.Cell, PathEndMode.Touch, probe.NormalMaxDanger(), false, false);
                }
                catch (Exception)
                {
                    row.Unreachable = null;
                }
                if (row.Unreachable != null && row.DisplayLabel != null)
                {
                    // 标记变化后重建显示文本（只有被点击的这一行，代价可忽略）。
                    string suffix = row.Unreachable.Value
                        ? "  · " + "OmniWorkstation_DiagnosticsUnreachable".Translate().ToString()
                        : string.Empty;
                    if (!row.DisplayLabel.EndsWith(suffix, StringComparison.Ordinal)) row.DisplayLabel += suffix;
                }
            }
        }

        /// <summary>窗口关闭：停止扫描。探针留到下一 tick 销毁（Stop 可能发生在 GUI 阶段）。</summary>
        public void Stop()
        {
            active = false;
            scanning = false;
            thingCursor = null;
            cellCursor = null;
            currentScanner = null;
            giverActive = false;
            SelectedCell = IntVec3.Invalid;
            OverlayEnabled = false;
        }

        private void DestroyProbe()
        {
            Pawn old = probe;
            probe = null;
            if (old == null) return;
            UnregisterRuntimeProbe(old);
            if (old.Destroyed) return;
            try
            {
                if (old.Spawned && old.Map != null) old.Map.mapPawns.DeRegisterPawn(old);
                old.Destroy(DestroyMode.Vanish);
            }
            catch (Exception error)
            {
                Log.ErrorOnce("[OmniWorkDiagnostics] Failed to destroy diagnostics probe: " + error, 197403308);
            }
        }

        public void Dispose()
        {
            Stop();
        }

        private static List<WorkGiverDef> AllGivers()
        {
            if (cachedGivers != null) return cachedGivers;

            List<WorkGiverDef> givers = new List<WorkGiverDef>();
            foreach (WorkGiverDef def in DefDatabase<WorkGiverDef>.AllDefsListForReading)
            {
                if (def == null || def.giverClass == null) continue;
                if (!def.scanThings && !def.scanCells) continue;
                givers.Add(def);
            }
            givers.Sort(GiverComparison);
            cachedGivers = givers;
            return givers;
        }

        private static int CompareGiver(WorkGiverDef left, WorkGiverDef right)
        {
            int leftPriority = left.workType != null ? left.workType.naturalPriority : -10000;
            int rightPriority = right.workType != null ? right.workType.naturalPriority : -10000;
            int compare = rightPriority.CompareTo(leftPriority);
            if (compare != 0) return compare;

            compare = right.priorityInType.CompareTo(left.priorityInType);
            if (compare != 0) return compare;

            return string.CompareOrdinal(left.defName, right.defName);
        }
    }

    /// <summary>逐格覆盖层：单色标记“该格有工作”。绘制由 CellBoolDrawer 完成，逻辑只查诊断会话的集合。</summary>
    public sealed class OmniWorkDiagnosticsOverlay : ICellBoolGiver
    {
        private static readonly Color OverlayColor = new Color(0.25f, 0.85f, 1f);

        private readonly OmniWorkDiagnostics owner;
        private bool enabled;

        public OmniWorkDiagnosticsOverlay(OmniWorkDiagnostics owner, int mapSizeX, int mapSizeZ)
        {
            this.owner = owner;
            Drawer = new CellBoolDrawer(this, mapSizeX, mapSizeZ, 0.33f);
        }

        public CellBoolDrawer Drawer { get; }

        public bool Enabled
        {
            get => enabled;
            set
            {
                if (enabled == value) return;
                enabled = value;
                Drawer.SetDirty();
            }
        }

        public Color Color => OverlayColor;

        public bool GetCellBool(int index)
        {
            return enabled && owner != null && owner.HasWorkCell(index);
        }

        public Color GetCellExtraColor(int index)
        {
            return Color.white;
        }
    }
}
