# 超人动态心情补偿思绪设计

## 1. 背景

「超人」是 `StatusAllocationTerminal` 提供的 Hediff，包含 `PsychicSensitivity +1`，因此原版心灵低语的负面值会翻倍。用户希望用一条**超人专用的动态思绪**抵消当前所有负面思绪的心情影响，而不是修改原版 `ThoughtDef` 或 Patch `ThoughtWorker_PsychicDrone`。

## 2. 最终规则（用户拍板）

- 只抵消**计算结果为负值**的思绪；
- 补偿值公式：`n = -Σ min(0, MoodOffset)`，即所有负值之和的绝对值；
- 每 **RareTick（250 tick）** 重算一次；
- 接受“逐条相加”相对原版分组平均的过度补偿，只要净效果不低于 0 即可；
- 没有负面思绪时显示 `+0`；
- 远行队中也正常补偿。

## 3. 实现结构

### 3.1 文件清单

| 文件 | 作用 |
| --- | --- |
| `Source/FullyAutomaticOmniCrafter/Thought_SuperManMoodCompensation.cs` | 自定义 `Thought_Situational` 与 `ThoughtWorker` |
| `Defs/ThoughtDefs/OT_SuperMan_MoodCompensation.xml` | `ThoughtDef`，配置 `thoughtClass` / `workerClass` / `requiredHediffs` |
| `Languages/ChineseSimplified (简体中文)/DefInjected/ThoughtDef/OT_SuperMan_MoodCompensation.xml` | 中文 label / description |
| `Languages/English/DefInjected/ThoughtDef/OT_SuperMan_MoodCompensation.xml` | 英文 label / description |
| `Source/FullyAutomaticOmniCrafter/FullyAutomaticOmniCrafter.csproj` | 添加 `Compile Include` |

### 3.2 Def 配置

- `workerClass`：`ThoughtWorker_SuperManMoodCompensation`，`CurrentStateInternal` 永远返回 `ThoughtState.ActiveAtStage(0)`；
- `thoughtClass`：`Thought_SuperManMoodCompensation`，继承 `Thought_Situational`；
- `requiredHediffs`（OR 判定，列全 4 个运行时 defName）：
  - `StatusAllocationTerminal_SuperMan`
  - `OmniForceFieldDome_Protect`
  - `OmniEnergyDefenseField_Protect`
  - `OmniBiosphere_Protect`
- `validWhileDespawned = true`：`Pawn.Spawned == false` 的远行队成员也能获得该思绪；
- `icon` 固定为 `Things/Mote/ThoughtSymbol/GenericGood`：补偿值为 0 时 `Thought.Icon` 默认会按 `MoodOffset() > 0` 选图标，固定正面图标可避免显示成红色；
- `stages` 仅一项，`baseMoodEffect = 0`（数值完全由 `MoodOffset` 重写），但保留 `label` / `description` 供 UI 显示。

### 3.3 计算流程

`Thought_SuperManMoodCompensation.MoodOffset()`：

1. 空引用保护：`pawn?.needs?.mood?.thoughts == null` 或 `Find.TickManager == null` 时返回 0；
2. 计算缓存键 `rareTick = TicksGame / GenTicks.TickRareInterval`；
3. 只有 `rareTick` 变化时才重算，否则返回缓存值；
4. 重算：
   - 直接遍历 `thoughts.memories.Memories`（`List<Thought_Memory>`），对每条调用一次 `MoodOffset()`，只累加 `< 0` 的值；
   - 调用 `thoughts.situational.AppendMoodThoughts(tmpSituationalThoughts)` 收集所有 Active 的情境思绪；
   - 遍历该列表，跳过 `thought == this` / `thought.def == def`，只累加 `< 0` 的值；
   - 返回 `-negativeSum`。

### 3.4 为什么这样写

- **不调用 `GetAllMoodThoughts`**：它内部先对每条记忆调用一次 `MoodOffset()` 做非零过滤，我们再调用一次，等于每条记忆算两遍。直接遍历 `Memories` 只算一遍；只关心负值，因此不需要非零过滤。
- **不调用 `TotalMoodOffset`**：它会遍历到当前思绪自身，导致无限递归。
- **`AppendMoodThoughts` 不会递归**：该方法对情境思绪只判断 `Active` 并加入列表，不调用 `MoodOffset()`（`SituationalThoughtHandler.AppendMoodThoughts`）。
- **必须跳过自己**：`AppendMoodThoughts` 会把当前补偿思绪也加入列表；不跳过会把上一轮补偿值再算进去，产生自激。
- **不要用 `ThoughtHandler.tmpThoughts` 静态列表**：`MoodOffsetOfGroup` 正在使用它，重入会互相清空；本实现使用实例自己的 `List<Thought>`。
- **缓存键用除法**：`TicksGame / 250` 天然按 RareTick 分块；`MoodOffset` 最迟每 150 tick 会被 `Need_Mood.CurInstantLevel` 查询一次，因此每个 RareTick 边界后都会及时刷新，不需要额外 `MapComponent`。
- **无 LINQ、无每 tick 分配**：列表复用；普通小人没有该思绪，零额外开销。

## 4. 数值口径与已知差异

原版 `TotalMoodOffset` 会对同一 `ThoughtDef` 的多条记忆做分组平均，再乘 `1 + 0.75 + 0.75² + …`（`ThoughtHandler.MoodOffsetOfGroup`）。本实现按用户公式**逐条相加**，因此：

- 不同 def 的负面思绪：与原版实际扣减一致；
- 同 def 多条负面记忆：会过度补偿。例如 3 条各 -10 的记忆，原版组内实际约 -23.125，本实现补偿 +30，净结果 +6.875。

用户已明确接受该过度补偿；`Need_Mood.CurInstantLevel` 最后会 `Mathf.Clamp01`，不会溢出。

## 5. 边界与兼容性

- **RareTick 延迟**：负面思绪在 250 tick 内变化时，补偿值最多滞后一个 RareTick；这是用户指定行为；
- **思绪存在性延迟**：情境思绪每 100 tick 重算一次存在性，获得/移除超人 Hediff 后最多 100 tick 出现/消失；
- **远行队**：`validWhileDespawned = true`；若 `pawn.needs.mood` 为空则返回 0；
- **读档**：`cachedRareTick` 初始为 `int.MinValue`，第一次 `MoodOffset` 必重算；
- **1.6 / 1.7**：`Thought.MoodOffset`、`ThoughtHandler.GetAllMoodThoughts` / `MoodOffsetOfGroup`、`SituationalThoughtHandler.AppendMoodThoughts`、`Need_Mood.CurInstantLevel`、`GenTicks.TickRareInterval = 250` 均已核对一致；
- **不修改原版 Def、不使用 Harmony**，与其他 mod 冲突面小。

## 6. 验证

1. `dotnet build -c Debug`（1.6）；
2. `dotnet build -c Debug17`（1.7）；
3. 游戏内完全重启后：
   - 给小人添加「超人」Hediff，确认出现「超维稳态」思绪；
   - 叠加饥饿、疼痛、亲人死亡等负面思绪，确认补偿值约等于负值绝对值；
   - 远行队中确认仍能获得并生效；
   - 移除超人 Hediff，确认思绪在约 100 tick 内消失。
