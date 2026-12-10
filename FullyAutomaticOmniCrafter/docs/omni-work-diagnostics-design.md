# 万能工作站工作诊断工具设计方案

> 状态：设计已定稿，待实现（本文档不涉及代码修改）
> 适用版本：RimWorld 1.6 / 1.7
> 关联源码：`Source/FullyAutomaticOmniCrafter/OmniWorkstation.cs`（行号以当前工作区为准）

## 1. 背景

万能工作站的调度模型是「被动唤醒」：`MapComponent_OmniWorkstation` 只负责租用并唤醒代理，具体 Job 由代理下一次原版思考自行选择（`WakeProxyForVanillaSearch`，`OmniWorkstation.cs:3774`；注释见 `3817-3819`）。调度器本身**不调用任何 WorkGiver，也不枚举具体工作目标**。

这个设计带来一个可观测性问题：当「工作明明存在、代理却没去做」时，玩家和开发者都无法回答下面几个问题：

- 地图上现在到底有哪些待办工作？
- 这些工作分别由哪个 WorkGiver 负责？
- 它们是「不存在」，还是「存在但被过滤掉了」（工作站筛选、工作范围、可达性、预约、没有工作站覆盖）？
- 代理为什么没被派过去？

为此需要一个只读诊断工具：**列出当前地图上所有可被原版工作系统识别的工作，并在地图上标出它们的位置**。它必须独立于代理池、独立于工作站筛选，哪怕所有代理都在忙、或者工作全部在工作站范围之外，也能看到。

## 2. 设计目标与非目标

### 2.1 目标

1. 打开面板后，列出**当前地图上所有可被原版 WorkGiver 识别为「有工作」的目标**（Thing 或格子）。
2. 面板列表显示工作内容（工作类型、WorkGiver、目标、坐标、距离），点击某一行可以把镜头移到目标，并在目标格上显示一个与「原版指示蒸汽间歇泉」相同的箭头。
3. 地图上叠加一层**单色**覆盖层，标出所有有工作的格子。
4. 面板打开期间**持续侦听**：立即扫一次，之后每 10 秒自动重扫，另有手动「重新扫描」按钮。
5. 诊断工具**不争用代理**、不占代理上限、不影响调度器；代理全部用尽时依然可用。
6. 1.6 / 1.7 双版本可用。

### 2.2 非目标

- 不修复工作本身；只观察。
- 不替代原版「工作」面板；不做工作优先级编辑。
- 不保证结果与「某个代理此刻会接哪个 Job」逐条一致——诊断工具刻意绕过了代理侧过滤，见第 3 节。

## 3. 「所有工作」的边界

### 3.1 扫描层不做的事

诊断扫描**不调用** `JobGiver_Work.PawnCanUseWorkGiver`，也**不读取** `pawn.workSettings`。逐项对照：

| 过滤点 | 原版位置 | 诊断工具 |
|---|---|---|
| `IsColonist` / `IsColonyMech` / `IsColonySubhuman` | `JobGiver_Work.PawnCanUseWorkGiver` | 跳过 |
| `WorkTagIsDisabled`（意识形态、特性禁用） | 同上 | 跳过 |
| `WorkTypeIsDisabled`（`pawn.workSettings` 优先级为 0） | 同上 | 跳过 |
| `MissingRequiredCapacity` | 同上 | 跳过 |
| 工作站筛选投影（`ApplyStationWorkSettings` 写入的 `priorities`） | 本项目 `OmniWorkstation.cs:3849` | 不读 |
| 工作站工作范围（`Covers` / `Area_OmniWorkstation`） | 本项目调度层 | 不按范围过滤，只作为行标记 |
| 可达性（`CanReach`） | `JobGiver_Work` 的 `scanCells` 内 | 不预先过滤，只作为行标记 |

因此扫描结果表示的是「**原版工作系统视角下，这张地图上有什么可做的事**」，而不是「工作站的代理现在会做什么」。

### 3.2 列表标记维度

每一行额外计算并显示下列标记，用来解释「为什么没被做」：

- `范围外`：目标格不在打开面板的那台工作站的 `Covers` 范围内；
- `筛选关闭`：该 WorkGiver 对应的 `WorkTypeDef` 在这台工作站上被禁用（按 `station.AllowsWorkType` 判断）；
- `不可达`：用户点中该行时，对该目标调用一次 `pawn.CanReach(...)`，结果缓存；
- `已被预约`：`map.reservationManager.IsReservedByAnyoneOf(target, probe)`；
- `无工作站覆盖`：整张地图没有任何一台 `Operational` 的工作站能 `Covers` 该格。

这些标记全部是**行级惰性计算或轻量查询**，不参与扫描循环的候选过滤。

### 3.3 绕不开的 giver 内部过滤

`PotentialWorkThingsGlobal` / `PotentialWorkCellsGlobal` 是每个 WorkGiver 自己的实现，其中一部分在返回候选**之前**就做了过滤，例如：

- `WorkGiver_Grower.PotentialWorkCellsGlobal` 内部对 `Building_PlantGrower` 与 `Zone_Growing` 调 `CanReach`；
- 个别第三方 WorkGiver 可能在 `Potential*` 内做自定义筛选。

诊断工具无法在不重写每个 giver 的前提下绕过这些内部过滤。文档与面板中会明确：**结果 = 原版 WorkGiver 自己认为「有候选」的集合**，这已经是现有 API 能给出的最全视图。

## 4. 总体架构

新增三个文件（均为 `Source/FullyAutomaticOmniCrafter/` 下、需加入 `.csproj`）：

| 文件 | 职责 |
|---|---|
| `OmniWorkDiagnostics.cs` | 扫描状态机、诊断探针生命周期、结果缓存、持续重扫 |
| `OmniWorkDiagnosticsOverlay.cs` | `ICellBoolGiver` 实现，单色逐格覆盖层 |
| `Window_OmniWorkDiagnostics.cs` | 诊断面板 UI |

对现有 `OmniWorkstation.cs` 只做四处接线：

1. `Building_OmniWorkstation.GetGizmos()` 增加「工作诊断」按钮；
2. `MapComponent_OmniWorkstation.MapComponentTick()` 调 `Diagnostics.Tick()`；
3. `MapComponent_OmniWorkstation` 新增 `MapComponentUpdate()` override，驱动覆盖层与箭头；
4. `MapComponent_OmniWorkstation` 增加一个 `Diagnostics` 实例字段（惰性创建）。

**不修改** `GameComponent_OmniWorkProxyRegistry`、`TryGetNextIdleProxy`、`ReclaimIdleProxies`、`RefreshProxyState` 中的任何代码——专用探针不在代理池里，调度器不需要认识它。

## 5. 诊断探针

### 5.1 为什么不用池内代理

借用池内代理在「持续侦听」前提下有三个硬伤：

1. 面板打开期间长期占一个代理名额，玩家可用代理数 -1；
2. 代理全部在忙时诊断工具恰好不可用，而这正是最需要它的时候；
3. 需要在 `RefreshProxyState` / `TryGetNextIdleProxy` / `ReclaimIdleProxies` 三处调度核心路径加排除，风险高。

### 5.2 生成与清理

诊断探针使用与真实代理相同的 `FAOC_OmniWorkProxy` kindDef 生成，但**不注册进** `GameComponent_OmniWorkProxyRegistry`。

关键依据：`OmniWorkProxyUtility.IsProxy(pawn)` 只判断 `pawn.kindDef == FAOC_OmniWorkProxy`（`OmniWorkstation.cs:1382`），不查 registry。因此探针自动获得下列补丁保护：

| 补丁 | 对探针的效果 |
|---|---|
| `Patch_OmniWorkProxy_FreezeWhenInactive` | `IsActive == false` 时整个 `Pawn.Tick` 被跳过，原版 AI 不会驱动它 |
| `Patch_OmniWorkProxy_HideMapDraw` | 不绘制身体与装备 |
| `Patch_MapPawns_RegisterPawn` 前缀 | 从 `MapPawns` 列表移出，不进入殖民者/警报面板 |
| `Patch_OmniWorkProxy_BlockSocialInteraction` | 不参与社交 |

生成参数与 `CreateProxy`（`OmniWorkstation.cs:3343`）保持一致，避免产生亲属关系：

```csharp
Pawn probe = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
    OmniWorkstationDefOf.FAOC_OmniWorkProxy, Faction.OfPlayer,
    canGeneratePawnRelations: false,
    colonistRelationChanceFactor: 0f,
    relationWithExtraPawnChanceFactor: 0f));
PrepareProxy(probe);                       // 复用 OmniWorkstation.cs:3377 的私有方法
GenSpawn.Spawn(probe, station.Position, map, Rot4.South);
```

注意：

- `PrepareProxy` 会 `EnableAndInitializeIfNotAlreadyInitialized` 工作设置并 `DeRegisterPawn`；探针需要 `workSettings` 存在（部分 WorkGiver 会读它），所以这一步是必要的；
- 探针**不**加入 `sleepingProxies`，也**不**调 `registry.Register`；
- `PrepareProxy` 是 `MapComponent_OmniWorkstation` 的私有方法，诊断类需要以 `internal` 方式访问：实现时把它改成 `internal`，或把探针创建逻辑放进 `MapComponent_OmniWorkstation` 的一个 `internal` 方法里。

### 5.3 生命周期

```
打开面板（Window 构造不生成东西）
  → 在 MapComponentTick 阶段创建探针（OnGUI 阶段禁止 spawn）
  → 立即启动第一轮全量扫描

扫描期间每 tick
  → 探针已销毁（袭击、第三方删除、地图卸载）→ 立即重建并重扫
  → 探针所在图 != 面板所属图 → 销毁探针、清空结果

关闭面板 / 切换地图 / 面板所属地图被移除
  → probe.Destroy(DestroyMode.Vanish)
  → 清空结果、覆盖层 SetDirty
```

探针位置固定在「打开面板的那台工作站」的建筑格，与真实代理出舱位置一致。面板顶部显示「扫描原点：工作站 @ (x,z)」；换一台工作站打开面板即可换原点。

### 5.4 存档边界

用户已明确接受「读档后多一个代理」。实际行为：

- 面板开着存档时，探针作为地图上的 Pawn 会被写进存档；
- 读档时 `RecoverExistingThings`（`OmniWorkstation.cs:2698`）会遍历 `ThingRequestGroup.Pawn`，把未登记但 `IsProxy` 的探针当普通代理收养（`PrepareProxy` + `Register` + `PutProxyToSleep`），于是多出一个池代理；
- 下一个维护周期 `EnsureProxyCount` 会按 `configuredProxyCount` 回收多余的空闲代理（`OmniWorkstation.cs:2877`），休眠舱中的探针 `issuedJob == null`，通常会被自动销毁。若玩家把代理上限调到很大，它可能长期留下。

结论：**接受**，不做 Hediff 标记，不改 `RecoverExistingThings`。这是本方案唯一的「不完美边界」，已在用户确认范围内。

## 6. 扫描引擎

### 6.1 giver 全集

```
foreach WorkTypeDef in OmniWorkCatalog.WorkTypes:
    foreach WorkGiverDef in workType.workGiversByPriority:
        yield giver
foreach WorkGiverDef in OmniWorkCatalog.UnclassifiedWorkGivers:
    yield giver
```

`OmniWorkCatalog`（`OmniWorkstation.cs:816`）已完成排序与去重，直接复用，避免每次扫描重新反射/排序。

`WorkGiverDef.Worker` 是惰性单例，扫描时直接取用，不重复 `Activator.CreateInstance`。

### 6.2 单 giver 扫描流程

```csharp
WorkGiver giver = def.Worker;
if (giver == null) continue;
if (giver.ShouldSkip(probe)) continue;   // 仅用于「当前没有任何候选」的快速排除

if (def.scanThings)
{
    ThingRequest request = giver.PotentialWorkThingRequest;
    foreach (Thing thing in giver.PotentialWorkThingsGlobal(probe)
                             ?? SafeThingsMatching(map, request))
    {
        if (thing == null || thing.Destroyed) continue;
        if (!giver.HasJobOnThing(probe, thing)) continue;
        AddEntry(def, thing, thing.Position);
    }
}

if (def.scanCells)
{
    foreach (IntVec3 cell in giver.PotentialWorkCellsGlobal(probe))
    {
        if (!cell.InBounds(map)) continue;
        if (!giver.HasJobOnCell(probe, cell)) continue;
        AddEntry(def, null, cell);
    }
}
```

要点：

- `ShouldSkip` 保留。它的语义是「这次没有可做的事」（例如 `WorkGiver_Haul.ShouldSkip` 检查 `listerHaulables` 是否为空），不是「这个 pawn 不能做」。保留它可以省掉大量空 giver 的候选枚举，且不会隐藏「存在但被代理过滤」的工作。
- `SafeThingsMatching` 是防护封装：`ThingRequest.Group == Undefined && SingleDef == null` 时直接返回空，避免原版 `ListerThings.ThingsMatching` 抛 `InvalidOperationException`（`ListerThings.cs` 对 `Undefined` 显式抛异常）。
- `HasJobOnThing` / `HasJobOnCell` 是判定入口，**不调用** `JobOnThing` / `JobOnCell`（除了基类默认实现本身：`WorkGiver_Scanner.HasJobOnThing => JobOnThing != null`）。这意味着对没有覆写 `HasJobOnThing` 的 giver，实际执行的就是它的 `JobOnThing`。这是无法回避的，见 6.4。
- 不检查 `IsForbidden`。原版 `JobGiver_Work` 的 validator 会排除禁用的 Thing；诊断工具要看「所有」，因此**保留**禁用目标，并在行上标记（预留 `已禁用` 标记，与 `已被预约` 并列）。
- 不去重同一目标被多个 giver 命中：列表保留多条（这正是诊断价值），覆盖层按格去重。

### 6.3 候选枚举与防护

`PotentialWorkCellsGlobal` 对 `WorkGiver_Grower` 这类 giver 可能返回数千格（全图农田、种植区）。为控制内存与分帧：

1. 进入一个 giver 时，把它的候选 **惰性枚举**，直接边枚举边判定；不预先 `ToList()`。
2. 每处理 N 个候选（例如 64 个）检查一次 `Stopwatch` 预算；超预算则保存「当前 giver 索引 + 当前枚举器」并结束本 tick。
3. C# 的 `IEnumerable<IntVec3>` 枚举器可以跨 tick 持有（多数 giver 返回 `List` 的枚举器或 iterator），但 iterator 持有局部状态，跨 tick 是安全的；若实现时发现某个 giver 返回的枚举器不可重入/不可暂停，退化为「本 giver 一次性处理完，只在这个 giver 上允许超预算」，并在性能日志中记录。
4. 单次扫描的硬上限（防御第三方 giver 返回无限序列）：
   - 每个 giver 最多处理 `MaxCandidatesPerGiver = 20000` 个候选；
   - 整轮扫描最多处理 `MaxCandidatesPerScan = 200000` 个候选；
   - 达到上限时终止本轮并在面板上显示「已截断」。

### 6.4 副作用清单

必须在文档与代码注释中如实记录：

| 调用 | 可能的副作用 | 规避 |
|---|---|---|
| `giver.HasJobOnThing`（基类默认） | 内部调 `JobOnThing`，可能建 Job、搜索存储、写 bill 计时 | 无法完全规避；探针 Job 不执行，副作用局限在 giver 内部写入；10 秒一次可接受 |
| `WorkGiver_DoBill.HasJobOnThing` | 项目/原版已覆写为轻量版本，不写 `bill.nextTickToSearchForIngredients` | 天然规避 |
| `WorkGiver_Haul.JobOnThing` | `HaulToStorageJob` 做存储格搜索（昂贵） | 分帧 + 每 10 秒一次；必要时后续给 Haul 加轻量预判 |
| `WorkGiver_Grower.PotentialWorkCellsGlobal` | 内部 `CanReach` 过滤 | 绕不开，如实说明 |
| `PotentialWorkThingsGlobal`（Haulables/Mineables） | 每次调用重建列表（分配） | 分帧；不缓存跨 giver 复用（列表内容会变） |

不在扫描中调用任何 `JobDriver`、不 `StartJob`、不 `Reserve`、不修改地图状态。

### 6.5 分帧

- 每 tick 预算：`1 ms`（`Stopwatch.GetTimestamp()` 差值换算）；
- 预算耗尽即挂起，下一 tick 继续；
- 一轮扫描完成后：`overlay.SetDirty()`、`lastScanTick = CurrentTick`、`nextRescanTick = CurrentTick + 600`；
- 扫描期间旧结果继续显示（列表与覆盖层都不清空），避免闪烁；
- 若一轮扫描超过 `MaxScanTicks = 3000`（约 50 秒游戏时间）仍未完成，强制中止并在面板显示「扫描超时」，下个周期重来。

### 6.6 持续侦听

- 面板打开 → `StartScan(immediate: true)`；
- `nextRescanTick` 到达 → 自动重扫；
- 「重新扫描」按钮 → 立即 `StartScan`；
- 暂停游戏时（`TickManager.IsPaused`）不推进扫描，避免暂停界面下卡顿；恢复后继续；
- 不引入地图变更脏标记：10 秒全量重扫足够，且实现简单、不会漏事件。

### 6.7 结果有效性

扫描结果只在「同一张地图 + 同一台工作站 + 同一探针」下有效。切换地图、工作站被拆除、探针重建时，清空结果并立即重扫。

### 6.8 结果模型

```csharp
internal sealed class OmniWorkDiagnosticsEntry
{
    public WorkGiverDef Giver;
    public WorkTypeDef WorkType;      // 可为 null（未分类）
    public Thing Thing;               // scanCells 时为 null
    public IntVec3 Cell;
    public bool IsCell;
    public int Distance;              // 与探针的曼哈顿距离，排序用
    // 行级惰性标记（不在扫描时计算）
    public bool? Reachable;           // null = 未计算
    public bool OutOfRange;
    public bool WorkTypeDisabled;
    public bool Reserved;
    public bool Forbidden;
    public bool NoStationCovers;
}
```

覆盖层只关心 `Cell` 集合，用 `HashSet<int>`（`map.cellIndices.CellToIndex`）去重；面板列表用 `List<OmniWorkDiagnosticsEntry>`。

排序：按 `WorkType.naturalPriority` 降序、`Giver.priorityInType` 降序、距离升序。与 `OmniWorkCatalog` 的排序一致，玩家看到的顺序接近原版工作优先级。

## 7. 覆盖层

`OmniWorkDiagnosticsOverlay : ICellBoolGiver`：

```csharp
public Color Color => new Color(0.25f, 0.85f, 1f);   // 材质基色（青色）
public bool GetCellBool(int index) => workCellIndices.Contains(index);
public Color GetCellExtraColor(int index) => Color.white;  // 恒白 → 不启用 vertex colors
```

- `CellBoolDrawer` 用 `new CellBoolDrawer(this, map.Size.x, map.Size.z, 0.33f)` 构造；
- 每帧在 `MapComponentUpdate()` 中：`if (visible) { drawer.MarkForDraw(); drawer.CellBoolDrawerUpdate(); }`；
- 结果集变化后调 `drawer.SetDirty()`，让 `RegenerateMesh` 重建网格；
- `y = AltitudeLayer.MapDataOverlay.AltitudeFor()` 由 `CellBoolDrawer` 内部处理，与温度覆盖层同层；
- 单色意味着所有工作格同色；`GetCellExtraColor` 恒白，`RegenerateMesh` 的 `careAboutVertexColors` 永远为 false，省掉逐格取色。

为什么仿 `MapTemperature` 而不是 `SectionLayer_Zones`：`CellBoolDrawer` 是原版公开 API、按格布尔值工作、自动处理网格重建与材质，最贴合「哪些格子有工作」；`SectionLayer` 是 section 级网格，且 `SectionLayer_Zones` 是 `internal`。

## 8. 箭头与跳转

### 8.1 跳转

```csharp
CameraJumper.TryJump(new GlobalTargetInfo(cell, map), CameraJumper.MovementMode.Pan);
```

或简写 `CameraJumper.TryJump(cell, map)`。跨图时 `TryJump` 会切 `Find.CurrentMap` 并播放 `SoundDefOf.MapSelected`。

### 8.2 箭头

与原版「指示蒸汽间歇泉」完全一致：`PlaceWorker_OnSteamGeyser.DrawMouseAttachments` 遍历 `listerThings.ThingsOfDef(ThingDefOf.SteamGeyser)` 并逐个 `TargetHighlighter.Highlight(...)`。

诊断工具只对**当前选中行**登记：

```csharp
// MapComponentUpdate() 中，每帧
if (selected != null && map == Find.CurrentMap)
    TargetHighlighter.Highlight(new GlobalTargetInfo(selected.Cell, map));
```

注意时序：

- `Root_Play.Update` 先调 `TargetHighlighter.TargetHighlighterUpdate()`（绘制上一帧登记的箭头），再调 `Current.Game.UpdatePlay()`；
- `MapComponentUpdate` 属于 `Game.UpdatePlay → Map.MapUpdate`，因此在 `MapComponentUpdate` 里登记的位置会在**下一帧**绘制；
- 只要每帧都登记，视觉上箭头连续稳定，无闪烁；
- 原版 `PlaceWorker.DrawMouseAttachments` 在 OnGUI 阶段登记，同样是在 `TargetHighlighterUpdate` 之后，行为一致。

必须每帧登记，否则 `TargetHighlighterUpdate` 末尾清空 `arrowPositions`，箭头只闪一帧。

## 9. 面板

`Window_OmniWorkDiagnostics` 沿用 `Window_OmniWorkJournal` 的窗口惯例：

```csharp
public override Vector2 InitialSize => new Vector2(760f, 520f);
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
```

位置与尺寸从 `OmniCrafterSettings` 读取（新增 `omniWorkDiagnosticsX/Y/Width/Height`），拖动结束后 `PersistRect` + `OmniCrafterMod.Instance.WriteSettings()`。

布局：

```
┌────────────────────────────────────────────────────────────┐
│ 工作诊断    扫描原点：工作站 @ (102, 88)    [重新扫描] [×] │
│ 状态：上次扫描 12:34:56 · 128 项 · 覆盖 96 格 · 无截断      │
├────────────────────────────────────────────────────────────┤
│ 工作类型    WorkGiver          目标              距离  标记 │
│ 建造        WorkGiver_Construct 墙(蓝图)         12   范围外│
│ 种植        WorkGiver_Grower   种植区(12,40)     30        │
│ 搬运        WorkGiver_Haul      钢铁 x35         8    已预约│
│ …                                                          │
└────────────────────────────────────────────────────────────┘
```

交互：

- 单击行：选中 → `CameraJumper.TryJump` + 箭头；同时惰性计算 `Reachable`（一次 `CanReach`）；
- 双击行：若目标是 `Thing` 且有 `Inspect`，打开原版 inspect 面板；
- 表头点击排序（工作类型 / 距离）；
- 列表虚拟化绘制（同 Journal：`scrollPosition` + `viewTop/viewBottom`，行高 26）；
- 每 30 帧 `RefreshRows()` 重建可见行缓存（不重扫）。

## 10. 代码接线点

### 10.1 `Building_OmniWorkstation.GetGizmos()`

在「工作日志」按钮之后新增：

```csharp
yield return new Command_Action
{
    defaultLabel = "OmniWorkstation_Diagnostics".Translate(),
    defaultDesc = "OmniWorkstation_DiagnosticsDesc".Translate(),
    icon = TexButton.Search,
    action = () => Find.WindowStack.Add(new Window_OmniWorkDiagnostics(this))
};
```

### 10.2 `MapComponent_OmniWorkstation`

新增字段：

```csharp
internal OmniWorkDiagnostics Diagnostics { get; private set; }
```

`MapComponentTick()` 开头（`proxiesRecovered` 之后、维护分支之前）：

```csharp
Diagnostics ??= new OmniWorkDiagnostics(this);
Diagnostics.Tick();
```

新增 override：

```csharp
public override void MapComponentUpdate()
{
    base.MapComponentUpdate();
    Diagnostics?.UpdateDraw();
}
```

### 10.3 `OmniWorkDiagnostics`

对外接口：

```csharp
internal sealed class OmniWorkDiagnostics
{
    public OmniWorkDiagnostics(MapComponent_OmniWorkstation owner);
    public void Tick();                 // 推进扫描状态机、管理探针、处理重扫
    public void UpdateDraw();           // 每帧：覆盖层 MarkForDraw/CellBoolDrawerUpdate、箭头登记
    public void Open(Building_OmniWorkstation station);   // 面板打开时调用
    public void Close();                // 面板关闭时调用
    public IReadOnlyList<OmniWorkDiagnosticsEntry> Entries { get; }
    public string StatusText { get; }
    public void ForceRescan();
}
```

### 10.4 项目文件

把三个新 `.cs` 加入 `Source/FullyAutomaticOmniCrafter/FullyAutomaticOmniCrafter.csproj` 的 `<Compile Include=... />` 列表（Debug 与 Debug17 共用同一 csproj 时只需加一次；若两个版本各自有 csproj，则两个都要加）。

## 11. 性能预算与实测计划

| 项 | 预算 | 说明 |
|---|---|---|
| 扫描 | 1 ms/tick | `Stopwatch` 实测，超出即挂起 |
| 自动重扫 | 600 tick | 10 秒游戏时间 |
| 候选上限 | 20000/giver，200000/轮 | 防第三方无限序列 |
| 覆盖层网格重建 | 仅在结果变化时 | `SetDirty()` 后 `CellBoolDrawer` 自己限定 16383 格/mesh |
| 箭头 | 1 个位置/帧 | `TargetHighlighter` 静态列表，无分配 |

实测计划：

1. 大地图（300x300）+ 100 个待办工作：记录一轮扫描的 tick 数与峰值耗时；
2. 1000 格种植区：验证分帧与截断；
3. 打开面板 5 分钟：观察 GC 与帧时间；
4. 对比关闭面板后的基线。

## 12. 兼容性

- 1.6 与 1.7 的 `WorkGiver_Scanner` / `JobGiver_Work` / `WorkGiverDef` / `CellBoolDrawer` / `TargetHighlighter` / `CameraJumper` 已核对一致（`WorkGiver_Scanner` 在 1.7 仅多两个 virtual 方法，不影响调用）；
- 不引用任何 1.7 独占 API；
- `FAOC_OmniWorkProxy` 的 kindDef 名与 `OmniProxyUtility.IsProxy` 在两个版本一致；
- 第三方 WorkGiver：只要它继承 `WorkGiver_Scanner` 并实现 `PotentialWork*` / `HasJobOn*`，就会自动被扫描到；不继承的 `WorkGiver` 只有 `NonScanJob`，诊断工具会跳过并在日志中记录一次（不显示在列表里）。

## 13. i18n key

在 `Languages/ChineseSimplified (简体中文)/Keyed/OmniWorkstation.xml` 与 `Languages/English/Keyed/OmniWorkstation.xml` 新增：

| Key | 中文 | English |
|---|---|---|
| `OmniWorkstation_Diagnostics` | 工作诊断 | Work diagnostics |
| `OmniWorkstation_DiagnosticsDesc` | 查看当前地图上所有可识别的待办工作 | Inspect all detectable pending work on this map |
| `OmniWorkstation_DiagnosticsTitle` | 工作诊断 | Work diagnostics |
| `OmniWorkstation_DiagnosticsRescan` | 重新扫描 | Rescan |
| `OmniWorkstation_DiagnosticsOrigin` | 扫描原点：{0} | Scan origin: {0} |
| `OmniWorkstation_DiagnosticsStatus` | 上次扫描 {0} · {1} 项 · 覆盖 {2} 格 | Last scan {0} · {1} entries · {2} cells |
| `OmniWorkstation_DiagnosticsScanning` | 扫描中… | Scanning… |
| `OmniWorkstation_DiagnosticsTruncated` | 已截断 | Truncated |
| `OmniWorkstation_DiagnosticsOutOfRange` | 范围外 | Out of range |
| `OmniWorkstation_DiagnosticsFiltered` | 筛选关闭 | Filtered |
| `OmniWorkstation_DiagnosticsUnreachable` | 不可达 | Unreachable |
| `OmniWorkstation_DiagnosticsReserved` | 已预约 | Reserved |
| `OmniWorkstation_DiagnosticsForbidden` | 已禁用 | Forbidden |
| `OmniWorkstation_DiagnosticsNoStation` | 无工作站覆盖 | No station covers |
| `OmniWorkstation_DiagnosticsNoWork` | 当前没有可识别的工作 | No detectable work |
| `OmniWorkstation_DiagnosticsProbeLost` | 诊断探针已丢失，正在重建 | Probe lost, rebuilding |
| `OmniWorkstation_DiagnosticsUnclassified` | 未分类 | Unclassified |

## 14. 测试计划

1. 空地图：打开面板显示「当前没有可识别的工作」，无异常；
2. 有工作地图：列表条目数与覆盖格子数合理；点击行跳转与箭头正确；
3. 工作站范围外的工作：行标记「范围外」，仍被列出；
4. 工作站筛选关闭的工作：行标记「筛选关闭」，仍被列出；
5. 代理全部在忙：诊断工具仍能扫描（探针不在池内）；
6. 探针被杀：下一 tick 自动重建并重扫；
7. 切换地图：探针销毁、结果清空、新图重扫；
8. 面板开着存档 → 读档：不崩溃；如出现多一个代理，确认下一维护周期被回收（或按用户接受保留）；
9. 1.6 / 1.7 双版本 `dotnet build -c Debug` 与 `-c Debug17` 均通过；
10. 性能：1000 格种植区下打开面板 5 分钟，帧时间无明显劣化。

## 15. 附录 A：新建工作站不立即派发工作的缺陷分析

> 本节只做分析，不在本次改动范围内。

### 15.1 现象

刚建造完成的工作站不会立即让代理开始工作；手动把工作站 Gizmo 上的「自动工作」开关关掉再打开，代理才开始工作。

### 15.2 根因

`MapComponentTick` 的泵步在「没有空闲代理」时会把这个工作站打入深睡：

```csharp
// OmniWorkstation.cs:2514-2522
if (!TryGetNextIdleProxy(out ProxyRecord record, deferSleep: true))
{
    stationRuntime.nextSearchTick = int.MaxValue;   // ← 单向门
    nextPumpTick = tick + IdlePumpFallbackInterval;
    searchState = OmniWorkSearchState.NoIdleProxy;
    return;
}
```

而 `EnsureProxyCount` 在维护周期补建代理后，只调用了 `WakePumpNow()`：

```csharp
// OmniWorkstation.cs:2866-2873
while (proxies.Count < wanted && created < MaxProxyCreatesPerAssignment) { ... }
if (created > 0) WakePumpNow();   // ← 只唤醒泵，不重置任何工作站的 nextSearchTick
```

`WakePumpNow()` 只设置全局的 `nextPumpTick`（`OmniWorkstation.cs:2095`），**不会**重置各工作站的 `StationRuntime.nextSearchTick`。

于是泵被唤醒后，`TryGetNextDueStation` 看到的仍是 `nextSearchTick == int.MaxValue`：

```csharp
// OmniWorkstation.cs:3724-3732
if (runtime.nextSearchTick == int.MaxValue && IsDeadProbe(runtime.probePawn))
{
    ...ResetStationSearchState(runtime, tick);
}
if (runtime.nextSearchTick < earliestTick) earliestTick = runtime.nextSearchTick;
if (runtime.nextSearchTick > tick) continue;   // ← 永久跳过
```

唯一的兜底 `IsDeadProbe(runtime.probePawn)` 在 `probePawn == null` 时返回 `false`（`OmniWorkstation.cs:3743`），而被 `NoIdleProxy` 打入深睡的站恰好 `probePending == false`、`probePawn == null`，兜底不生效。

结果：泵每 60 tick 醒来一次，`earliestTick == int.MaxValue`，`nextPumpTick = tick + 60`，无限空转，该站永远不再被派发。

### 15.3 触发条件

满足任一即可触发：

1. 新地图第一次建站，且建站时 `proxies` 还是空的（`EnsureProxyCount` 尚未在维护周期补建代理）；
2. 建站时所有代理都在忙（`TryGetNextIdleProxy` 返回 false）；
3. 建站后第一次派发之前，代理被第三方删除/吞掉，池暂时为空。

条件 1 最常见：新开档 → 建站 → 第一次泵步抢在维护周期之前执行。

### 15.4 为什么「关掉再打开」能恢复

`Command_Toggle` 的 `toggleAction` 无论开还是关都会调用 `NotifyConfigurationChanged(this)`（`OmniWorkstation.cs:459-463`），而它包含：

```csharp
// OmniWorkstation.cs:2036-2043
StationRuntime runtime = GetOrCreateStationRuntime(station);
RebuildWorkArea(runtime);
runtime.probePending = false;
runtime.probePawn = null;
ResetStationSearchState(runtime, CurrentTick);   // ← 把 nextSearchTick 从 int.MaxValue 拉回
OmniWorkProxyEntryAuthorization.Invalidate(map);
WakePumpNow();
```

`ResetStationSearchState` 把 `nextSearchTick` 设为当前 tick（`OmniWorkstation.cs:2089`），单向门解除，泵下一次执行即可派发。

### 15.5 修复建议（三选一，按侵入性排序）

**方案 A（推荐，最小改动）**：`NoIdleProxy` 分支不要把站打入 `int.MaxValue`，改为短退避：

```csharp
stationRuntime.nextSearchTick = tick + IdlePumpFallbackInterval;
```

这样代理一旦可用，最多 60 tick 后自动重试；与同分支已有的 `nextPumpTick = tick + IdlePumpFallbackInterval` 语义一致，也符合注释里「保留固定重试周期」的意图。代价是该站每 60 tick 被选中一次（`TryGetNextDueStation` 开销极小）。

**方案 B（精确）**：`EnsureProxyCount` 补建代理成功后，只重置「开着的、未在探路、且被 `int.MaxValue` 锁死」的站。注意必须显式跳过 `!Operational` 的站——`EnsureProxyCount` 遍历的是全量 `stations`，而补建可能是由另一台开着的工作站触发的：

```csharp
if (created > 0)
{
    for (int i = 0; i < stations.Count; i++)
    {
        Building_OmniWorkstation station = stations[i];
        if (station == null || !station.Operational) continue;   // 未开启「自动工作」的站不碰
        StationRuntime rt = GetOrCreateStationRuntime(station);
        if (!rt.probePending && rt.nextSearchTick == int.MaxValue)
            ResetStationSearchState(rt, CurrentTick);
    }
    WakePumpNow();
}
```

**方案 C（兜底）**：在 `TryGetNextDueStation` 的兜底条件里补上「无探针 / 死探针」的情形：

```csharp
if (runtime.nextSearchTick == int.MaxValue &&
    (runtime.probePawn == null || IsDeadProbe(runtime.probePawn)))
{
    runtime.probePawn = null;
    runtime.probePending = false;
    ResetStationSearchState(runtime, tick);
}
```

不能只写 `!runtime.probePending`：会出现 `probePending == true` 而 `probePawn` 已被置空的残留状态；也不能只依赖 `IsDeadProbe(probePawn)`：它对 `null` 返回 `false`（`OmniWorkstation.cs:3743`），正好漏掉被 `NoIdleProxy` 锁死、`probePawn == null` 的站。

C 最通用，但会让「代理池满时的深睡」退化为每 60 tick 重试，与 `NoIdleProxy` 的设计意图部分冲突；建议 **A + C** 或 **B**。

**方案 D（Operational 语义调整，用户要求）**：工作站只受「自动工作」开关影响，忽略电网、火灾、故障：

```csharp
/// <summary>
/// 是否处于可派发状态：只受「自动工作」开关与是否在地图上影响。
/// 刻意忽略电网开关、燃烧、故障：本 mod 建筑不需要电力，故障已由启动时
/// StripBreakdownableFromOwnDefs 全局剥离；燃烧时仍继续派发，避免整台静默停工。
/// </summary>
public bool Operational => Spawned && automationEnabled;
```

- 当前实现（`OmniWorkstation.cs:77-90`）还检查 `CompFlickable.SwitchIsOn`、`IsBurning()`、`IsBrokenDown()`；
- 新语义下：断电仍工作、着火仍工作、故障（已全局剥离）不阻止；
- 影响面：`Operational` 的全部引用点统一改为新语义——`OmniWorkstation.cs:2122`（休眠/停止判定）、`2227`（`NotifyDesignationAdded`）、`2861`（`EnsureProxyCount` 统计）、`3420`（`FirstOperationalStation`）、`3456`（回收已发 Job）、`3718`（`TryGetNextDueStation`）、`3755`（`ComputeNextPumpTick`）、`3777`（`WakeProxyForVanillaSearch`），以及 `OmniWorkProxyEntryAuthorization.cs:178`；
- 风险：着火站仍会派代理，代理可能走进火场；玩家无法再用电网开关停用工作站，只能用 Gizmo「自动工作」开关；若后续需要「临时停机」，应新增显式字段，而不是复用电源开关；
- 与 A/B/C 的关系：A/C 的 `TryGetNextDueStation` 检查仍在，只作用于 `automationEnabled == true` 的站；B 的 `!Operational` 检查同理。

**关于「开关状态」的补充（A+B+C+D 同时启用时）**：

- 新语义下 `Operational == Spawned && automationEnabled`；A 的 `NoIdleProxy` 分支与 C 的兜底 Reset 都位于 `TryGetNextDueStation` 的 `if (station == null || !station.Operational) continue;`（`OmniWorkstation.cs:3718`）**之后**，只作用于开关开着的站，不需要额外判断。
- 方案 B 是唯一需要显式补 `!station.Operational` 判断的地方（见上），否则会给关闭的站重置 `nextSearchTick` 与 `consecutiveFailures`。虽然关闭站不会被 `TryGetNextDueStation` 选中、功能上无害，但违反「关闭即冻结」的语义。
- 所有站开关关闭时，`EnsureProxyCount` 的 `operationalCount == 0` → `wanted = 0`，不会补建代理，B 的 `created > 0` 分支不会进入；只有「至少一台开着」时才会补建，但补建后仍需逐站检查 `Operational` 再决定是否重置。
- 由于 `Operational` 不再随电网/火灾/故障变化，C 的「从关到开」兜底主要由 Gizmo toggle 的 `NotifyConfigurationChanged` 覆盖；C 仍负责旧存档、探针丢失、`probePawn == null` 残留等状态。

### 15.6 验证方法

1. 新开档，先不要建站，等代理池创建完成（约 1 秒）；
2. 拆除所有工作站后重建一台，同时用 `Log.Message` 记录 `TryGetNextIdleProxy` 返回值与 `nextSearchTick`；
3. 复现后在日志中应看到 `nextSearchTick == int.MaxValue` 且 `probePawn == null`；
4. 应用方案 A 后，同一场景应在 60 tick 内派发；
5. `dotnet build -c Debug` 与 `-c Debug17` 双编译通过。

---

## 16. 实现顺序（供后续排期）

1. 新增 `OmniWorkDiagnosticsEntry` / `OmniWorkDiagnostics` 骨架，接 `MapComponentTick`，先只统计 giver 数量；
2. 实现探针生命周期与单 giver 扫描，输出到 `Log.Message` 验证候选数；
3. 实现覆盖层 `ICellBoolGiver` + `MapComponentUpdate`；
4. 实现面板与跳转、箭头；
5. 实现行级标记（范围外/筛选关闭/可达/预约/禁用/无覆盖）；
6. 分帧、截断、性能采样；
7. i18n、csproj、双版本编译；
8. 单独提交 bug 修复（方案 A 或 B）与诊断工具，避免混在一个提交里。

---

## 17. 实现记录（2026-12-10）

已按本文第 16 节交付，双版本编译通过。与设计稿的差异如下（均已在代码注释中说明）：

1. **文件合并**：覆盖层 `OmniWorkDiagnosticsOverlay` 没有单独成文件，与诊断会话 `OmniWorkDiagnostics` 同放在 `OmniWorkDiagnostics.cs`；类本身仍独立实现 `ICellBoolGiver`。窗口在 `Window_OmniWorkDiagnostics.cs`。
2. **探针出生点**：用 `CellFinder.StandableCellNear(station.Position, map, 3f)` 找附近可站立格，找不到才退回工作站格；避免工作站为 Impassable 时把探针生成在不可站立格上。
3. **OnGUI 阶段不生成/销毁 Pawn**：`BeginScan()` 可由面板按钮或 Gizmo 在 GUI 阶段触发，因此它只重置状态，探针生成交给随后的 `MapComponentTick`；`Stop()`（窗口关闭同样发生在 GUI 阶段）只置 `active=false`，探针销毁推迟到下一 tick。`MapRemoved` 是唯一允许当场销毁的路径。
4. **探针失败超时**：探针连续 10 秒无法生成时结束本轮空扫描（面板显示“没有可做的工作”），并写 `Log.ErrorOnce`，避免面板永远停在“扫描中”。
5. **探针健康检查**：`EnsureProbe` 同时检查 `Destroyed/Dead/Downed/Spawned/Map`；探针若因第三方补丁仍发生需求衰减而倒地，会在下一 tick 重建。
6. **覆盖层关闭**：`UpdateOverlay` 在会话 inactive 时把 `overlay.Enabled` 置 false 并触发 `SetDirty`，关闭面板后不会残留旧的逐格高亮。
7. **扫描预算与上限**：每 tick 1ms；单轮结果上限 20000 条，超出置 `RowsTruncated` 并在面板底部提示。

新增 i18n key：`OmniWorkstation_DiagnosticsOpen/OpenDesc/Title/Refresh/Overlay/OverlayOn/OverlayOff/Scanning/Summary/NoWork/NoStation/OutOfRange/FilterDisabled/NoCoverage/Reserved/Unreachable/Truncated`，中英文均已补齐。

