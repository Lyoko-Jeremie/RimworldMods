using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace FullyAutomaticOmniCrafter
{
    /// <summary>寻路诊断的模式。</summary>
    public enum PathfindDiagnosticMode
    {
        /// <summary>先选任意一个 Pawn，再选目标格。</summary>
        Single,
        /// <summary>以启动瞬间的原版已选 Pawn 作为批次。</summary>
        VanillaSelection,
        /// <summary>用光标累积点选 Pawn 组成批次。</summary>
        CursorAccumulation,
        /// <summary>原版已选 Pawn 作为初始批次，再用光标增删。</summary>
        Hybrid,
        /// <summary>选择单个 Pawn，只读分析哪些通行规则/预设可以放行它。</summary>
        PassabilityRules
    }

    /// <summary>寻路诊断当前所处的阶段。</summary>
    public enum PathfindDiagnosticStage
    {
        None,
        SelectPawn,
        SelectBatchPawns,
        SelectCell
    }

    /// <summary>单个 Pawn 一次诊断的结果类型。</summary>
    internal enum PathfindDiagnosticOutcome
    {
        /// <summary>BFS 与 A* 均认为可达，已取得 PawnPath。</summary>
        Found,
        /// <summary>BFS 可达性校验通过，但 A* 没有找到路径（两层判定不一致）。</summary>
        AStarFailed,
        /// <summary>BFS 可达性校验未通过。</summary>
        BfsUnreachable,
        /// <summary>Pawn 已死亡、被销毁或不在本次地图。</summary>
        PawnInvalid
    }

    /// <summary>
    /// 寻路诊断控制器。
    /// 只读地调用游戏原生寻路（FindPathNow）并把得到的 PawnPath 留在工具内部用于原生绘制，
    /// 不修改 Pawn 的 pather/job/选择状态。所有字段只在主线程（Targeter 回调、OnGUI、GameComponentUpdate）访问。
    /// </summary>
    public static class PathfindDiagnosticController
    {
        private const int PanelWindowId = 98346127;
        private const float PanelWidth = 620f;
        private const float PanelPadding = 8f;
        // 诊断面板靠左上角显示，避免居中时遮挡地图主体。
        private const float PanelLeft = 12f;
        private const float PanelTop = 12f;
        private const float ResultRowHeight = 24f;
        private const float ResultListMaxHeight = 260f;
        private const int BatchNameMaxLength = 72;
        private const float RuleRowHeight = 22f;
        private const float RuleListMaxHeight = 340f;

        private sealed class DiagnosticEntry
        {
            public Pawn pawn;
            public IntVec3 startCell;
            public IntVec3 targetCell;
            public PawnPath path;
            public PathfindDiagnosticOutcome outcome;
            public float totalCost;
            public int nodeCount;
            public double elapsedMs;
            /// <summary>缓存好的结果行文本，避免每帧拼接字符串。</summary>
            public string displayLine;
        }

        /// <summary>通行规则开关的描述：标签键与写入设置的方式；按 OmniPhantomWall2_PassabilitySettings 字段顺序排列。</summary>
        private sealed class PassabilityRuleOption
        {
            public string labelKey;
            public Action<OmniPhantomWall2_PassabilitySettings, bool> setValue;
        }

        private static readonly PassabilityRuleOption[] PassabilityRuleOptions =
        {
            new PassabilityRuleOption { labelKey = "OPW_AllowColonists", setValue = (s, v) => { s.allowColonists = v; } },
            new PassabilityRuleOption { labelKey = "OPW_AllowPets", setValue = (s, v) => { s.allowPets = v; } },
            new PassabilityRuleOption { labelKey = "OPW_AllowDryad", setValue = (s, v) => { s.allowDryad = v; } },
            new PassabilityRuleOption { labelKey = "OPW_AllowTraders", setValue = (s, v) => { s.allowTraders = v; } },
            new PassabilityRuleOption { labelKey = "OPW_AllowPrisoners", setValue = (s, v) => { s.allowPrisoners = v; } },
            new PassabilityRuleOption { labelKey = "OPW_AllowColonyPrisoners", setValue = (s, v) => { s.allowColonyPrisoners = v; } },
            new PassabilityRuleOption { labelKey = "OPW_AllowWildAnimals", setValue = (s, v) => { s.allowWildAnimals = v; } },
            new PassabilityRuleOption { labelKey = "OPW_AllowEntities", setValue = (s, v) => { s.allowEntities = v; } },
            new PassabilityRuleOption { labelKey = "OPW_AllowHostiles", setValue = (s, v) => { s.allowHostiles = v; } },
            new PassabilityRuleOption { labelKey = "OPW_AllowFactioned", setValue = (s, v) => { s.allowFactioned = v; } },
            new PassabilityRuleOption { labelKey = "OPW_AllowLords", setValue = (s, v) => { s.allowLords = v; } },
            new PassabilityRuleOption { labelKey = "OPW_AllowMechanoids", setValue = (s, v) => { s.allowMechanoids = v; } },
            new PassabilityRuleOption { labelKey = "OPW_AllowRoamers", setValue = (s, v) => { s.allowRoamers = v; } },
            new PassabilityRuleOption { labelKey = "OPW_AllowTrainableAnimals", setValue = (s, v) => { s.allowTrainableAnimals = v; } },
            new PassabilityRuleOption { labelKey = "OPW_AllowHumanlikes", setValue = (s, v) => { s.allowHumanlikes = v; } },
            new PassabilityRuleOption { labelKey = "OPW_AllowToolUsers", setValue = (s, v) => { s.allowToolUsers = v; } },
            new PassabilityRuleOption { labelKey = "OPW_AllowUnfactions", setValue = (s, v) => { s.allowUnfactions = v; } },
            new PassabilityRuleOption { labelKey = "OPW_AllowInsectoids", setValue = (s, v) => { s.allowInsectoids = v; } }
        };

        /// <summary>诊断中评估的命名预设；不含“自定义”（自定义是玩家可编辑的全局设置，不是固定预设）。</summary>
        private static readonly PassabilityPreset[] PassabilityPresetsForDiagnostic =
        {
            PassabilityPreset.Default,
            PassabilityPreset.AllowAll,
            PassabilityPreset.AllowFriendly,
            PassabilityPreset.ColonistsOnly,
            PassabilityPreset.Prison,
            PassabilityPreset.KillBox,
            PassabilityPreset.BlockAll
        };

        private static readonly List<string> ruleInfoLines = new List<string>();

        private static readonly List<Pawn> batchPawns = new List<Pawn>();
        private static readonly List<DiagnosticEntry> results = new List<DiagnosticEntry>();
        private static readonly Action drawPanelContentsAction = DrawPanelContents;

        private static PathfindDiagnosticMode mode;
        private static PathfindDiagnosticStage stage = PathfindDiagnosticStage.None;
        private static Map sessionMap;
        private static Pawn singlePawn;
        private static IntVec3 pendingTargetCell;
        private static bool hasPendingTarget;
        private static IntVec3 lastTargetCell;
        private static bool hasResult;
        private static bool hasRuleInfo;
        private static Vector2 ruleScroll;
        private static double lastComputeTotalMs;
        private static int lastFoundCount;
        private static int lastHeartbeatFrame;
        private static Vector2 resultScroll;

        // 面板缓存文本：只在状态变化时重建。
        private static string titleText = "";
        private static string instructionText = "";
        private static string contextLine1;
        private static string contextLine2;
        private static string summaryText;
        private static string footerText;
        private static string exitHintText = "";

        public static bool IsActive => stage != PathfindDiagnosticStage.None;

        /// <summary>启动指定模式的诊断；会先清理并停止当前目标器。</summary>
        public static void Start(PathfindDiagnosticMode newMode)
        {
            // 先释放旧会话的池化路径，再停止可能仍在进行的旧目标器。
            ResetSession();
            Targeter targeter = Find.Targeter;
            if (targeter == null)
                return;
            if (targeter.IsTargeting)
                targeter.StopTargeting();
            // 本工具不占用 DesignatorManager；若启动前有其它设计器处于选中状态，
            // 它会在 ProcessInputEvents 中先于 Targeter 吞掉地图点击，因此必须先取消它。
            Find.DesignatorManager.Deselect();

            Map map = Find.CurrentMap;
            if (map == null)
                return;

            mode = newMode;
            sessionMap = map;
            lastHeartbeatFrame = Time.frameCount;
            hasPendingTarget = false;
            hasResult = false;
            resultScroll = Vector2.zero;

            switch (newMode)
            {
                case PathfindDiagnosticMode.Single:
                    stage = PathfindDiagnosticStage.SelectPawn;
                    UpdateTexts();
                    BeginSelectPawnTargeting(targeter);
                    break;

                case PathfindDiagnosticMode.VanillaSelection:
                    CopySelectedPawns(map, batchPawns);
                    if (batchPawns.Count == 0)
                    {
                        Messages.Message("PFD_NeedSelection".Translate(), MessageTypeDefOf.RejectInput, false);
                        ResetSession();
                        return;
                    }
                    stage = PathfindDiagnosticStage.SelectCell;
                    UpdateTexts();
                    BeginSelectCellTargeting(targeter);
                    break;

                case PathfindDiagnosticMode.CursorAccumulation:
                    stage = PathfindDiagnosticStage.SelectBatchPawns;
                    UpdateTexts();
                    BeginSelectBatchPawnsTargeting(targeter);
                    break;

                case PathfindDiagnosticMode.Hybrid:
                    CopySelectedPawns(map, batchPawns);
                    stage = PathfindDiagnosticStage.SelectBatchPawns;
                    UpdateTexts();
                    BeginSelectBatchPawnsTargeting(targeter);
                    break;

                case PathfindDiagnosticMode.PassabilityRules:
                    // 始终停留在 SelectPawn 阶段：选中后立即计算并显示放行规则，
                    // 再次左键点击其他 Pawn 会直接切换诊断对象，不进入选目标格阶段。
                    stage = PathfindDiagnosticStage.SelectPawn;
                    UpdateTexts();
                    BeginSelectPawnTargeting(targeter);
                    break;
            }
        }

        /// <summary>
        /// 新游戏构造 GameComponent 时调用：只丢弃属于旧游戏/旧地图的静态状态与路径。
        /// 此时新的 UIRoot/Targeter 可能尚未就绪，因此不触碰任何 Targeter。
        /// </summary>
        public static void NotifyNewGame()
        {
            ResetSession();
        }

        /// <summary>由 GameComponent 每帧调用：Targeter 被其它命令接管导致心跳中断时释放本工具状态。</summary>
        public static void TickGuard()
        {
            if (stage == PathfindDiagnosticStage.None)
                return;
            if (Time.frameCount - lastHeartbeatFrame > 2)
                ResetSession();
        }

        private static bool IsPawnUsable(Pawn pawn, Map map)
        {
            return pawn != null && map != null && !pawn.Destroyed && pawn.Spawned && pawn.Map == map;
        }

        /// <summary>读取原版选择并立刻拷贝（Find.Selector.SelectedPawns 复用静态 List）。</summary>
        private static void CopySelectedPawns(Map map, List<Pawn> outPawns)
        {
            outPawns.Clear();
            List<Pawn> selected = Find.Selector.SelectedPawns;
            for (int i = 0; i < selected.Count; i++)
            {
                Pawn pawn = selected[i];
                if (IsPawnUsable(pawn, map))
                    outPawns.Add(pawn);
            }
        }

        private static TargetingParameters BuildPawnTargetingParameters()
        {
            // 保留 canTargetPawns/Animals/Humans/Mechs/Subhumans/Entities/Bloodfeeders 的默认 true，
            // 以覆盖任意派系、任意种类的已生成 Pawn；只关闭非 Pawn 目标和过滤条件。
            TargetingParameters p = new TargetingParameters();
            p.canTargetPawns = true;
            p.canTargetLocations = false;
            p.canTargetSelf = false;
            p.canTargetFires = false;
            p.canTargetBuildings = false;
            p.canTargetItems = false;
            p.canTargetAnimals = true;
            p.canTargetHumans = true;
            p.canTargetMechs = true;
            p.canTargetPlants = false;
            p.canTargetSubhumans = true;
            p.canTargetEntities = true;
            p.canTargetCorpses = false;
            p.canTargetBloodfeeders = true;
            p.onlyTargetColonists = false;
            p.onlyTargetControlledPawns = false;
            p.neverTargetIncapacitated = false;
            p.mustBeSelectable = false;
            p.mapObjectTargetsMustBeAutoAttackable = false;
            return p;
        }

        private static TargetingParameters BuildCellTargetingParameters()
        {
            // 只允许地点目标：把所有 Thing 类别全部关闭，点击被占格/墙体格也只会得到该格坐标。
            TargetingParameters p = new TargetingParameters();
            p.canTargetLocations = true;
            p.canTargetPawns = false;
            p.canTargetSelf = false;
            p.canTargetFires = false;
            p.canTargetBuildings = false;
            p.canTargetItems = false;
            p.canTargetAnimals = false;
            p.canTargetHumans = false;
            p.canTargetMechs = false;
            p.canTargetPlants = false;
            p.canTargetSubhumans = false;
            p.canTargetEntities = false;
            p.canTargetCorpses = false;
            p.canTargetBloodfeeders = false;
            p.mustBeSelectable = false;
            p.mapObjectTargetsMustBeAutoAttackable = false;
            return p;
        }

        private static bool AlwaysAcceptTarget(LocalTargetInfo target)
        {
            // 故意始终返回 true：由各 action 自行检查目标并重新 BeginTargeting。
            // 这样点到空处时原版 Targeter 的 needsStopTargetingCall 会被新一次 BeginTargeting 清零，
            // 不会因为未命中目标而意外 StopTargeting 退出工具。
            return true;
        }

        /// <summary>判断当前事件是否为落在结果面板上的左键按下（用于阻止点击穿透到地图）。</summary>
        private static bool IsLeftMouseDownOnPanel()
        {
            return Event.current.type == EventType.MouseDown && Event.current.button == 0 &&
                   CalculatePanelRect().Contains(Event.current.mousePosition);
        }

        private static void BeginSelectPawnTargeting(Targeter targeter)
        {
            targeter.BeginTargeting(BuildPawnTargetingParameters(), HandlePawnClicked, null, AlwaysAcceptTarget,
                null, HandleTargeterStopped, null, true, HandleTargeterGui, HandleTargeterUpdate);
        }

        private static void BeginSelectBatchPawnsTargeting(Targeter targeter)
        {
            targeter.BeginTargeting(BuildPawnTargetingParameters(), HandlePawnClicked, null, AlwaysAcceptTarget,
                null, HandleTargeterStopped, null, true, HandleTargeterGui, HandleTargeterUpdate);
        }

        private static void BeginSelectCellTargeting(Targeter targeter)
        {
            targeter.BeginTargeting(BuildCellTargetingParameters(), HandleCellClicked, null, AlwaysAcceptTarget,
                null, HandleTargeterStopped, null, true, HandleTargeterGui, HandleTargeterUpdate);
        }

        private static void HandlePawnClicked(LocalTargetInfo target)
        {
            if (stage != PathfindDiagnosticStage.SelectPawn && stage != PathfindDiagnosticStage.SelectBatchPawns)
                return;
            Targeter targeter = Find.Targeter;
            if (targeter == null)
                return;
            if (IsLeftMouseDownOnPanel())
            {
                // 面板会先用该事件处理滚动条，这里只重新 BeginTargeting 清零原版的“点击后停止”标记，
                // 不把面板上的点击当成选 Pawn。
                if (stage == PathfindDiagnosticStage.SelectPawn)
                    BeginSelectPawnTargeting(targeter);
                else
                    BeginSelectBatchPawnsTargeting(targeter);
                return;
            }

            Pawn picked = target.Thing as Pawn;
            bool usable = IsPawnUsable(picked, sessionMap);

            if (stage == PathfindDiagnosticStage.SelectPawn)
            {
                if (!usable)
                {
                    // 点在空处或不可用目标：保持一阶段继续选。
                    BeginSelectPawnTargeting(targeter);
                    return;
                }
                singlePawn = picked;
                if (mode == PathfindDiagnosticMode.PassabilityRules)
                {
                    // 规则诊断不需要目标格，也不绘制路径：只更新结果文本并继续等待选择下一个 Pawn。
                    batchPawns.Clear();
                    batchPawns.Add(picked);
                    hasPendingTarget = false;
                    AnalyzePassabilityRules(picked);
                    UpdateTexts();
                    BeginSelectPawnTargeting(targeter);
                    return;
                }
                batchPawns.Clear();
                batchPawns.Add(picked);
                stage = PathfindDiagnosticStage.SelectCell;
                hasPendingTarget = false;
                ReleaseResults();
                UpdateTexts();
                BeginSelectCellTargeting(targeter);
                return;
            }

            // SelectBatchPawns：左键切换加入/移除。
            if (usable)
            {
                if (!batchPawns.Remove(picked))
                    batchPawns.Add(picked);
            }
            UpdateTexts();
            BeginSelectBatchPawnsTargeting(targeter);
        }

        private static void HandleCellClicked(LocalTargetInfo target)
        {
            if (stage != PathfindDiagnosticStage.SelectCell)
                return;
            Targeter targeter = Find.Targeter;
            if (targeter == null)
                return;
            if (IsLeftMouseDownOnPanel())
            {
                // 面板上的左键按下只用于操作面板（如拖动滚动条），不记录为目标格。
                BeginSelectCellTargeting(targeter);
                return;
            }

            if (target.IsValid && sessionMap != null)
            {
                IntVec3 cell = target.Cell;
                if (cell.InBounds(sessionMap))
                {
                    pendingTargetCell = cell;
                    hasPendingTarget = true;
                }
            }
            // 点击回调只记录目标格并留在“选格”阶段，真正计算推迟到 Update。
            BeginSelectCellTargeting(targeter);
        }

        /// <summary>TargeterOnGUI 每帧调用：仅在 Repaint 时请求绘制结果面板。</summary>
        private static void HandleTargeterGui(LocalTargetInfo hovered)
        {
            if (stage == PathfindDiagnosticStage.None)
                return;

            if (Event.current.type == EventType.Repaint)
            {
                // 面板自身不吸收输入（否则会拦截地图点击）；面板左键由 WindowStack 先交给
                // ImmediateWindow 的滚动条处理，若事件仍到达 Targeter，则由各 action 的
                // IsLeftMouseDownOnPanel 分支忽略并重新 BeginTargeting；右键/Esc 仍由原版取消。
                Find.WindowStack.ImmediateWindow(PanelWindowId, CalculatePanelRect(), WindowLayer.GameUI,
                    drawPanelContentsAction, true, false, 0.65f);
            }
        }

        /// <summary>
        /// 判断确认键是否刚按下。Accept 默认只绑定主键盘 Return，这里额外接受小键盘 Enter；
        /// 同时在 Update 主动轮询，不依赖 OnGUI 的 KeyDown 事件能完整传递到 Targeter。
        /// </summary>
        private static bool IsAcceptKeyJustPressed()
        {
            return KeyBindingDefOf.Accept.JustPressed || Input.GetKeyDown(KeyCode.Return) ||
                   Input.GetKeyDown(KeyCode.KeypadEnter);
        }

        /// <summary>从“选批次”进入“选目标格”，保持当前批次不变。</summary>
        private static void TryConfirmBatchSelection()
        {
            if (stage != PathfindDiagnosticStage.SelectBatchPawns || batchPawns.Count <= 0)
                return;
            Targeter targeter = Find.Targeter;
            if (targeter == null)
                return;
            stage = PathfindDiagnosticStage.SelectCell;
            hasPendingTarget = false;
            ReleaseResults();
            UpdateTexts();
            BeginSelectCellTargeting(targeter);
        }

        /// <summary>TargeterUpdate 每帧调用：确认批次、处理待计算的目标格并绘制全部缓存路径。</summary>
        private static void HandleTargeterUpdate(LocalTargetInfo hovered)
        {
            if (stage == PathfindDiagnosticStage.None)
                return;
            lastHeartbeatFrame = Time.frameCount;

            // 在 Update 读取按键：OnGUI 的 KeyDown 可能先被其它窗口/GUI 消费，导致 onGuiAction 收不到。
            if (stage == PathfindDiagnosticStage.SelectBatchPawns && IsAcceptKeyJustPressed())
                TryConfirmBatchSelection();

            if (stage == PathfindDiagnosticStage.SelectCell && hasPendingTarget)
            {
                hasPendingTarget = false;
                ComputeResults(pendingTargetCell);
            }
            // 同一 tick 内先把全部 Pawn 的路径算完，再统一绘制；之后每帧重画缓存路径。
            DrawAllPaths();
        }

        /// <summary>原版 Targeter 停止（右键/Esc/切图等）时的清理；不要在此再次 StopTargeting。</summary>
        private static void HandleTargeterStopped()
        {
            ResetSession();
        }

        /// <summary>清空结果并归还已取得的 PawnPath 到池中。</summary>
        private static void ReleaseResults()
        {
            for (int i = 0; i < results.Count; i++)
            {
                PawnPath path = results[i].path;
                if (path != null)
                {
                    path.Dispose();
                    results[i].path = null;
                }
            }
            results.Clear();
            hasResult = false;
            summaryText = null;
            footerText = null;
            resultScroll = Vector2.zero;
        }

        /// <summary>完整清理本工具状态；可在任意生命周期回调中安全重复调用。</summary>
        public static void ResetSession()
        {
            ReleaseResults();
            ruleInfoLines.Clear();
            hasRuleInfo = false;
            ruleScroll = Vector2.zero;
            batchPawns.Clear();
            singlePawn = null;
            sessionMap = null;
            stage = PathfindDiagnosticStage.None;
            pendingTargetCell = IntVec3.Invalid;
            lastTargetCell = IntVec3.Invalid;
            hasPendingTarget = false;
            hasResult = false;
            lastComputeTotalMs = 0.0;
            lastFoundCount = 0;
            titleText = "";
            instructionText = "";
            contextLine1 = null;
            contextLine2 = null;
            summaryText = null;
            footerText = null;
            exitHintText = "";
        }

        /// <summary>
        /// 在主线程同步计算整批 Pawn 到 targetCell 的寻路结果，并缓存结果文本。
        /// 所有 Pawn 共享目标格，但各自使用自己的起点与 PathFinderCostTuning.For(pawn)。
        /// </summary>
        private static void ComputeResults(IntVec3 targetCell)
        {
            ReleaseResults();
            if (sessionMap == null)
                return;

            long batchStart = Stopwatch.GetTimestamp();
            int foundCount = 0;

            for (int i = 0; i < batchPawns.Count; i++)
            {
                Pawn pawn = batchPawns[i];
                DiagnosticEntry entry = new DiagnosticEntry();
                entry.pawn = pawn;
                entry.targetCell = targetCell;
                results.Add(entry);

                if (!IsPawnUsable(pawn, sessionMap))
                {
                    entry.outcome = PathfindDiagnosticOutcome.PawnInvalid;
                    entry.startCell = IntVec3.Invalid;
                    entry.displayLine = "PFD_PerPawnLine".Translate(GetPawnLabel(pawn),
                        "PFD_StatusPawnInvalid".Translate());
                    continue;
                }

                entry.startCell = pawn.Position;
                long startTimestamp = Stopwatch.GetTimestamp();
                LocalTargetInfo target = new LocalTargetInfo(targetCell);
                PathFinderCostTuning tuning = PathFinderCostTuning.For(pawn);
                // 与真实移动同管线、同调参；同步调用不经过 Pawn_PathFollower，不改变其状态。
                PawnPath path = sessionMap.pathFinder.FindPathNow(entry.startCell, target, pawn, tuning,
                    PathEndMode.OnCell);

                if (path.Found)
                {
                    entry.outcome = PathfindDiagnosticOutcome.Found;
                    entry.path = path;
                    entry.totalCost = path.TotalCost;
                    // 初始状态 NodesLeftCount == nodes.Count，只读属性，不会消费节点。
                    entry.nodeCount = path.NodesLeftCount;
                    foundCount++;
                }
                else
                {
                    // FindPathNow 返回 NotFound 可能来自 BFS 校验失败，也可能来自 BFS 通过后的 A* 失败。
                    // 用同样的起点/目标/调参/模式单独跑一次 Validate 区分层次。
                    bool bfsPassed = true;
                    PathRequest request = sessionMap.pathFinder.CreateRequest(entry.startCell, target,
                        (IntVec3?)null, pawn, tuning, PathEndMode.OnCell);
                    try
                    {
                        bfsPassed = request.Validate();
                    }
                    finally
                    {
                        request.Dispose();
                    }
                    entry.outcome = bfsPassed
                        ? PathfindDiagnosticOutcome.AStarFailed
                        : PathfindDiagnosticOutcome.BfsUnreachable;
                }

                long endTimestamp = Stopwatch.GetTimestamp();
                entry.elapsedMs = (endTimestamp - startTimestamp) * 1000.0 / Stopwatch.Frequency;

                string status;
                switch (entry.outcome)
                {
                    case PathfindDiagnosticOutcome.Found:
                        status = "PFD_StatusFound".Translate(entry.totalCost.ToString("F1"),
                            entry.nodeCount.ToString(), entry.elapsedMs.ToString("F2"));
                        break;
                    case PathfindDiagnosticOutcome.AStarFailed:
                        status = "PFD_StatusAStarFailed".Translate();
                        break;
                    default:
                        status = "PFD_StatusBfsUnreachable".Translate();
                        break;
                }
                entry.displayLine = "PFD_PerPawnLine".Translate(GetPawnLabel(pawn), status);
            }

            long batchEnd = Stopwatch.GetTimestamp();
            lastComputeTotalMs = (batchEnd - batchStart) * 1000.0 / Stopwatch.Frequency;
            lastTargetCell = targetCell;
            lastFoundCount = foundCount;
            hasResult = true;
            summaryText = "PFD_Summary".Translate(foundCount, results.Count, lastComputeTotalMs.ToString("F2"));
            UpdateTexts();
        }

        /// <summary>
        /// 只读分析：按实际墙体判定逻辑评估此 Pawn 在默认预设下的结果、
        /// 能放行它的最少规则开启组合，以及能放行它的命名预设。
        /// 仅修改临时规则对象，不写入任何墙体，也不改动 Pawn。
        /// </summary>
        private static void AnalyzePassabilityRules(Pawn pawn)
        {
            ruleInfoLines.Clear();
            ruleScroll = Vector2.zero;
            hasRuleInfo = false;
            if (pawn == null)
                return;

            string raceLabel = pawn.def != null && !pawn.def.label.NullOrEmpty() ? pawn.def.label : "?";
            ruleInfoLines.Add("PFD_RuleSpecies".Translate(raceLabel));

            string factionText;
            if (pawn.Faction == null)
                factionText = "PFD_RuleNoFaction".Translate();
            else if (pawn.Faction == Faction.OfPlayer)
                factionText = "PFD_RulePlayerFaction".Translate();
            else
                factionText = pawn.Faction.Name;
            ruleInfoLines.Add("PFD_RuleFaction".Translate(factionText));

            string hostileText = pawn.HostileTo(Faction.OfPlayer) ? "PFD_Yes".Translate() : "PFD_No".Translate();
            string prisonerText;
            if (pawn.IsPrisonerOfColony)
                prisonerText = "PFD_RulePrisonerColony".Translate();
            else if (pawn.IsPrisoner)
                prisonerText = "PFD_RulePrisonerOther".Translate();
            else
                prisonerText = "PFD_RuleNotPrisoner".Translate();
            ruleInfoLines.Add("PFD_RuleRelation".Translate(hostileText, prisonerText));

            ruleInfoLines.Add("PFD_RuleTraits".Translate(BuildRuleRelevantTraits(pawn)));

            OmniPhantomWall2_PassabilitySettings defaultSettings =
                Designator_PhantomWall2Passability.GetSettingsFromPreset(PassabilityPreset.Default);
            bool defaultAllowed = Building_OmniPhantomWall2.CanPawnPassWithSettings(pawn, defaultSettings);
            ruleInfoLines.Add("PFD_RuleDefaultOutcome".Translate(
                defaultAllowed ? "PFD_RuleAllowed".Translate() : "PFD_RuleBlocked".Translate()));

            List<string> combinations = new List<string>();
            CollectMinimalRuleCombinations(pawn, combinations);
            ruleInfoLines.Add("PFD_RuleSectionCombos".Translate());
            if (combinations.Count == 0)
            {
                ruleInfoLines.Add("PFD_RuleNoCombo".Translate());
            }
            else
            {
                for (int i = 0; i < combinations.Count; i++)
                    ruleInfoLines.Add("PFD_RuleBullet".Translate(combinations[i]));
            }

            ruleInfoLines.Add("PFD_RuleSectionPresets".Translate());
            bool anyPreset = false;
            for (int i = 0; i < PassabilityPresetsForDiagnostic.Length; i++)
            {
                PassabilityPreset preset = PassabilityPresetsForDiagnostic[i];
                OmniPhantomWall2_PassabilitySettings presetSettings =
                    Designator_PhantomWall2Passability.GetSettingsFromPreset(preset);
                if (!Building_OmniPhantomWall2.CanPawnPassWithSettings(pawn, presetSettings))
                    continue;
                ruleInfoLines.Add("PFD_RuleBullet".Translate(
                    Designator_PhantomWall2Passability.GetPresetLabel(preset)));
                anyPreset = true;
            }
            if (!anyPreset)
                ruleInfoLines.Add("PFD_RuleNoPreset".Translate());

            ruleInfoLines.Add("PFD_RuleAppliedHint".Translate());
            hasRuleInfo = true;
        }

        private static string BuildRuleRelevantTraits(Pawn pawn)
        {
            StringBuilder builder = new StringBuilder();
            AppendRuleTrait(builder, "PFD_TraitHumanlike", pawn.RaceProps.Humanlike);
            AppendRuleTrait(builder, "PFD_TraitToolUser", pawn.RaceProps.ToolUser);
            AppendRuleTrait(builder, "PFD_TraitEntity", pawn.RaceProps.IsAnomalyEntity);
            AppendRuleTrait(builder, "PFD_TraitMechanoid", pawn.RaceProps.IsMechanoid);
            AppendRuleTrait(builder, "PFD_TraitDryad", pawn.RaceProps.Dryad);
            AppendRuleTrait(builder, "PFD_TraitInsect", pawn.RaceProps.Insect);
            AppendRuleTrait(builder, "PFD_TraitAnimal", pawn.RaceProps.Animal);
            AppendRuleTrait(builder, "PFD_TraitRoamer", pawn.Roamer);
            AppendRuleTrait(builder, "PFD_TraitTrainable",
                pawn.RaceProps.trainability != null && pawn.RaceProps.trainability != TrainabilityDefOf.None);
            AppendRuleTrait(builder, "PFD_TraitLord", pawn.GetLord() != null);
            if (builder.Length == 0)
                return "PFD_TraitNone".Translate();
            return builder.ToString();
        }

        private static void AppendRuleTrait(StringBuilder builder, string labelKey, bool condition)
        {
            if (!condition)
                return;
            if (builder.Length > 0)
                builder.Append("PFD_TraitSeparator".Translate().ToString());
            builder.Append(labelKey.Translate().ToString());
        }

        /// <summary>
        /// 从只开启 1 条规则开始逐项增加，直到找到会放行的组合；
        /// 找到的是“最少需要开启的规则组合”，每个组合中的规则必须同时开启。
        /// 仅对临时的规则对象求值，不调用 ApplySettings。
        /// </summary>
        private static void CollectMinimalRuleCombinations(Pawn pawn, List<string> combinations)
        {
            combinations.Clear();
            OmniPhantomWall2_PassabilitySettings working =
                Designator_PhantomWall2Passability.GetSettingsFromPreset(PassabilityPreset.BlockAll);
            for (int size = 1; size <= PassabilityRuleOptions.Length; size++)
            {
                int[] picked = new int[size];
                CollectRuleCombinationsOfSize(pawn, working, size, 0, 0, picked, combinations);
                if (combinations.Count > 0)
                    return;
            }
        }

        private static void CollectRuleCombinationsOfSize(
            Pawn pawn,
            OmniPhantomWall2_PassabilitySettings working,
            int size,
            int startIndex,
            int depth,
            int[] picked,
            List<string> combinations)
        {
            int ruleCount = PassabilityRuleOptions.Length;
            if (depth == size)
            {
                // 每个候选组合都从全关开始，只打开 picked 中选中的规则。
                for (int i = 0; i < ruleCount; i++)
                    PassabilityRuleOptions[i].setValue(working, false);
                for (int i = 0; i < size; i++)
                    PassabilityRuleOptions[picked[i]].setValue(working, true);

                if (!Building_OmniPhantomWall2.CanPawnPassWithSettings(pawn, working))
                    return;

                StringBuilder builder = new StringBuilder();
                for (int i = 0; i < size; i++)
                {
                    if (i > 0)
                        builder.Append(" + ");
                    builder.Append(PassabilityRuleOptions[picked[i]].labelKey.Translate().ToString());
                }
                combinations.Add(builder.ToString());
                return;
            }

            int maxStart = ruleCount - (size - depth);
            for (int i = startIndex; i <= maxStart; i++)
            {
                picked[depth] = i;
                CollectRuleCombinationsOfSize(pawn, working, size, i + 1, depth + 1, picked, combinations);
            }
        }

        private static string GetPawnLabel(Pawn pawn)
        {
            if (pawn == null)
                return "?";
            string label = pawn.LabelShort;
            if (!label.NullOrEmpty())
                return label;
            if (pawn.def != null && !pawn.def.label.NullOrEmpty())
                return pawn.def.label;
            return "?";
        }

        private static string BuildBatchNames()
        {
            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < batchPawns.Count; i++)
            {
                if (i > 0)
                    builder.Append(", ");
                if (builder.Length >= BatchNameMaxLength)
                {
                    builder.Append('…');
                    break;
                }
                builder.Append(GetPawnLabel(batchPawns[i]));
            }
            if (builder.Length > BatchNameMaxLength + 1)
            {
                builder.Length = BatchNameMaxLength;
                builder.Append('…');
            }
            return builder.ToString();
        }

        /// <summary>重画全部已缓存的可达路径（只读，不消费节点，不影响 Pawn 行为）。</summary>
        private static void DrawAllPaths()
        {
            if (results.Count == 0)
                return;
            for (int i = 0; i < results.Count; i++)
            {
                DiagnosticEntry entry = results[i];
                if (entry.path == null || !entry.path.Found)
                    continue;
                if (entry.pawn == null || !entry.pawn.Spawned || entry.pawn.Map != sessionMap)
                    continue;
                entry.path.DrawPath(entry.pawn);
            }
        }

        private static void UpdateTexts()
        {
            switch (mode)
            {
                case PathfindDiagnosticMode.Single:
                    titleText = "PFD_TitleSingle".Translate();
                    break;
                case PathfindDiagnosticMode.VanillaSelection:
                    titleText = "PFD_TitleVanilla".Translate();
                    break;
                case PathfindDiagnosticMode.CursorAccumulation:
                    titleText = "PFD_TitleCursor".Translate();
                    break;
                case PathfindDiagnosticMode.Hybrid:
                    titleText = "PFD_TitleHybrid".Translate();
                    break;
                case PathfindDiagnosticMode.PassabilityRules:
                    titleText = "PFD_TitleRules".Translate();
                    break;
                default:
                    titleText = "";
                    break;
            }

            switch (stage)
            {
                case PathfindDiagnosticStage.SelectPawn:
                    if (mode == PathfindDiagnosticMode.PassabilityRules)
                    {
                        instructionText = "PFD_HintSelectPawnRules".Translate();
                        contextLine1 = hasRuleInfo && singlePawn != null
                            ? "PFD_CurrentPawn".Translate(GetPawnLabel(singlePawn))
                            : null;
                        contextLine2 = null;
                    }
                    else
                    {
                        instructionText = "PFD_HintSelectPawn".Translate();
                        contextLine1 = null;
                        contextLine2 = null;
                    }
                    break;

                case PathfindDiagnosticStage.SelectBatchPawns:
                    instructionText = "PFD_HintAccumulate".Translate(KeyBindingDefOf.Accept.MainKeyLabel);
                    contextLine1 = "PFD_BatchCount".Translate(batchPawns.Count);
                    contextLine2 = batchPawns.Count > 0
                        ? "PFD_SelectedList".Translate(BuildBatchNames())
                        : "PFD_NoPawnSelected".Translate();
                    break;

                case PathfindDiagnosticStage.SelectCell:
                    instructionText = "PFD_HintSelectCell".Translate();
                    if (mode == PathfindDiagnosticMode.Single)
                        contextLine1 = "PFD_CurrentPawn".Translate(singlePawn != null ? GetPawnLabel(singlePawn) : "?");
                    else
                        contextLine1 = "PFD_BatchCount".Translate(batchPawns.Count);
                    contextLine2 = hasResult ? "PFD_TargetCell".Translate(lastTargetCell.ToString()) : null;
                    break;

                default:
                    instructionText = "";
                    contextLine1 = null;
                    contextLine2 = null;
                    break;
            }

            footerText = hasResult ? "PFD_PathsDrawn".Translate() : null;
            exitHintText = mode == PathfindDiagnosticMode.PassabilityRules
                ? "PFD_RuleExitHint".Translate()
                : "PFD_ExitHint".Translate();
        }

        private static float CalculatePanelHeight(float resultListHeight, float ruleListHeight)
        {
            float height = PanelPadding * 2f + 24f + 22f + 20f;
            if (contextLine1 != null)
                height += 22f;
            if (contextLine2 != null)
                height += 22f;
            if (hasRuleInfo)
                height += ruleListHeight + 4f;
            if (hasResult)
                height += 22f + 20f + resultListHeight;
            return height;
        }

        private static Rect CalculatePanelRect()
        {
            float resultListHeight = hasResult ? Mathf.Min(results.Count * ResultRowHeight, ResultListMaxHeight) : 0f;
            float ruleListHeight = hasRuleInfo ? Mathf.Min(ruleInfoLines.Count * RuleRowHeight, RuleListMaxHeight) : 0f;
            float height = CalculatePanelHeight(resultListHeight, ruleListHeight);
            // 固定贴近左上角；屏幕极窄时退回左边缘，不把面板推向右侧。
            float maxLeft = UI.screenWidth - PanelWidth;
            float x = Mathf.Max(0f, Mathf.Min(PanelLeft, maxLeft));
            return new Rect(x, PanelTop, PanelWidth, height);
        }

        /// <summary>ImmediateWindow 的绘制回调（仅 Repaint 时被调用）。</summary>
        private static void DrawPanelContents()
        {
            if (stage == PathfindDiagnosticStage.None)
                return;

            float listHeight = hasResult ? Mathf.Min(results.Count * ResultRowHeight, ResultListMaxHeight) : 0f;
            float ruleListHeight = hasRuleInfo ? Mathf.Min(ruleInfoLines.Count * RuleRowHeight, RuleListMaxHeight) : 0f;
            float height = CalculatePanelHeight(listHeight, ruleListHeight);
            Rect rect = new Rect(0f, 0f, PanelWidth, height).ContractedBy(PanelPadding);

            GameFont oldFont = Text.Font;
            TextAnchor oldAnchor = Text.Anchor;
            bool oldWordWrap = Text.WordWrap;
            Color oldColor = GUI.color;
            try
            {
                Text.Font = GameFont.Small;
                Text.Anchor = TextAnchor.UpperLeft;
                Text.WordWrap = false;
                GUI.color = Color.white;

                float y = rect.y;
                Widgets.Label(new Rect(rect.x, y, rect.width, 24f), titleText);
                y += 24f;
                Widgets.Label(new Rect(rect.x, y, rect.width, 22f), instructionText);
                y += 22f;

                if (contextLine1 != null)
                {
                    Widgets.Label(new Rect(rect.x, y, rect.width, 22f), contextLine1);
                    y += 22f;
                }
                if (contextLine2 != null)
                {
                    Widgets.Label(new Rect(rect.x, y, rect.width, 22f), contextLine2);
                    y += 22f;
                }

                if (hasRuleInfo)
                {
                    if (ruleListHeight > 0f)
                    {
                        Rect ruleRect = new Rect(rect.x, y, rect.width, ruleListHeight);
                        Rect viewRect = new Rect(0f, 0f, ruleRect.width - 18f, ruleInfoLines.Count * RuleRowHeight);
                        Widgets.BeginScrollView(ruleRect, ref ruleScroll, viewRect);
                        for (int i = 0; i < ruleInfoLines.Count; i++)
                        {
                            Widgets.Label(new Rect(0f, i * RuleRowHeight, viewRect.width, RuleRowHeight),
                                ruleInfoLines[i]);
                        }
                        Widgets.EndScrollView();
                    }
                    y += ruleListHeight + 4f;
                }

                if (hasResult)
                {
                    Widgets.Label(new Rect(rect.x, y, rect.width, 22f), summaryText);
                    y += 22f;
                    Widgets.Label(new Rect(rect.x, y, rect.width, 20f), footerText);
                    y += 20f;

                    if (results.Count > 0)
                    {
                        Rect listRect = new Rect(rect.x, y, rect.width, listHeight);
                        Rect viewRect = new Rect(0f, 0f, listRect.width - 18f, results.Count * ResultRowHeight);
                        Widgets.BeginScrollView(listRect, ref resultScroll, viewRect);
                        for (int i = 0; i < results.Count; i++)
                        {
                            Widgets.Label(new Rect(0f, i * ResultRowHeight, viewRect.width, ResultRowHeight),
                                results[i].displayLine);
                        }
                        Widgets.EndScrollView();
                        y += listHeight;
                    }
                }

                Widgets.Label(new Rect(rect.x, y, rect.width, 20f), exitHintText);
            }
            finally
            {
                Text.Font = oldFont;
                Text.Anchor = oldAnchor;
                Text.WordWrap = oldWordWrap;
                GUI.color = oldColor;
            }
        }
    }
}
