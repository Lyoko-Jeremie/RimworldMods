# 收集器自动销毁 DestroyItem 标注物品

日期：2026-12-08
状态：已实现（需游戏内实测）

## 1. 背景

第三方模组 DestroyItem（工坊 2423311270，`Garwel.DestroyItem`）允许玩家用「销毁物品」工具给地面物品打上
`Designation_DestroyItem` 标注，再由 `WorkGiver_DestroyItem` 派殖民者走到物品旁、按时间磨掉物品。

本模组的自动物品收集器会扫描地面物品并直接送进更高优先级的存储区（含超维存储 vault）。
一旦物品被 `DeSpawn` 进 vault/ThingOwner，`Thing.Map` 变为 `null`，而原版
`DesignationManager.SpawnedDesignationsOfDef` 的过滤条件是：

```csharp
(!designation.target.HasThing || designation.target.Thing.Map == this.map)
```

因此 DestroyItem 的 WorkGiver 再也扫不到这件物品：标注仍留在 `DesignationManager` 里，但销毁任务永远不会产生。
物品以后被从 vault 取出重新 Spawn 时，标注会“复活”。

## 2. 用户拍板的语义（2026-12-08）

- **瞬间销毁**：不模拟 DestroyItem 的磨血速度，也不读取它的 instantDestruction 设置。
- **不考虑心情惩罚**：不处理 `Thought_DestroyedCorpse` / `Thought_KnowDestroyedCorpse` / `Thought_DestroyedEmbryo`。
- **默认开启**。
- 关闭时保持现有逻辑：照常搬运，不销毁。
- DestroyItem 是我们的特别适配：该模组存在时才提供此适配（软依赖，不引用其 dll）。

## 3. 实现

### 3.1 软依赖

新增 `Source/FullyAutomaticOmniCrafter/AutoCollector/DestroyItemCompat.cs`：

- 用 `DefDatabase<DesignationDef>.GetNamedSilentFail("Designation_DestroyItem")` 解析标注 Def，首次访问后缓存；
- `Available` 为 false 时整条逻辑零成本关闭，Gizmo 也不显示；
- 判定用 `map.designationManager.DesignationOn(thing, def) != null`，与 DestroyItem 自带的
  `IsDesignatedForDestruction()` 等价，O(1) 字典查询；
- 销毁出口复刻 DestroyItem 的瞬间分支：

```csharp
thing.HitPoints = 0;
CompDissolution dissolution = thing.TryGetComp<CompDissolution>();
if (dissolution != null)
    dissolution.TriggerDissolutionEvent(thing.stackCount);  // 保留垃圾袋等的毒气/污染
else
    thing.Destroy(DestroyMode.Vanish);
```

注意：`CompDissolution` 分支不能省。DestroyItem 的 README 明确“Wastepacks and other such items emit
toxic gas and pollute terrain when destroyed (no cheating!)”，直接 `Destroy()` 会吞掉该行为。

### 3.2 收集器接入点

收集器有两条实际搬运路径，都必须接入（默认走调度器）：

1. **调度器路径（主路径）**：`MapComponent_AutoCollectorScheduler.RequestWork` 选中物品后调用
   `Building_AutoItemCollector.ExecuteScheduledCollect(t)`。在 `CanSchedulerHandle(t)` 重新校验之后、
   `TryStore` 之前插入：

   ```csharp
   if (autoDestroyDesignated && DestroyItemCompat.TryDestroy(t))
   {
       return true;
   }
   ```

2. **兜底路径**：调度器缺失时走 `DoCollectorCycle` → `TryCollectOne`，在物品通过
   `IsEligibleGroundThing`、且尚未被正确存储（即收集器本来准备搬运它）之后插入同一段判断：

   ```csharp
   if (autoDestroyDesignated && DestroyItemCompat.TryDestroy(t))
   {
       return true;
   }
   ```

- 两条路径都只在**本次确实会搬运**时销毁：Manual 目标已校验 `Accepts(t)`、Automatic 已
  `TryFindBestBetterStorageFor` 成功找到 `bestDest`；没有目标可搬时保持原逻辑（不销毁、留在原地）；
- 都在 `properlyStored` 判断之后：已经正确存储在普通存储格的物品不由收集器处理
  （原版 WorkGiver 仍可销毁它们）；
- 都在 `TryStore` 之前：不会先搬进 vault；
- 沿用 `IsEligibleGroundThing` / `CanSchedulerHandle` 的全部约束：区域、`IsForbidden`、
  空间/物理预约、收集器筛选器；
- 一次周期只销毁一个物品，与收集器“一次处理一件”的节拍一致。

### 3.3 开关

- `Building_AutoItemCollector` 新增存档字段 `autoDestroyDesignated`（默认 true）；
- Gizmo：仅 `DestroyItemCompat.Available` 时显示「自动销毁标注物品」开关；
- 关闭后不执行任何销毁，走原有搬运逻辑。

## 4. 边界与已知差异

| 场景 | 行为 |
|---|---|
| 未安装 DestroyItem | 软依赖解析为 null，逻辑关闭，Gizmo 不显示 |
| 收集器关闭该开关 | 只搬运不销毁（恢复原逻辑） |
| 物品在收集器区域外 / 被禁止 / 被预约 | 不销毁、不搬运（沿用现有约束） |
| 物品不符合收集器筛选器 | 不销毁、不搬运 |
| 物品已正确存储在普通存储格 | 收集器不处理，交给原版 WorkGiver |
| 物品已存在 vault 内（历史存档） | 扫描不到，不处理；取出后标注复活 |
| 人类尸体 / 胚胎 | 同样瞬间销毁，无心情惩罚（用户明确接受） |
| Record_ItemsDestroyed | 无 pawn，无法增加（不影响游戏逻辑） |
| CompDissolution 物品 | 保留毒气/污染行为 |

## 5. 测试点

1. 安装 DestroyItem，给地面物品打销毁标注，收集器开启 → 物品在搬运前消失，不进入 vault；
2. 关闭开关 → 物品照常被搬进 vault（标注随物品进入 vault，不再触发原版销毁）；
3. 未安装 DestroyItem → 无 Gizmo、无销毁、行为与旧版一致；
4. 垃圾袋（Wastepack）→ 销毁时仍产生污染/毒气；
5. 人类尸体 → 瞬间消失且无心情弹窗/思绪；
6. 被禁止/被预约的物品 → 收集器不抢；
7. 1.6 与 1.7 双版本编译通过。
