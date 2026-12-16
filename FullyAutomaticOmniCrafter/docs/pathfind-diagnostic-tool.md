# 寻路诊断工具设计文档

## 1. 目标与约束

用于检查游戏原生寻路（以及万能幻影隔离墙两层判定）对任意 Pawn、任意目标格的真实行为：

- 选择任意 Pawn（不要求是己方殖民者），再选择地图上任意格，使用游戏自身寻路算法判断是否可达，并用游戏原生路径绘制功能画出求得的路径。
- **不改变 Pawn 本身的行为**：不写 `pawn.pather`/`pawn.CurJob`/`pawn.jobs`，不调用 `Find.Selector.Select`，不改选择器，不重置任何寻路缓存；只在主线程同步调用一次只读诊断寻路，结果保存在工具自己手里，每帧只调用 `PawnPath.DrawPath` 做只读绘制。
- 提供五种可选模式：单 Pawn、批量·原版多选、批量·光标累积点选、批量·混合、放行规则诊断（单 Pawn）。
- 放行规则诊断：选择单个 Pawn 后显示其种族、派系、敌对/囚犯状态、规则相关特征、默认预设下的可通行性，以及实际通行判定下能放行它的最少规则开启组合和可直接放行它的预设；只读分析，不修改任何墙体或 Pawn。
- 批量模式在一个 tick 内同步算完该批次所有 Pawn 的路径并全部绘制（全部使用原版白色路径线，重叠属于正常现象）。
- 批量出结果后保持同一批 Pawn，直接继续选择下一个目标格；单 Pawn 模式同样保持该 Pawn 继续选下一个目标格。
- 右键或 Esc 退出并清除路径、归还 `PawnPath` 对象池。

## 2. 已核实的原版源码依据（1.6 / 1.7 同签名）

| 内容 | 源码 | 结论 |
|---|---|---|
| 同步诊断寻路 | `Verse/PathFinder.cs` `FindPathNow(IntVec3, LocalTargetInfo, Pawn, PathFinderCostTuning?, PathEndMode)` | 内部 `CreateRequest → Validate → ForceCompleteScheduledJobs → GatherData → 调度/运行 A* → EmitPath`，返回 `PawnPath`；不触碰 `Pawn_PathFollower` 状态。 |
| 调参必须显式传入 | `Verse/PathFinderCostTuning.cs` `For(Pawn)` | `FindPathNow` 的 `tuning == null` 会退回 `DefaultTuning`，不等价于真实移动；因此每个 Pawn 都单独取 `PathFinderCostTuning.For(pawn)`。 |
| BFS 层 | `Verse/PathRequest.cs` `Validate()` / `ValidateInt()` | `ByPawn` 先调用 `pawn.CanReach(dest, endMode, Danger.Deadly, canBashDoors, canBashFences, TraverseMode.ByPawn)`；`FindPathNow` 返回 `NotFound` 时可能是 BFS 不过，也可能是 BFS 通过但 A* 没找到。 |
| 失败分层判定 | 同上 | 失败后用同参数 `CreateRequest(...).Validate()` 再判一次：`false` → BFS 不可达；`true` → BFS 通过但 A* 失败（疑似 `Region_Allows_PhantomWall_Patch` 与 `Building_OmniPhantomWall2.PathFindCostFor` 两层判定不一致）。 |
| 原生绘制 | `Verse/AI/PawnPath.cs` `DrawPath(Pawn)` | 使用 `GenDraw.DrawLineBetween` 即时绘制白线，只读 `NodesReversed/Peek`，不 `ConsumeNextNode`；`Dispose()` 归还 `map.pawnPathPool`，失败路径 `NotFound` 的 `Dispose` 是安全的空操作。 |
| 光标选择器 | `RimWorld/Targeter.cs` 十参数重载 `BeginTargeting(targetParams, action, highlightAction, targetValidator, caster, actionWhenFinished, mouseAttachment, playSoundOnAction, onGuiAction, onUpdateAction)` | `caster = null` 时不会因“未选中施法者”而失效；`action` 回调里再次 `BeginTargeting` 会把 `needsStopTargetingCall` 置回 false，从而持续停留在同一阶段；右键/Esc 会调用 `StopTargeting`，其中先执行 `actionWhenFinished` 再清空回调。 |
| 输入处理顺序 | `RimWorld/MapInterface.cs` | `MapInterfaceOnGUI_BeforeMainTabs` 里 `targeter.TargeterOnGUI()` 负责 `onGuiAction`；`MapInterfaceUpdate` 每帧调用 `TargeterUpdate() → onUpdateAction`；`UIRoot_OnGUI` 后半段才 `HandleMapClicks()` 处理点击。 |
| 事件阶段 | 同上 | 批次确认改为在 `onUpdateAction`（主线程 Update）轮询 `KeyBindingDefOf.Accept.JustPressed` 及主/小键盘 Enter（`Input.GetKeyDown`），不再依赖 OnGUI 的 KeyDown 事件能完整传到 Targeter；寻路计算与绘制同样放在 `onUpdateAction` 里。 |
| 原版多选 | `RimWorld/Selector.cs` `SelectedPawns` | 返回复用静态临时列表，必须立刻拷贝，不能长期持有。 |
| 设计器 | `Verse/Designator.cs`、`Verse/Gizmo.cs` | 重写 `ProcessInput(Event)` 且不调用 base，工具不会成为常驻 Designator，也不会抢走原版设计器的点击；仅弹出模式选择 FloatMenu。 |

## 3. 状态机

`PathfindDiagnosticController`（静态、仅主线程访问）状态：

- `mode`：`Single` / `VanillaSelection` / `CursorAccumulation` / `Hybrid` / `PassabilityRules`
- `stage`：`None` → `SelectPawn`（单 Pawn、放行规则）或 `SelectBatchPawns`（光标累积、混合）→ `SelectCell` → 保持在 `SelectCell`；放行规则模式选中 Pawn 后一直保持在 `SelectPawn`，再次点击其它 Pawn 直接刷新诊断结果
- 数据：`sessionMap`、`singlePawn`、`batchPawns`（引用列表）、`pendingTargetCell`、`results`（包含 `PawnPath`、状态、耗费、节点数、单次耗时、显示文本）、`resultScroll`；放行规则模式另有 `ruleInfoLines`（缓存面板每行文本）与 `ruleScroll`

入口流程：

1. 建筑菜单“超维科技”分类中的 `Designator_PathfindDiagnostic` 图标被点击 → `ProcessInput` 弹出 FloatMenu 五种模式 → `PathfindDiagnosticController.Start(mode)`。
2. `Start` 先 `ResetSession()`（释放全部池化路径）并 `Find.Targeter.StopTargeting()` 清掉残留目标器，然后按模式进入首阶段：
   - 单 Pawn：`SelectPawn`，左键任意可见 Pawn（任意派系/动物/机械）→ 记录该 Pawn，进入 `SelectCell`。
   - 原版多选：启动瞬间拷贝 `Find.Selector.SelectedPawns` 中本地图可用 Pawn 作为批次；空则提示改用其它模式并退出；否则直接进入 `SelectCell`。
   - 光标累积点选：空批次进入 `SelectBatchPawns`；每次左键切换点选 Pawn 的加入/移除；Update 中检测到确认键（`KeyBindingDefOf.Accept` 绑定的键、主键盘或小键盘 Enter）后进入 `SelectCell`；右键/Esc 取消。
   - 混合：先用原版当前选中的可用 Pawn 作为初始批次（可为 0），仍在 `SelectBatchPawns` 用光标继续增删，Update 确认后进入 `SelectCell`。
   - 放行规则：进入 `SelectPawn`；左键点击本地图可用 Pawn 后调用 `AnalyzePassabilityRules(picked)` 并刷新面板，继续停留在 `SelectPawn` 等待切换 Pawn；不进入 `SelectCell`，不调用寻路也不绘制路径。
3. `SelectCell`：`TargetingParameters` 只允许 `canTargetLocations=true`，所有 Thing 类别（pawn/fire/building/item/plant/animals/humans/mechs/subhumans/entities/bloodfeeders/corpses）全部设为 false，并关闭 `mustBeSelectable` 等过滤 → 任意格（包括被占/被墙挡住/Pawn 自身所在格）均可点击，`TargetInfo.Cell` 即目标格。
4. 左键点击目标格：回调只记录 `pendingTargetCell` 并马上再次 `BeginTargeting` 留在 `SelectCell`；真正的计算推迟到下一次 `TargeterUpdate → onUpdateAction`（主线程 Update），从而不在 OnGUI 点击回调里跑寻路。

回调要点：

- `targetValidator` 始终返回 true，所有点击都进入我们的 `action`；`action` 内部再检查目标是否合法，并且**无论点击是否命中合法目标都重新 `BeginTargeting`**，否则空的点击会让原版 `Targeter.ProcessInputEvents` 因为 `needsStopTargetingCall` 仍为 true 而 `StopTargeting()` 导致工具意外退出。
- `highlightAction = null`：保留原版 `GenDraw.DrawTargetHighlight` 的高亮（Pawn 括号/格子高亮）。
- `onUpdateAction` 每帧：更新心跳帧 `lastHeartbeatFrame`；处于 `SelectBatchPawns` 时用 `IsAcceptKeyJustPressed()` 检测确认键（`KeyBindingDefOf.Accept.JustPressed` 或 `Input.GetKeyDown(KeyCode.Return/KeypadEnter)`），批次非空则调用 `TryConfirmBatchSelection()` 切到 `SelectCell`（空批次忽略）；若 `stage == SelectCell && hasPendingTarget`，清 pending 并调用 `ComputeResults`；随后 `DrawAllPaths()`。首次计算在同一调用内完成全部 Pawn 的计算与全部路径的绘制。以前在 `onGuiAction` 里检查 `Event.current.type == KeyDown && Accept.KeyDownEvent` 时，KeyDown 事件可能在到达 Targeter 前被其它窗口/GUI 消费，且默认 Accept 不包含小键盘 Enter，导致按 Enter 无响应；改到 Update 读取输入可绕开事件消费并同时覆盖两种 Enter。
- `onGuiAction`：仅在 `Event.current.type == EventType.Repaint` 时调用 `Find.WindowStack.ImmediateWindow` 显示面板（固定 ID，避免每帧新增窗口）。面板不设置 `absorbInputAroundWindow`（否则所有地图点击都会被堵住），也不在 TargeterOnGUI 里提前 `Use()`；面板上的左键先由 `WindowStack` 交给 ImmediateWindow（支持拖动滚动条），若事件未被 GUI 消耗而到达 `Targeter.ProcessInputEvents`，则由 `HandlePawnClicked`/`HandleCellClicked` 开头的 `IsLeftMouseDownOnPanel()` 分支识别，只重新 `BeginTargeting`（清零 `needsStopTargetingCall`）而不记录目标；点面板不会选 Pawn、不会选格。右键/Esc 仍由原版 Targeter 处理为退出。
- 启动时（入口 `ProcessInput` 与 `Start`）主动调用 `Find.DesignatorManager.Deselect()`：本工具不经过 `DesignatorManager.Select(this)`，若不取消旧设计器，`DesignatorManager.ProcessInputEvents`（先于 Targeter）会吞掉地图点击。此为对旧设计器选中状态的正常切换，不触碰任何 Pawn。
- FloatMenu 选项在被鼠标点击的同一次事件里启动 Targeter 是安全的：FloatMenu/GUI 按钮与 `GizmoGridDrawer` 会 `Event.current.Use()`，随后同一帧的 `Targeter.ProcessInputEvents` 看到的已不是 MouseDown，不会把菜单点击误当成 Pawn/目标格。
- `actionWhenFinished = HandleTargeterStopped`：右键/Esc/原版 `Notify_SwitchedMap` 等调用 `StopTargeting` 时触发，仅做 `ResetSession()`（不再次调用 `StopTargeting`，防止递归或误停其它工具）。
- 全局 `Targeter` 被其它命令直接 `BeginTargeting` 覆盖时原版不会调用我们的 `actionWhenFinished`；`GameComponent_PathfindDiagnosticGuard` 每帧检查心跳，`Time.frameCount - lastHeartbeatFrame > 2` 即判定本会话已脱离目标器控制，清空我们的状态并释放路径（不改动 Targeter，也不影响接管者）。

## 4. 批量计算与绘制（同一 tick）

`ComputeResults(targetCell)` 在 `onUpdateAction` 内同步执行，循环 `batchPawns`：

1. `IsPawnUsable(pawn, map)` 检查未销毁、已生成且 `pawn.Map == sessionMap`；失效者记 `PawnInvalid` 结果行，不调用寻路。
2. 记录 `start = pawn.Position`（此刻快照）与 `target = new LocalTargetInfo(targetCell)`。
3. `tuning = PathFinderCostTuning.For(pawn)`；`PawnPath path = sessionMap.pathFinder.FindPathNow(start, target, pawn, tuning, PathEndMode.OnCell)`。
4. `path.Found` → 记 `Found`，保存 `path`、`TotalCost`、`NodesLeftCount`（初始等于节点总数，只读不消费）。
5. `!path.Found` → 用同参数 `CreateRequest(start, target, null, pawn, tuning, PathEndMode.OnCell)` 调用 `Validate()`（`try/finally Dispose`）：`true` → `AStarFailed`；`false` → `BfsUnreachable`。`PawnPath.NotFound` 不需要 Dispose。
6. 用 `Stopwatch.GetTimestamp()` 计算每个 Pawn 的耗时与整批实际耗时，更新缓存好的显示行、汇总行、目标格文本。

同一方法末尾 `DrawAllPaths()`：对 `results` 中 `Found` 且 Pawn 仍在本图的条目调用 `entry.path.DrawPath(entry.pawn)`。之后每个 `TargeterUpdate` 都会重画缓存路径，直到下一次目标格计算前 `ReleaseResults()`（先归还旧路径再计算）或退出时释放。

**thread/并发说明**：控制器所有静态字段只在主线程（UI 的 `ProcessInputEvents`/`OnGUI`/`TargeterUpdate`/`GameComponentUpdate`）读写；不向 `PathFinder` 的异步 `workQueue` 提交请求，也不新开线程。`FindPathNow` 内部的 Unity Job 由游戏在调用线程中完成（`ForceCompleteScheduledJobs` + `job.Run`）；批量 N 个 Pawn 串行同步调用，N 大时单帧耗时可观，这是“同一 tick 全部绘制”的必然代价，不做分帧。`DrawPath` 只读路径节点列表；`PawnPath` 归本工具持有，不交给 Pawn 的 `pather`，也不会被游戏移动逻辑消费或释放。

## 4.1 放行规则诊断（只读反推可放行规则）

- 判定逻辑唯一来源：在 `Building_OmniPhantomWall2` 中新增 `public static bool CanPawnPassWithSettings(Pawn pawn, OmniPhantomWall2_PassabilitySettings settings)`，将原 `CanPawnPassInstance(Pawn pawn)` 的方法体原样迁移进去（仅增加 `settings == null` 防御）；`CanPawnPassInstance` 改为 `return CanPawnPassWithSettings(pawn, settings);`。这样实例判定、BFS 层使用的判定与诊断共用同一份逻辑，不复制条件也不靠反射。诊断只传入临时 `OmniPhantomWall2_PassabilitySettings` 对象，不调用 `ApplySettings`，不改任何墙体。
- Pawn 信息：种族（`pawn.def.label`）、派系（无派系/玩家阵营/派系名）、是否敌对 `HostileTo(Faction.OfPlayer)`、囚犯身份（本殖民地囚犯/其他囚犯/非囚犯）、规则相关特征（`RaceProps.Humanlike/ToolUser/IsAnomalyEntity/IsMechanoid/Dryad/Insect/Animal`、`pawn.Roamer`、`RaceProps.trainability != None`、`GetLord() != null`）。
- 默认预设结果：用 `Designator_PhantomWall2Passability.GetSettingsFromPreset(PassabilityPreset.Default)` 的克隆做一次判定，显示可通行/不可通行。
- 最少放行组合：从一个全关闭的临时设置（`BlockAll` 预设）开始，按开启规则数量 `size = 1..18` 用组合枚举搜索；每个候选组合先把临时设置全部开关置 false，再只打开 `picked` 规则，调用 `CanPawnPassWithSettings`。找到第一层有结果的组合后停止，因此列出的是最小组合（每条规则是 `OPW_Allow*` 翻译标签，组合内以 ` + ` 连接）。多规则组合是必要条件：例如敌对且为本殖民地囚犯的 Pawn 需要同时放行“敌对单位”和“本殖民地囚犯”；当前判定逻辑最多只需两项配合。按现行判定逻辑，典型最少组合只有一组或几组单项规则（如访客类人可单独开启“贸易商/访客”“类人生物”“工具使用者”“具有派系”“处于领主/群体”之一）。
- 可直接放行的预设：依次评估 `Default / AllowAll / AllowFriendly / ColonistsOnly / Prison / KillBox / BlockAll`（排除 `Custom`，它是玩家可编辑的全局自定义设置而非固定预设），只列出结果为可通行的预设标签。
- 所有结果只在选中 Pawn 时计算一次并缓存为字符串，面板只在 Repaint 时绘制；不进入寻路、不绘制路径、不占用 `results`；`ResetSession` 清理 `ruleInfoLines`/`hasRuleInfo`/`ruleScroll`。面板文本说明“当前未写入任何墙体或修改 Pawn”。

## 5. UI 与本地化

- 结果面板：贴近屏幕左上角（距左、上边缘各 12px；`WindowLayer.GameUI`，ImmediateWindow 固定 ID），显示模式标题、当前操作提示、当前对象/批次数量、已选 Pawn 名单（光标阶段）、目标格、汇总（可达数/总数/总耗时）、每个 Pawn 一行结果（`Name：状态 · 耗费 · 节点 · 单次耗时`），路径较多时结果区限高 260px 可滚动。放行规则模式在同一面板显示对象名与可滚动规则信息区（限高 340px、每行 22px；`ruleInfoLines` 依次为 Pawn 信息、默认预设结果、最少放行组合、可直接放行预设、只读提示），底部退出提示说明不修改任何墙体或 Pawn。
- 可复用已有贴图 `Textures/UI/Designators/PhantomWallPassability.png`（经既有 `PhantomWall2DesignatorTex.IconSelectPreset` 预加载），不新增材质。
- 所有面向玩家的字符串走翻译键 `PFD_*`，新增 `Languages/ChineseSimplified (简体中文)/Keyed/PathfindDiagnostic.xml` 与 `Languages/English/Keyed/PathfindDiagnostic.xml`。
- Def 注册：在 `Defs/ThingDefs_Buildings/DesignationCategoryDef.xml` 的 `OmniCrafter_Category.specialDesignatorClasses` 中追加 `FullyAutomaticOmniCrafter.Designator_PathfindDiagnostic`。

## 6. 改动文件清单

- 新增 `Source/FullyAutomaticOmniCrafter/PathfindDiagnosticController.cs`：模式/阶段枚举、控制器、计算与绘制、结果面板。
- 新增 `Source/FullyAutomaticOmniCrafter/Designator_PathfindDiagnostic.cs`：建筑菜单入口与四模式 FloatMenu。
- 新增 `Source/FullyAutomaticOmniCrafter/GameComponent_PathfindDiagnosticGuard.cs`：新游戏清理静态状态；心跳失联时释放路径。
- 修改 `Source/FullyAutomaticOmniCrafter/OmniPhantomWall2.cs`：把原 `CanPawnPassInstance` 方法体迁移到静态 `CanPawnPassWithSettings(Pawn, OmniPhantomWall2_PassabilitySettings)`，实例方法转调静态方法（判定条件不变）。
- 修改 `Source/FullyAutomaticOmniCrafter/FullyAutomaticOmniCrafter.csproj`：加入上述三个 `.cs` 的 `<Compile Include>`。
- 修改 `Defs/ThingDefs_Buildings/DesignationCategoryDef.xml`：声明新 Designator。
- 新增中英本地化文件。
- 不修改现有 `Designator_PhantomWall2Passability.cs`、`PathFinder`/`Targeter` 等原版类，不打 Harmony 补丁。

## 7. 验证计划

- `dotnet build -c Debug` 与 `dotnet build -c Debug17` 均需 0 Error。
- 进入游戏后在“超维科技”建筑分类应看到“寻路诊断”图标；点击弹出五种模式。
- 单 Pawn：选一个殖民者/任意动物/敌人 → 点空地、障碍后、被幻影墙隔开处、被墙隔开处；检查路径线、可达/不可达状态、耗费/节点/耗时、右键退出后路径消失。
- 批量原版多选：先用原版框选/多选多个 Pawn，再点工具“原版多选”，选目标格，确认同一帧出现全部 Pawn 的路径与逐行结果，并继续点第二个目标格（批次不变，旧路径被替换）。
- 批量光标累积：点选多个 Pawn（左键加/减）、主键盘 Enter 或小键盘 Enter（或绑定的确认键）后选格；出结果后继续选下一个目标格；右键/Esc 任意阶段取消后无残留、无报错。
- 批量混合：原版选中一部分 → 混合模式 → 光标增删 → Enter（主/小键盘均可）→ 选格 → 结果后继续选格。
- 放行规则诊断：选殖民者 → 应仅列单项“允许殖民者”，预设含默认/允许所有/允许友方/仅殖民者/猎场模式等；选敌方人类 → 仅“允许敌对单位”；选玩家动物/宠物/机械/实体/树精/虫族检查各自对应规则；选访客类人检查多项可放行规则；构造（或使用存档中）敌对囚犯确认显示“允许敌对单位 + 对应囚犯规则”的组合；再次点击其他 Pawn 面板刷新，右键/Esc 退出，且任何墙体的规则、Pawn 状态均未改变。
- 回归：执行诊断前后被诊断 Pawn 的当前 Job、目标、路径线、选中状态不变；工具退出后没有白色路径残留。
