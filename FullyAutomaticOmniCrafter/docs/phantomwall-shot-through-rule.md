# 万能幻影墙「隔墙射击规则」设计文档

## 1. 目标

为二代万能幻影墙（`Building_OmniPhantomWall2`）增加一项**独立于通行规则**的每墙开关：是否允许我方射击线、光束与投射物（含曲射）穿过该墙。

- 避免殖民者使用超长射程武器隔着房间向墙外开火时，击毁墙体保护范围内的物品与建筑。
- 提供与「设置通行规则」类似的独立操作流程：进入建筑菜单工具 → 选择允许/禁止 → 点击或框选二代幻影墙应用。
- 工具激活期间用固定两色叠加层标出全图二代墙的射击规则；普通选中时在检查面板显示独立一行。
- 默认开启，旧存档缺少该字段时也按开启读取，行为与现有版本一致。

## 2. 范围与不变量

| 项目 | 行为 |
|---|---|
| 适用对象 | 仅二代万能幻影墙；一代墙无开关，继续按原逻辑允许我方穿射 |
| 默认值 | `allowFriendlyShotsThrough = true` |
| 开启 | 沿用在场的「我方射手、非我方目标」口径：我方阵营单位、炮塔、机械体、动物、被雇佣者、我方囚犯等可穿；敌方/中立永远不可穿 |
| 关闭 | 任何派系的直射弹、爆炸弹、光束与曲射（`flyOverhead`，如迫击炮）都不能穿过该墙或伤害墙后目标 |
| 曲射 | 纳入本开关控制。原版曲射不要求视线，可能仍允许下达开火指令；弹体在飞行经过禁止穿射的幻影墙格时被静默销毁，不触发落点爆炸 |
| 交互 | 逐格判定。多面墙串联时，弹道/光束在遇到的第一面「禁止穿射」墙处终止；其后的墙不再影响该次射击 |
| 生效时机 | 即时生效。已发射的直射弹在抵达被改禁止的墙格时被吞；持续光束在下一 tick 被截断，视觉、命中、点火一起停在墙处 |
| 通行规则 | 完全不变。禁射不禁走，禁走不禁射；通行设置、全局自定义预设、UI、复制/粘贴和预设摘要都不包含该开关 |
| 地图数据 | 切换该开关不触发 Region 涂色、房间/区域重建、寻路刷新；不改变 `OmniPhantomWall2_PassabilitySettings` 的字段、签名、颜色、比较和复制 |
| 持久化 | 开关直接序列化在每面二代墙上，随建筑保存/读档；不写入全局 ModSettings |

## 3. 数据与内核

### 3.1 墙体字段（`OmniPhantomWall2.cs`）

```csharp
public bool allowFriendlyShotsThrough = true;
```

- `ExposeData`：`Scribe_Values.Look(ref allowFriendlyShotsThrough, "allowFriendlyShotsThrough", true);`
- 写入方法 `SetAllowFriendlyShotsThrough(bool)`：只改这一个布尔，不调用 `ApplySettings`、`ForceRePath`、任何 Region/寻路/涂色刷新或消息提示。
- `GetShotThroughSummary()`：返回本地化的「允许我方穿过（直射 / 光束 / 曲射）」或「禁止所有射击穿过」。
- `GetInspectString` 追加独立行 `隔墙射击：{摘要}`。与原有通行摘要互不覆盖。
- `DrawExtraSelectionOverlays` 在原设计器或新设计器激活时都不再叠加旧的通行悬浮信息面板，避免遮挡新工具面板。

### 3.2 战斗判定内核（`PhantomWallCombatRules.cs`）

```csharp
internal static bool AllowsShotThrough(Thing wall)
{
    if (wall is Building_OmniPhantomWall2 wall2)
        return wall2.allowFriendlyShotsThrough;
    return wall is Building_OmniPhantomWall;
}

internal static bool MayPierceWall(Thing wall, Thing shooter, LocalTargetInfo target)
    => AllowsShotThrough(wall) && MayPierce(shooter, target);
```

- `AllowsShotThrough`：仅墙自身是否允许；一代墙恒为 `true`，二代墙读取实例字段，非幻影墙返回 `false`。
- `MayPierceWall`：墙允许 + 原有 `MayPierce(shooter, target)`（我方射手、非我方目标）同时满足才放行。
- 保留 `MayPierce(shooter, target)` 的原义和所有“我方”口径，避免改变敌我判定。

## 4. 射击链路改造

| 链路 | 位置 | 改造 |
|---|---|---|
| 通用视线 | `PhantomWallSightUtility.IsBlockingVision` | 仅当该格 edifice 允许穿射的幻影墙时视为不阻挡；禁止墙按满格建筑阻挡。`LineOfSight` / `LineOfSightToEdges` 自动继承 |
| AI 索敌 | `Patch_AttackTargetFinder_CanSee_PhantomWall` | 复用上述视线工具。遇到禁止墙时辅助判定失败，Prefix 交回原版，最终被阻挡 |
| 射击线/脱靶/瞄准 | `Patch_Verb_TryFindShootLineFromTo_PhantomWall`、`ShootLeanUtility.CellCanSeeCell` | 复用逐格视线工具；原 `CanBeSeenOverIgnoringPhantomWall` 仅忽略允许穿射的墙 |
| 掩体 | `CoverUtility.BaseBlockChance` Postfix | 只把允许穿射的幻影墙掩体值置 0；禁止墙恢复原版值（满格建筑通常 0.75） |
| 光束 | `Patch_PhantomWallBeam` 的 `LastVisibleCellThrough` | 仅跳过允许穿射的幻影墙，否则返回该格终止。视觉终点、命中格与点火位置共用此方法。 |
| 投射物路径吞弹 | `Projectile.CheckForFreeIntercept` | 墙格：满足 `MayPierceWall` 放行，否则 `Destroy(DestroyMode.Vanish)` 并标记已拦截（无爆炸、无伤害） |
| 高速弹跳格补漏 | `Projectile.CheckForFreeInterceptBetween` | 沿采样路径，每遇到幻影墙逐墙判定；允许墙继续、禁止墙立即静默销毁 |
| 落点结算 | `Projectile.ImpactSomething` | 落点为幻影墙时：`MayPierceWall` 为真保持原版；否则静默销毁。曲射和爆炸弹因此不会在禁止墙格引爆 |
| 发射时落点修正 | `Projectile.Launch` Postfix | 我方合格射击的落点压在幻影墙格时，仅跳过「允许穿射」的墙；遇到禁止穿射的墙或普通建筑就把它作为新落点并停止推进 |
| 原版命中判定 | `Projectile.CanHit` Postfix | 只有 `MayPierceWall` 为真时把墙视为不存在（`__result = false`）；其他情况保留原版结果，尤其不改写 `flyOverhead`（`HitFlags.None`）的原版判定 |

说明：

- 原版 `Projectile.TickInterval` 对所有弹（包括 `flyOverhead`）都依次调用 `CheckForFreeInterceptBetween` 与 `CheckForFreeIntercept`，所以曲射纳入同一门控，无需额外筛选曲射目标。
- 禁止穿射的幻影墙仍是无敌墙；击中它的伤害被建筑吸收，因此我方弹直接销毁不会破坏墙本身。
- 敌方/中立弹维持原有「在幻影墙格静默销毁」的行为；允许穿射的墙对我方合格射击依旧透明。
- 清理相关补丁中仅用于定位「我方弹停在墙上」的临时 `[PhantomWallDiag]` 诊断输出。

## 5. 独立设置工具与可视化

新增 `Designator_PhantomWall2ShotThrough`，并在 `Defs/ThingDefs_Buildings/DesignationCategoryDef.xml` 的 `OmniCrafter_Category / specialDesignatorClasses` 中注册（必须通过 XML，Harmony 注入晚于 Def 解析）。

- 仅接受可见、在界内的二代墙格/二代墙 Thing；一代墙不参与。
- 构造：标签、说明、图标复用现有的 `PhantomWall2DesignatorTex.IconSelectPreset`；保留原版框选音效与鼠标图标；不绑定快捷键，避免和旧通行工具冲突。
- 两个单选模式：
  - 允许我方射击穿过（直射 / 光束 / 曲射）——默认；
  - 禁止所有射击穿过。
- 点击单格/Thing 立即写入当前模式；框选批次遍历所有合法墙，逐墙写入当前模式，并提示应用到的墙数与模式名称。不切换区域更新开关，不重建区域，不调用 `ForceRePath`。
- 固定叠加层颜色（与通行规则按签名生成的 HSV 颜色体系无关）：
  - 允许：青绿色；
  - 禁止：橙红色。
- `SelectedUpdate` 每帧复用列表遍历 `Map.listerThings.AllThings`，按墙开关放入两色列表并调用 `GenDraw.DrawFieldEdges`；无逐墙新对象分帧持久分配。
- 工具激活时，鼠标悬停左侧显示独立的射击规则面板（自己的 ImmediateWindow ID），只列「隔墙射击规则」与当前摘要；不显示通行规则各项。`DoExtraGuiControls` 在右下显示两选一面板；`DrawMouseAttachments` 显示当前模式简称。
- 普通选中/查看：`GetInspectString` 独立一行；原通行工具、通行色层、`GetPassabilitySummary`、预设匹配、提取并复制设置保持原逻辑不动。
- 新增中英文 keyed 文案独立文件 `PhantomWall2ShotThrough.xml`；不改动原通行语言文件。

## 6. 并发与性能

- 新开关是每个建筑实例的普通布尔字段，只在游戏主线程的 UI/存档/战斗单格判定中读写；没有新增静态可变状态，不涉及寻路 Job 或渲染线程。
- `AllowsShotThrough` / `MayPierceWall` 仅做类型判断与字段/实例读取，零分配、无反射、无缓存。各原判定点已持有或只需读取一次 `GetEdifice`。
- 新设计器仅复用两个 `List<IntVec3>`；逐帧仅存位置值，不新建 Group/Dictionary。
- 切换开关不触发任何地图重建或寻路路径重置，结果在后续判定中即时读取。

## 7. 兼容与回退

- 旧存档：二代墙对象缺少 `allowFriendlyShotsThrough` 键，读档默认 `true`；一代墙没有该字段。
- 不修改 `.csproj` 以外的构建配置、不引入新依赖或新纹理；只新增一个源码文件并登记到显式编译项。
- 回退：移除新设计器注册/文件，移除 `allowFriendlyShotsThrough` 字段与内核门控即可回到原行为；通行系统无需回滚。

## 8. 验证清单

1. `dotnet build -c Debug`（1.6）与 `dotnet build -c Debug17`（1.7）均通过。
2. 旧档载入默认允许；一代墙行为不变。
3. 新工具只作用于二代墙；两色叠加层正确、即时更新；单选/框选正确写入并保存后重载保持。
4. 关闭某墙后：我方殖民者/机械体/炮塔等不能隔墙锁定或取得直射射击线；直射弹、爆炸弹及光束在墙格静默终止，墙后建筑物品无伤。
5. 曲射关闭：我方迫击炮类飞越弹经过该墙格被吞、不爆炸；开启：我方合格曲射仍可穿过，敌方/中立曲射仍被吞。
6. 开/关混合墙串联时，在首个禁止墙处终止；切换禁止后，飞行中的弹与持续光束即时按新规则截断/吞掉。
7. 切换射击开关不改变任何通行规则、预设识别、全局 customPassabilitySettings，也不触发 Region/Room 重建或寻路刷新。
