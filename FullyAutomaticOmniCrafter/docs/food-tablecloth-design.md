# 美食桌布（Food Tablecloth）设计文档

> 项目：FullyAutomaticOmniCrafter（超维科技）
> 适用版本：RimWorld 1.6 / 1.7（源码依据以 1.7 反编译源码为主，1.6 关键链路一致）
> 状态：v1（单设定、固定 3x3）已实现并提交 `b154f740`；v2（任意尺寸 + 每格独立设定）已实现；**v2.1（7 个尺寸变体 + designatorDropdown 下拉、室外 HP 老化修复、最近格距离修复）已实现并双版本编译通过，尚未游戏内实测**（2026-12-07）
> 来源：2026-12-05 ~ 2026-12-06 的逐轮需求讨论、rimsage 源码查证与方案推演

---

## 一、需求

### 1.1 用户原始需求（2026-12-05，m00002）

> 「一块可以放在地面上的地毯形建筑，本身自带一个存储区，可以像万能制造机那样根据设定无限产生设定的食物，仅限食品分类中的物品，不消耗能量或电力，这个存储区只能拿走不能放入，拿走就立即产生新的保证其上一定有满堆的设定的食物，切换食物设定时其上的不符合设定类型的食物会移除并立即产生填满新的设定的类型的食物，其上的食物永不腐烂或变质或老化，在它周围进食不出现原版的在地上吃饭的思绪。」

### 1.2 交互需求（2026-12-05，m00289）

> 「为了符合哆啦A梦故事中的美食桌布设定，我们需要支持玩家选中小人后在桌布上的食物上右键强制携带或食用，要提供一个开关让玩家切换暂时允许将桌布上的食物搬到其他存储区，小人饥饿时要可以自动拿取和食用。」

### 1.3 心情与彩蛋需求（2026-12-06，m00514）

> 「当 AteWithoutTable 被添加时，如果与美食桌布在同一房间区域内，或者在美食桌布附近半径50格内（室外），则不添加 AteWithoutTable。是否可以增加一个思绪，与美食桌布在同一房间区域内或在附近半径5格内，则定时获得一个延时消失的思绪“是美食桌布！！！”，如何高性能地实现？」

### 1.4 本次已确认的实现口径（2026-12-06，m00580）

- 半径 50 判定时，**小人也必须处于室外**，距离用**桌布中心点**；
- 彩蛋思绪范围**对所有 pawn**，且**要求桌布上有食物**；
- 两个范围**暂时固定**，不做可配置。

### 1.5 需求分解

| # | 需求 | 实现机制 |
|---|---|---|
| 1 | 地毯形可放地面建筑 | `ThingDef` + `passability=PassThroughOnly` + `surfaceType=Eat` |
| 2 | 按设定无限产生食物 | `Tick` 对账 + `ThingMaker.MakeThing` + `GenSpawn` |
| 3 | 仅食品分类 | `ThingCategoryDefOf.Foods` 过滤 |
| 4 | 不耗电/能量 | 无 `CompPowerTrader`、无燃料 |
| 5 | 只能拿不能放 | 自实现 `ISlotGroupParent`，`Accepts` 按物品当前位置判定 |
| 6 | 拿走立即补满 | 每 15 tick + `_dirty` 对账，格空即生成满堆 |
| 7 | 切换设定替换食物 | `SetFoodDef` 先销毁旧设定食物，再 `_dirty` 补满 |
| 8 | 永不腐烂 | `Harmony` Prefix `CompRottable.Active` |
| 9 | 周围吃饭无 AteWithoutTable | `surfaceType=Eat` + 房间级/50 格 Prefix |
| 10 | 右键食用 | 原版 `FloatMenuOptionProvider_Ingest` 已支持 |
| 11 | 右键携带 | 新增 `FloatMenuOptionProvider` + `JobDefOf.TakeInventory` |
| 12 | 开关临时允许外搬 | `allowHaulAway` 切换 + `Notify_SlotGroupChanged` |
| 13 | 饥饿自动吃 | 真实 spawn 食物后原版 `FoodUtility` 自动可见 |
| 14 | 彩蛋思绪定时获得 | `ThoughtDef` + `MapComponent` 每 250 tick（RareTick 节奏）+ `TryGainMemoryFast` |

### 1.6 多格独立设定需求（2026-12-07，m01227 / m01245 / m01251 / m01268）

- 对话框改为左中右三栏：左侧分类筛选、中间当前分类下的物品列表（上方搜索框）、右侧当前选择的物品列表；
- 右侧可容纳的项数由桌布当前面积（占用格数）决定，**每一格对应一个物品项**；
- 桌布尺寸可能任意：1x1、1x2、1x3、2x2、2x3、3x3、5x5 等，不能假定大小和形状；
- 每格允许不同食物，也允许相同食物；默认全部为空；
- 移除某一项时立即销毁对应格的食物；
- 右侧只显示已填项 + `n / Capacity` 计数；
- 旧存档迁移时用旧 `foodDef` 填满所有占用格；
- 必须支持建筑 minify 与重新放置，且重新放置后设定跟随建筑（按建筑本地布局）；
- `rotatable=true`，旋转后设定跟着建筑走；
- 拖拽排序后续再实现。

> 上述 v2 需求取代 v1 中「全桌单一 `foodDef`、固定 3x3、默认 `MealSimple`、右侧单列表单选」的口径；v1 的存储身份、补货、防腐、心情/彩蛋机制保持不变。

---

## 二、结论摘要

推荐采用**方案 1b**：不继承 `Building_Storage`，直接 `Building` + 自实现 `ISlotGroupParent`，把食物真实 spawn 在桌布占用的格子上，用位置判定的 `Accepts` + `Priority=Critical` 阻止外部搬运，用 `CompRottable.Active` Prefix 防腐，用 `TryGainMemory` Prefix 做房间级/50 格心情豁免，用 `ThoughtDef + MapComponent` 做彩蛋思绪。

关键结论：

1. **食物必须真实 spawn 在地图格上**，不能只存 `ThingOwner`——原版 `FoodUtility.BestFoodSourceOnMap` 只查地图物品，虚拟容器里的食物不会被自动吃。
2. **纯 `Building`（原方案 A）无法阻止自动搬运**：`StoreUtility.CurrentHaulDestinationOf` 对已 spawn 物品只认 `SlotGroupParentAt(Position)`，没有 `SlotGroup` 就不算“已存储”。因此必须给桌布 `ISlotGroupParent` 身份。
3. **不继承 `Building_Storage` 的原因**：其 `Accepts` 是 `GetStoreSettings().AllowedToAccept(t)`，不看物品位置；若沿用，别处食物会被搬入。自实现可把 `Accepts` 写成位置判定，且不触发存储页签、存储组等多余 UI。
4. **不加 `CompGatherSpot`**：`ThingDef.IsTable = surfaceType==Eat && HasComp(CompGatherSpot)`，加了才会变成原版“桌子”；椅子不参与该判定，放椅子不会导致外部食物被放上桌布。
5. **心情豁免只在 `TryGainMemory` 做 Prefix**，每顿饭最多一次，不是热路径；不改 `GenGrid.GetSurfaceType`。
6. **彩蛋思绪不用 ThoughtWorker**：ThoughtWorker 离开即消失，不符合“延时消失”；用 `ThoughtDef.durationDays` + 定时 `TryGainMemoryFast` 续期。

---

## 三、机制选型与源码依据

### 3.1 为什么食物必须真实 spawn

`FoodUtility.BestFoodSourceOnMap` 与 `FoodUtility.BestFoodSourceOnMap` 的食物校验只遍历地图上的物品（`listerThings.ThingsMatching(ThingRequestGroup.FoodSourceNotPlantOrTree)`），虚拟存储容器内 `Spawned=false` 的物品不在其中。

结论：放弃“纯虚拟存储”，改为**地图格上的真实物品**。

### 3.2 存储身份：`ISlotGroupParent`（方案 1b）

`Source/Verse/Thing.cs:600` 的 `SpawnSetup`：

```csharp
if (this is IHaulDestination)
    map.haulDestinationManager.AddHaulDestination((IHaulDestination)this);
```

`HaulDestinationManager.AddHaulDestination` 对 `is ISlotGroupParent` 的实例会创建/注册 `SlotGroup` 到 `groupGrid`，并调用 `Notify_SlotGroupChanged`。

`StoreUtility.CurrentHaulDestinationOf`：

```csharp
public static IHaulDestination CurrentHaulDestinationOf(Thing t)
{
    return !t.Spawned ? t.ParentHolder as IHaulDestination
        : (IHaulDestination)t.Map.haulDestinationManager.SlotGroupParentAt(t.Position);
}
```

所以只要桌布实现 `ISlotGroupParent`，桌上的食物就会被视为“在当前存储中”，`ListerHaulables.ShouldBeHaulable` 的 `!t.IsInValidBestStorage()` 才有机会挡住搬运。

`ISlotGroupParent`（1.7）接口成员：

```csharp
public interface ISlotGroupParent : IStoreSettingsParent, IHaulDestination
{
    bool IgnoreStoredThingsBeauty { get; }
    IEnumerable<IntVec3> AllSlotCells();
    List<IntVec3> AllSlotCellsList();
    void Notify_ReceivedThing(Thing newItem);
    void Notify_LostThing(Thing newItem);
    string SlotYielderLabel();
    string GroupingLabel { get; }
    int GroupingOrder { get; }
    SlotGroup GetSlotGroup();
}
```

再加上：

- `IStoreSettingsParent`：`StorageTabVisible`、`GetStoreSettings()`、`GetParentStoreSettings()`、`Notify_SettingsChanged()`；
- `IHaulDestination`：`Position`、`Map`、`HaulDestinationEnabled`、`Accepts(Thing)`。

### 3.3 阻止外部食物被搬入

三条防线：

1. **`Accepts` 位置判定**（核心）：

```csharp
public bool Accepts(Thing t)
{
    // 只接受已经在本桌布格上的、当前设定的食物
    return t.Spawned
        && t.Position.IsIn(this.OccupiedRect())
        && t.def == this.foodDef
        && !t.IsForbidden(Faction.OfPlayer);
}
```

- `StoreUtility.IsValidStorageFor(c, map, t)` 要求 `slotGroup.parent.Accepts(t)`，别处物品当前位置不在桌布格 → false；
- `ListerHaulables.ShouldBeHaulable` 中 `IsInValidBestStorage` 也走同一 `Accepts`。

2. **`Priority=Critical`**：`StoreUtility.TryFindBestBetterStoreCellFor` 只在 `priority > currentPriority`（严格更高）时才换目标，Critical 已最高，不会被更优存储吸走。

3. **`HaulPlaceBlockerIn` 兜底**：`Source/Verse/GenPlace.cs` 中

```csharp
thing.def.passability != Traversability.Standable
&& thing.def.surfaceType != SurfaceType.Item
```

桌布 `passability=PassThroughOnly`、`surfaceType=Eat`，会被视为 haul 落点阻挡，普通搬运不会把物品卸到桌布格。

补充：`StoreUtility.NoStorageBlockersIn` 对 `surfaceType != None` 的建筑**不阻挡存储**，且 `GetMaxItemsAllowedInCell` 取 `edifice.MaxItemsInCell`（默认 1），所以桌布格“理论上可放一叠”；但最终仍被 `Accepts` 位置判定拒绝。这个差异正是 `Accepts` 必须按位置判定的原因。

### 3.4 补货不能直接 `Spawn` 第二叠

`GenSpawn.Spawn` 对 `Item` 发现同格已有 `Item` 时，会把旧物 `DeSpawn` 并挪走（`GenSpawn.Spawn` / `CheckMoveItemsAside` 相关逻辑）。因此：

- 格上已有同 `def` 物品且 `stackCount < stackLimit`：**直接改 `thing.stackCount = stackLimit`**（`stackCount` 是 `public` 字段），绝不 spawn 第二叠；
- 格上无物品：`ThingMaker.MakeThing` + `GenSpawn.Spawn`；
- 格上是异类食品：`Destroy(DestroyMode.Vanish)`，再按上一条生成；
- 格上是非食品：跳过，不生成（避免顶掉玩家物品）。

### 3.5 读档时序

读档时建筑先于地图物品加载，`SpawnSetup` 阶段格上可能还没有物品。禁止在 `SpawnSetup` 补货，必须置 `_dirty = true`，延到首帧 `Tick` 对账。

### 3.6 防腐

`CompRottable.Active` 为 false 时：

- `TickInterval` 不推进 `rotProgress`；
- `CompInspectStringExtra` 返回 null；
- `TicksUntilRotAtTemp` 返回 72000000。

Patch：

```csharp
[HarmonyPatch(typeof(CompRottable), nameof(CompRottable.Active), MethodType.Getter)]
public static class Patch_CompRottable_Active
{
    public static bool Prefix(CompRottable __instance, ref bool __result)
    {
        Thing t = __instance.parent;
        if (t.Spawned && t.Map.haulDestinationManager.SlotGroupParentAt(t.Position) is Building_FoodTablecloth)
        {
            __result = false;
            return false;
        }
        return true;
    }
}
```

拿走即离开桌布格 → `Active` 恢复正常，腐烂计时从头开始（或按原 `rotProgress` 继续，取决于原值；文档按“恢复正常腐烂”表述）。

**HP 老化（Deterioration）是另一套系统**：`CompRottable` 只管腐烂；室外物品的「老化中 室外」来自 `StatDefOf.DeteriorationRate`（`StatPart_EnvironmentalEffects`：无屋顶 +50%、室外 +50%、下雨最多 ×5）。修复不需要 C#，Def 加：

```xml
<building>
  <preventDeteriorationOnTop>true</preventDeteriorationOnTop>
</building>
```

`SteadyEnvironmentEffects.ProtectedByEdifice`（`Source/RimWorld/SteadyEnvironmentEffects.cs:148`）检查同格 edifice 的该字段，命中后 `StatPart_EnvironmentalEffects` 把 `DeteriorationRate` 乘 `protectedByEdificeFactor`；原版 `DeteriorationRate` 该值为 0（`Defs/Core/Stats/Stats_Basics_General.xml:188`），于是 stat 归零，`Thing.DeterioratingBecauseOf`（`Source/Verse/Thing.cs:1047`）不再显示「老化中」。

### 3.7 吃饭心情

原版唯一产生点：`Source/RimWorld/Toils_Ingest.cs:364-367` 的 `FinalizeIngest` initAction：

```csharp
if (!(ingester.Position + ingester.Rotation.FacingCell).HasEatSurface(actor.Map)
    && ingester.GetPosture() == PawnPosture.Standing
    && !ingester.IsWildMan()
    && thing.def.ingestible.tableDesired)
{
    ingester.needs.mood.thoughts.memories.TryGainMemory(ThoughtDefOf.AteWithoutTable);
}
```

外层还要求 `ingester.needs.mood != null`、`thing.def.IsNutritionGivingIngestible`、`ingestible.chairSearchRadius > 10`（默认 32）。

`GenGrid.GetSurfaceType` 只遍历当前格 `thingList` 找 `def.surfaceType != None`，原版没有房间级 Eat 表面。因此：

- **桌布自身格**：`surfaceType=Eat` 直接让面向格 `HasEatSurface` 为 true；
- **房间级 / 50 格**：Patch `MemoryThoughtHandler.TryGainMemory(Thought_Memory, Pawn)`。

### 3.8 自动吃 / 右键吃

- `FoodUtility.BestFoodSourceOnMap` 的 foodValidator 不检查存储，只查 preferability、`WillEat`、`IsNutritionGivingIngestible`、`IngestibleNow`、`IsForbidden`、`IsNotFresh`、`IsDessicated`、社交、`CanReserve`、`AnimalAwareOf`；
- `FloatMenuOptionProvider_Ingest` 不检查存储，只查 `ingestible`、`IngestibleNow`、`CanEverEat`、`CanReach`、`GetMaxAmountToPickup`。

所以真实 spawn 的食物天然支持自动吃与右键吃；只要**不要 `SetForbidden`**、并靠防腐保持新鲜。

### 3.9 右键携带

原版 `FloatMenuOptionProvider_PickUpItem` 的条件：

```csharp
clickedThing.def.category == ThingCategory.Item
&& clickedThing.def.EverHaulable
&& PawnUtility.CanPickUp(pawn, ...)
&& (!Map.IsPlayerHome || JobGiver_DropUnusedInventory.ShouldKeepDrugInInventory(...))
```

`Map.IsPlayerHome` 对普通食物不满足“保留药物”条件，所以家门口地图上的食物默认没有“拾取”选项。需要新增 `FloatMenuOptionProvider`：

- 条件：物品是玩家殖民者、`CanReach`、可预约、在桌布格上；
- Job：`JobDefOf.TakeInventory` + `count` + `checkEncumbrance` + `takeInventoryDelay=120`；
- action 前先 `SetForbidden(false)`。

`FloatMenuMakerMap.Init` 用 `typeof(FloatMenuOptionProvider).AllSubclassesNonAbstract()` 自动发现，项目已有先例 `Patch_OmniResurrectorFloatMenu.cs`，无需 Harmony 注册。

### 3.10 开关：临时允许外搬

- `allowHaulAway`（默认 false）存档；
- `Accepts` 在 `allowHaulAway == true` 时对**桌上食物**也返回 false，使其不被视为“已存储”，搬运工因此可以把它搬走；外部物品始终返回 false；
- 切换时调用 `Map.listerHaulables.Notify_SlotGroupChanged(GetSlotGroup())`，让搬运工重算；
- 外部“放入”仍受位置判定保护；但 AutoItemCollector 的自动模式走 `CurrentHaulDestinationOf + Accepts`，会跟着“允许”把桌上食物搬走——这是符合语义的，但需要在文档中说明。

### 3.11 椅子 / IsTable 风险

`Source/Verse/ThingDef.cs:574-576`：

```csharp
public bool IsTable
{
    get => this.surfaceType == SurfaceType.Eat && this.HasComp(typeof (CompGatherSpot));
}
```

原版“桌子”语义全部走 `IsTable`：

- `SymbolResolver_RandomlyPlaceMealsOnTables`：场景生成时给 `IsTable` 随机放 meal；
- `SymbolResolver_PlaceChairsNearTables`：场景生成时给 `IsTable` 旁放椅子；
- `JobDriver_HaulCorpseToPublicPlace`：对 `IsTable` 有特殊处理。

**桌布不加 `CompGatherSpot` → `IsTable == false`**，椅子不参与该判定。

原版运行时没有“把食物搬到桌上”的 Job：

- `JobDriver_Ingest` 只走 `PickupIngestible` / `CarryIngestibleToChewSpot` / `FindAdjacentEatSurface`，食物在 `carryTracker`；
- `Toils_Ingest.TryFindChairOrSpot` 的 `BaseChairValidator` 只要求座位四邻有 `surfaceType == Eat` 的 edifice，用于“坐下吃饭”，不移动食物；
- `JoyGiver_SocialRelax` 需要 `CompGatherSpot` 才会把桌布当聚会点。

**真正风险**：若继承 `Building_Storage`，默认 `Accepts = GetStoreSettings().AllowedToAccept(t)` 会接受外部食物；若把 `Accepts` 写成只判 `def` 不判位置，也会被搬入。因此 1b 的 `Accepts` 必须是位置判定。

### 3.12 彩蛋思绪

- `ThoughtDef`：`durationDays` 控制延时消失（`DurationTicks = durationDays * 60000`）；`stackLimit=1`；`showBubble=true`；`icon=Things/Mote/ThoughtSymbol/Food`；
- `MapComponent.MapComponentTick` 每 250 tick（原版 `GenTicks.TickRareInterval`）检查一次；
- 遍历 `map.mapPawns.AllPawnsSpawned`（用户要求所有 pawn），跳过 `pawn.needs?.mood == null`；
- 命中条件：同房间，或 `(pawn.Position - cloth.Position).LengthHorizontalSquared <= 25`，且桌布上有当前设定的食物；
- `MemoryThoughtHandler.TryGainMemoryFast(ThoughtDef)`：已有则 `Renew()`（仅 `age = 0`，无分配），无则新建；
- 离开范围后不再续期，`Thought_Memory.ShouldDiscard`（`age > DurationTicks`）到期移除。

### 3.13 房间级 / 50 格心情豁免

`MemoryThoughtHandler.TryGainMemory(Thought_Memory newThought, Pawn otherPawn = null)`（`Source/RimWorld/MemoryThoughtHandler.cs:125`；`:117` 的 `ThoughtDef` 重载最终也走它）。

Prefix 逻辑：

```csharp
if (newThought.def != ThoughtDefOf.AteWithoutTable)
    return true;

Pawn pawn = __instance.pawn;
if (pawn == null || !pawn.Spawned)
    return true;

var aura = MapComponent_FoodTableclothAura.Get(pawn.Map);
if (aura == null || aura.Cloths.Count == 0)
    return true;

Room pawnRoom = pawn.GetRoom();
bool pawnOutdoors = pawnRoom == null || pawnRoom.PsychologicallyOutdoors;

for (int i = 0; i < aura.Cloths.Count; i++)
{
    Building_FoodTablecloth cloth = aura.Cloths[i];
    if (cloth == null || !cloth.Spawned)
        continue;

    // ① 同房间
    if (pawnRoom != null && pawnRoom == cloth.GetRoom())
        return false;

    // ② 双方室外 + 距桌布最近格 50 格
    Room clothRoom = cloth.GetRoom();
    bool clothOutdoors = clothRoom == null || clothRoom.PsychologicallyOutdoors;
    if (pawnOutdoors && clothOutdoors
        && cloth.OccupiedRect().ClosestDistSquaredTo(pawn.Position) <= 2500)
        return false;
}
return true;
```

依据：

- `Room.PsychologicallyOutdoors`：`Source/Verse/Room.cs:319`；
- `CellRect.ClosestDistSquaredTo(IntVec3)`：`Source/Verse/CellRect.cs:706`；用占用区域最近格而不是 `cloth.Position`（左下角），避免多格桌布边缘距离被高估；
- `Thing.GetRoom()`：`Source/Verse/RegionAndRoomQuery.cs:46`；
- 每顿饭最多一次，非热路径。

---

## 四、Def 设计

### 4.1 建筑 `ThingDef`

文件：`Defs/ThingDefs_Buildings/OT_Doraemon_FoodTablecloth.xml`（abstract 基类 + 7 个尺寸变体）。

公共基类 `OT_Doraemon_FoodTableclothBase`（`Abstract=True`，不进菜单、不存档）：

```xml
<ThingDef Name="OT_Doraemon_FoodTableclothBase" ParentName="BuildingBase" Abstract="True">
  <thingClass>OuterrealmTech_Doraemon.Building_FoodTablecloth</thingClass>
  <designationCategory>OuterrealmTech_Doraemon_Category</designationCategory>
  <designatorDropdown>OT_Doraemon_FoodTableclothGroup</designatorDropdown>
  <uiIconPath>Things/Building/Doraemon/FoodTablecloth</uiIconPath>
  <altitudeLayer>Building</altitudeLayer>
  <passability>PassThroughOnly</passability>
  <pathCost>1</pathCost>
  <blockWind>false</blockWind>
  <castEdgeShadows>false</castEdgeShadows>
  <staticSunShadowHeight>0.0</staticSunShadowHeight>
  <fillPercent>0.1</fillPercent>
  <canOverlapZones>false</canOverlapZones>
  <surfaceType>Eat</surfaceType>
  <minifiedDef>MinifiedThing</minifiedDef>
  <tickerType>Normal</tickerType>
  <!-- 可放在桌子等建筑上：BlocksConstruction 在 clearBuildingArea=false 时不再把脚下建筑当阻挡物 -->
  <clearBuildingArea>false</clearBuildingArea>
  <!-- 任意地形：CanBuildOnTerrain 对 terrainAffordanceNeeded==null 直接跳过地形检查 -->
  <terrainAffordanceNeeded IsNull="True" />
  <rotatable>true</rotatable>
</ThingDef>
```

尺寸变体（同一文件，均 `ParentName="OT_Doraemon_FoodTableclothBase"`）：`OT_Doraemon_FoodTablecloth`（3x3，保留原 defName 兼容旧存档）、`OT_Doraemon_FoodTablecloth_1x1`、`_1x2`、`_1x3`、`_2x2`、`_2x3`、`_5x5`。每个变体只写 `size`、`graphicData` 的 `texPath`/`drawSize`、`uiIconPath`、`defName`/`label`。`statBases` 与 `costList` 统一采用 1x1 版本的数值并放在基类（所有尺寸同价同耐久），变体全部继承：

```xml
<building>
  <isEdifice>false</isEdifice>
  <maxItemsInCell>1</maxItemsInCell>
  <preventDeteriorationOnTop>true</preventDeteriorationOnTop>
</building>
<graphicData>
  <graphicClass>Graphic_Single</graphicClass>
</graphicData>
<statBases>
  <Flammability>0</Flammability>
  <Mass>3</Mass>
  <MaxHitPoints>40</MaxHitPoints>
  <Beauty>3</Beauty>
  <WorkToBuild>500</WorkToBuild>
</statBases>
<costList>
  <Steel>17</Steel>
  <Cloth>11</Cloth>
</costList>
```

要点：

- `surfaceType=Eat`：桌布格 `HasEatSurface` 为 true，房间被判为餐厅；
- `passability=PassThroughOnly`：地毯可走；`canOverlapZones` 自动 false；
- `tickerType=Normal`：必须，否则不 `Tick`；
- `rotatable=true`：所有变体可旋转，支撑「跟着走」与 1x2/1x3/2x3 的朝向；
- `designatorDropdown`：7 个变体在建筑菜单合并为一个「美食桌布」下拉按钮（组 `OT_Doraemon_FoodTableclothGroup`，`iconSource=Placed`，`useGridMenu` 默认 false 即列表式下拉）；
- `preventDeteriorationOnTop=true`：`SteadyEnvironmentEffects.ProtectedByEdifice` 命中同格 edifice，`StatPart_EnvironmentalEffects` 把 `DeteriorationRate` 乘 `protectedByEdificeFactor=0`（`Stats_Basics_General.xml:188`），室外不再显示「老化中」；
- **不加 `CompGatherSpot`**：否则 `IsTable=true`，进入原版桌子语义；
- 不加 `CompPowerTrader`、不加 `CompProperties_Storage`（存储由 C# 实现）。

### 4.2 彩蛋思绪 `ThoughtDef`

文件：`Defs/ThoughtDefs/Thoughts_FoodTablecloth.xml`

```xml
<ThoughtDef>
  <defName>OT_Doraemon_FoodTableclothJoy</defName>
  <icon>Things/Mote/ThoughtSymbol/Food</icon>
  <showBubble>true</showBubble>
  <durationDays>0.25</durationDays>
  <stackLimit>1</stackLimit>
  <stages>
    <li>
      <label>food tablecloth</label>
      <description>This tablecloth is amazing! It can produce endless food.</description>
      <baseMoodEffect>2</baseMoodEffect>
    </li>
  </stages>
</ThoughtDef>
```

参数（待最终拍板）：`durationDays=0.25`（6 小时）、`baseMoodEffect=+2`、刷新间隔 250 tick（RareTick 节奏）。

### 4.3 Languages

- 建筑 label/description（7 个变体各一条）：`Languages/ChineseSimplified (简体中文)/DefInjected/ThingDef/OT_Doraemon_FoodTablecloth.xml`
- 下拉组 label：`Languages/ChineseSimplified (简体中文)/DefInjected/DesignatorDropdownGroupDef/OT_Doraemon_FoodTableclothGroup.xml`
- 思绪：`Languages/ChineseSimplified (简体中文)/DefInjected/ThoughtDef/OT_Doraemon_FoodTableclothJoy.xml`
- 英文对应文件在 `Languages/English/DefInjected/` 同名路径。
- 所有显示字符串走 i18n，不在 C# 硬编码。

### 4.4 纹理

- `Textures/Things/Building/Doraemon/FoodTablecloth.png`（占位可用纯色/格子布纹）；
- 按项目规范用 `StaticConstructorOnStartup` 预加载图标（若有 Gizmo 图标）。

---

## 五、C# 设计

### 5.1 `Building_FoodTablecloth`

文件：`Source/FullyAutomaticOmniCrafter/Doraemon/Building_FoodTablecloth.cs`

```csharp
public class Building_FoodTablecloth : Building, ISlotGroupParent
{
    private ThingDef foodDef;
    private SlotGroup slotGroup;
    private StorageSettings settings;
    private List<IntVec3> cells;
    private bool dirty;
    private bool allowHaulAway;
    // ...
}
```

#### 构造 / 生命周期

- 构造函数：`slotGroup = new SlotGroup(this);`
- `SpawnSetup`：缓存 `cells = AllSlotCells().ToList()`；`dirty = true`；向 `MapComponent_FoodTableclothAura` 注册；**不补货**；
- `DeSpawn`：从 MapComponent 注销；清理 `cells`；
- `ExposeData`：`Scribe_Defs.Look(ref foodDef, "foodDef")`、`Scribe_Values.Look(ref allowHaulAway, "allowHaulAway", false)`；读档后 `dirty = true`。

#### `ISlotGroupParent` 实现

```csharp
public bool IgnoreStoredThingsBeauty => true;
public IEnumerable<IntVec3> AllSlotCells() { /* GenAdj.CellsOccupiedBy(this) */ }
public List<IntVec3> AllSlotCellsList() => cells ?? (cells = AllSlotCells().ToList());
public void Notify_ReceivedThing(Thing newItem) { }
public void Notify_LostThing(Thing newItem) { }
public string SlotYielderLabel() => LabelCap;
public string GroupingLabel => def.building.groupingLabel;
public int GroupingOrder => def.building.groupingOrder;
public SlotGroup GetSlotGroup() => slotGroup;

bool IStoreSettingsParent.StorageTabVisible => false; // 显式接口实现，隐藏存储页签
public StorageSettings GetStoreSettings() => settings;
public StorageSettings GetParentStoreSettings() => StorageSettings.EverStorableFixedSettings();
public void Notify_SettingsChanged()
{
    if (Spawned && slotGroup != null)
        Map.listerHaulables.Notify_SlotGroupChanged(slotGroup);
}

public bool HaulDestinationEnabled => true;
public bool Accepts(Thing t) { /* 位置判定，见 3.3 */ }
```

- `settings = new StorageSettings(this)`，`Priority = StoragePriority.Critical`，`filter.SetDisallowAll()`（按 1.6/1.7 API 校对）；
- `StorageTabVisible` 用**显式接口实现**返回 false，避免玩家打开存储设置；
- `GetParentStoreSettings` 返回 `EverStorableFixedSettings`，防止父级过滤器意外放行。

#### `MaxItemsInCell`

```csharp
public override int MaxItemsInCell => 1;
```

每格一叠满堆。

#### Tick 与补货

```csharp
public override void Tick()
{
    base.Tick();
    if (!Spawned) return;
    if (!dirty && (Find.TickManager.TicksGame + thingIDNumber) % 15 != 0) return;
    dirty = false;
    CheckAndFill();
}
```

`CheckAndFill` 对每个缓存格：

1. 取 `map.thingGrid.ThingsListAt(cell)`（无分配遍历）；
2. 找 `ThingCategory.Item` 且在 `foodDef` 下的物品：
   - 是当前设定且 `stackCount < stackLimit`：直接 `thing.stackCount = stackLimit`；
   - 是当前设定且已满：跳过；
   - 不是当前设定（食品）：`Destroy(DestroyMode.Vanish)`；
   - 非食品：跳过（不生成，避免顶掉玩家物品）；
3. 如果格上没有任何物品且 `foodDef != null`：生成满堆。

生成：

```csharp
Thing food = ThingMaker.MakeThing(foodDef, null);
food.stackCount = foodDef.stackLimit;
GenSpawn.Spawn(food, cell, Map);
// 不 SetForbidden
```

**必须保证格上无 Item 才 spawn**，否则 `GenSpawn` 会把旧物挪走。

#### 设定切换

```csharp
public void SetFoodDef(ThingDef def)
{
    if (def == null || !IsValidFood(def)) return;
    foodDef = def;
    for each cell:
        // 销毁所有非 def 的物品（食品）
    dirty = true;
}
```

被预约/正在被吃的物品处理见“待拍板”。

#### Gizmos

- “选择食物”：打开 `Dialog_FoodTablecloth`；
- “允许搬出”开关：切换 `allowHaulAway`，然后 `Notify_SettingsChanged()`。

### 5.2 `Dialog_FoodTablecloth`

> v2 已改为三栏 + 每格独立设定（见第十三章）；以下为 v1 实现记录。

文件：`Source/FullyAutomaticOmniCrafter/Doraemon/Dialog_FoodTablecloth.cs`

- 列出所有食品：`DefDatabase<ThingDef>.AllDefsListForReading` 中
  `category == ThingCategory.Item && ingestible != null && IsWithinCategory(ThingCategoryDefOf.Foods) && EverHaulable`；
- 支持按名称搜索、图标显示；
- 点击后调用 `building.SetFoodDef(def)` 并关闭；
- 默认选中 `MealSimple`（待拍板）。

### 5.3 `Patch_CompRottable_Active`

见 3.6。文件：`Source/FullyAutomaticOmniCrafter/Doraemon/Patch_CompRottable_Active.cs`。

### 5.4 `Patch_AteWithoutTable_Room`

见 3.13。文件：`Source/FullyAutomaticOmniCrafter/Doraemon/Patch_AteWithoutTable_Room.cs`。

- Prefix `MemoryThoughtHandler.TryGainMemory(Thought_Memory, Pawn)`；
- 只对 `ThoughtDefOf.AteWithoutTable` 生效；
- 通过 `MapComponent_FoodTableclothAura` 拿桌布列表；
- 同房间 / 双方室外 + 距桌布占用区域最近格 50 格（`CellRect.ClosestDistSquaredTo`）；
- 每顿饭一次，非热路径。

### 5.5 `MapComponent_FoodTableclothAura`

文件：`Source/FullyAutomaticOmniCrafter/Doraemon/MapComponent_FoodTableclothAura.cs`

```csharp
public class MapComponent_FoodTableclothAura : MapComponent
{
    private const int AuraRadiusSq = 100;
    public readonly List<Building_FoodTablecloth> Cloths = new List<Building_FoodTablecloth>();
    // MapComponentTick：降频遍历 AllPawnsSpawned
}
```

- `Cloths` 由建筑 `SpawnSetup` / `DeSpawn` 维护；
- `FinalizeInit` 时用 `map.listerBuildings.AllBuildingsColonistOfClass<Building_FoodTablecloth>()` 重建一次，防读档遗漏；
- 每 250 tick（原版 TickRare 节奏）：
  - 空列表早退；
  - 遍历 `map.mapPawns.AllPawnsSpawned`，跳过 `needs?.mood == null`；
  - 命中：同房间，或 10 格内（`cloth.OccupiedRect().ClosestDistSquaredTo(pawn.Position)`，用占用区域最近格，不是左下角）且桌布上有食物；
  - `TryGainMemoryFast(DefOf.OT_Doraemon_FoodTableclothJoy)`；
- 不在 `MapComponentTick` 里做 LINQ/闭包/分配。

### 5.6 `FloatMenuOptionProvider_FoodTablecloth`

文件：`Source/FullyAutomaticOmniCrafter/Doraemon/FloatMenuOptionProvider_FoodTablecloth.cs`

- 继承 `FloatMenuOptionProvider`；
- `GetSingleOptionFor`：目标物品是食品、`EverHaulable`、`pawn.CanReach`、`CanReserve`、位于桌布格；
- 生成 “强制携带” 选项，`JobDefOf.TakeInventory` + count + `checkEncumbrance` + `takeInventoryDelay=120`；
- action 前 `SetForbidden(false)`；
- 原版右键“食用”已由 `FloatMenuOptionProvider_Ingest` 覆盖，不重复实现。

### 5.7 工程配置

- 所有新增 `.cs` 加入 `Source/FullyAutomaticOmniCrafter/FullyAutomaticOmniCrafter.csproj`；
- 双版本编译：
  - `dotnet build "FullyAutomaticOmniCrafter/Source/FullyAutomaticOmniCrafter/FullyAutomaticOmniCrafter.csproj" -c Debug`
  - `dotnet build "..." -c Debug17 -t:Rebuild`

---

## 六、交互与开关设计

### 6.1 右键食用

原版 `FloatMenuOptionProvider_Ingest` 已支持；只要食物未 forbidden、`IngestibleNow` 为 true。

### 6.2 右键携带

新增 provider（见 5.6）。保留原版负重/拾取上限检查；是否允许“无视负重”待拍板。

### 6.3 开关

- 每张桌布一个 `allowHaulAway` 开关（待拍板是否全局）；
- 开启后 `Accepts` 对桌上食物返回 false（外部物品仍 false），`Notify_SettingsChanged` 触发重算；
- AutoItemCollector 的自动模式会跟着搬；
- 关闭后位置判定恢复，外部食物不再被接受。

### 6.4 自动吃

真实 spawn 的食物天然被 `FoodUtility` 找到；需保持：

- 不 `SetForbidden`；
- 防腐 patch 让 `CompRottable.Active=false`，避免 `IsNotFresh`；
- 饥饿的小人自行拿取。

---

## 七、性能设计

1. 补货按 15 tick + `thingIDNumber` 取模分散，避免所有桌布同 tick 集中；
2. `AllSlotCellsList` 缓存；`ThingsListAt` 无分配遍历；
3. 心情 Prefix 只在 `AteWithoutTable` 时执行，每顿饭一次；
4. 彩蛋思绪每 250 tick（RareTick）一次，空列表早退，遍历 `FreeColonistsSpawned`/`AllPawnsSpawned` 现成 List；
5. 距离用 `LengthHorizontalSquared`，无开方；
6. 续期用 `TryGainMemoryFast`，已有记忆只改 `age`；
7. 不引入每 tick 全图扫描、不 LINQ、不闭包。

---

## 八、兼容性与注意事项

1. **不加 `CompGatherSpot`**：否则 `IsTable=true`，场景生成/社交放松/仪式会把它当桌子。
2. **`Accepts` 必须位置判定**：这是阻止外部食物搬入的核心；写成只判 `def` 会引入无限食物搬运漏洞。
3. **`surfaceType=Eat` 副作用**：
   - `canOverlapZones` 自动 false；
   - 房间被 `RoomRoleWorker_DiningRoom` 判为餐厅；
   - 个别传送能力不能以该格为目标；
   - `AteWithoutTable` 只对 `needs.mood != null` 的小人有效。
4. **1x1 桌布边缘**：小人面向格可能落在桌布外，仍触发 `AteWithoutTable`；推荐 3x3。
5. **读档时序**：`SpawnSetup` 不补货，`_dirty` 延到首帧。
6. **其它 mod**：
   - 若其它 mod 用 `IsTable` 判定，桌布不受影响（未加 `CompGatherSpot`）；
   - 若其它 mod 用 `surfaceType==Eat` 判定，可能把桌布当桌子/餐厅表面，需实测；
   - 继承 `Building_Storage` 的方案会被 LWM Deep Storage 等 mod 的 Postfix 影响（vault 已踩过坑），1b 可避开。
7. **多线程**：桌布 Tick、Patch、MapComponent 均在主线程；不引入静态可变状态。
8. **存档兼容**：`foodDef` 用 `Scribe_Defs`，缺失 def 时回退 `MealSimple` 或 null。

---

## 九、已确认参数与待拍板

### 9.1 已确认

| 项 | 决定 |
|---|---|
| 存储身份 | 推荐方案 1b（自实现 `ISlotGroupParent`，不继承 `Building_Storage`） |
| 半径 50 | 小人也必须室外；用桌布中心点 |
| 彩蛋思绪范围 | 所有 pawn；要求桌布上有食物；范围固定不可配 |
| 桌子语义 | 不加 `CompGatherSpot`，不是原版 `IsTable` |
| `Accepts` | 按物品当前位置判定 |
| 补货 | 直接改 `stackCount`，绝不 spawn 第二叠 |
| 读档 | `SpawnSetup` 不补货，首帧 Tick 对账 |

### 9.2 待拍板（v1，已按推荐默认实施）

> v1 已按推荐默认实现并双版本编译通过、提交 `b154f740`：3x3、每建筑开关、携带保留负重、拆除保留食物、默认 `MealSimple`、思绪 +2/0.25 天/2500 tick、房间级豁免不加开关。以下保留为历史记录。

1. 尺寸：1x1 / 3x3 / 5x5（推荐 3x3）；
2. 开关粒度：每建筑 / 全局；是否影响 AutoItemCollector；
3. 右键携带：是否无视负重；携带一份还是全部；
4. 拆除/摧毁：食物保留在地上 / 清空；
5. 成本、研究、默认食物（推荐 `MealSimple`）、3x3 贴图、切换设定是否二次确认；
6. 切换设定时被预约或正在被吃的食物如何处理；
7. 彩蛋思绪：`baseMoodEffect`（+1/+2）、`durationDays`（0.25/0.5/1）、刷新间隔（600/2500 tick）、`showBubble`；
8. 房间级豁免是否加每桌布开关、是否要求 `ProperRoom`；
9. 是否保留 `surfaceType=Eat`（推荐保留）。

### 9.3 v2 已拍板（2026-12-07）

| 项 | 决定 |
|---|---|
| 桌面容量 | 由建筑占用格数决定，不写死尺寸/形状 |
| 每格设定 | 允许不同或相同食物；默认全空 |
| 数据模型 | 建筑本地坐标键 `Dictionary<IntVec3, ThingDef>` |
| 旋转 | `rotatable=true`，设定跟随建筑本地布局 |
| minify/重放 | 设定随建筑对象保留，重放后按本地键恢复 |
| 移除 | 立即销毁对应格食物 |
| 右侧列表 | 只显示已填项 + `n / Capacity` |
| 旧档迁移 | 旧 `foodDef` 填满所有占用格 |
| 拖拽排序 | 后续实现 |

---

## 十、实现步骤与文件清单

### 10.1 步骤

1. Def：建筑 `ThingDef`、思绪 `ThoughtDef`、Languages、纹理；
2. `Building_FoodTablecloth`（ISlotGroupParent、Tick、补货、设定、Gizmos、存档）；
3. `Dialog_FoodTablecloth`；
4. `Patch_CompRottable_Active`；
5. `Patch_AteWithoutTable_Room`；
6. `MapComponent_FoodTableclothAura`；
7. `FloatMenuOptionProvider_FoodTablecloth`；
8. 全部 `.cs` 加入 `.csproj`；
9. 双版本编译（Debug / Debug17），修编译错误；
10. 游戏内验证：生成、补货、拿走、切换设定、防腐、右键吃/携带、开关、自动吃、房间级豁免、室外 50 格、彩蛋思绪。

### 10.2 文件清单（计划）

```
Defs/ThingDefs_Buildings/Building_FoodTablecloth.xml
Defs/ThoughtDefs/Thoughts_FoodTablecloth.xml
Languages/ChineseSimplified (简体中文)/DefInjected/ThingDef/OT_Doraemon_FoodTablecloth.xml
Languages/ChineseSimplified (简体中文)/DefInjected/ThoughtDef/OT_Doraemon_FoodTableclothJoy.xml
Textures/Things/Building/Doraemon/FoodTablecloth.png
Source/FullyAutomaticOmniCrafter/Doraemon/Building_FoodTablecloth.cs
Source/FullyAutomaticOmniCrafter/Doraemon/Dialog_FoodTablecloth.cs
Source/FullyAutomaticOmniCrafter/Doraemon/MapComponent_FoodTableclothAura.cs
Source/FullyAutomaticOmniCrafter/Doraemon/Patch_CompRottable_Active.cs
Source/FullyAutomaticOmniCrafter/Doraemon/Patch_AteWithoutTable_Room.cs
Source/FullyAutomaticOmniCrafter/Doraemon/FloatMenuOptionProvider_FoodTablecloth.cs
```

---

## 十一、源码证据索引

| 机制 | 位置 |
|---|---|
| `ThingDef.IsTable` | `Source/Verse/ThingDef.cs:574-576` |
| `Thing.SpawnSetup` 注册 IHaulDestination | `Source/Verse/Thing.cs:600` |
| `CurrentHaulDestinationOf` | `Source/RimWorld/StoreUtility.cs:18` |
| `IsInValidBestStorage` | `Source/RimWorld/StoreUtility.cs` |
| `TryFindBestBetterStoreCellFor` 严格优先级 | `Source/RimWorld/StoreUtility.cs` |
| `NoStorageBlockersIn` | `Source/RimWorld/StoreUtility.cs:105` |
| `HaulPlaceBlockerIn` | `Source/Verse/GenPlace.cs` |
| `CheckMoveItemsAside` | `Source/Verse/GenSpawn.cs` |
| `ISlotGroupParent` | `Source/RimWorld/ISlotGroupParent.cs:13-32` |
| `Building_Storage` 实现参考 | `Source/RimWorld/Building_Storage.cs` |
| `CompRottable.Active` | `Source/RimWorld/CompRottable.cs` |
| `Toils_Ingest.FinalizeIngest` | `Source/RimWorld/Toils_Ingest.cs:364-367` |
| `Toils_Ingest.TryFindChairOrSpot` | `Source/RimWorld/Toils_Ingest.cs:108+` |
| `TryFindAdjacentIngestionPlaceSpot` | `Source/RimWorld/Toils_Ingest.cs` |
| `FindAdjacentEatSurface` | `Source/RimWorld/Toils_Ingest.cs:138` |
| `GenGrid.GetSurfaceType` | `Source/Verse/GenGrid.cs:180-196` |
| `MemoryThoughtHandler.TryGainMemory` | `Source/RimWorld/MemoryThoughtHandler.cs:117/125` |
| `MemoryThoughtHandler.TryGainMemoryFast` | `Source/RimWorld/MemoryThoughtHandler.cs:93` |
| `Thought_Memory.Renew/ShouldDiscard` | `Source/RimWorld/Thought_Memory.cs:34/84/86` |
| `MapComponent.MapComponentTick` | `Source/Verse/MapComponent.cs:20` |
| `MapPawns.FreeColonistsSpawned` | `Source/RimWorld/MapPawns.cs:242` |
| `IntVec3.LengthHorizontalSquared` | `Source/Verse/IntVec3.cs:39` |
| `Room.PsychologicallyOutdoors` | `Source/Verse/Room.cs:319` |
| `Room.ContainedThings<T>` | `Source/Verse/Room.cs:595` |
| `Room.ProperRoom` | `Source/Verse/Room.cs:424` |
| `Thing.GetRoom` | `Source/Verse/RegionAndRoomQuery.cs:46` |
| `FloatMenuOptionProvider` 自动发现 | `Source/RimWorld/FloatMenuMakerMap.cs` `Init` |
| `FloatMenuOptionProvider_PickUpItem` | `Source/RimWorld/FloatMenuOptionProvider_PickUpItem.cs` |
| `JobDriver_TakeCountToInventory` | `Source/RimWorld/JobDriver_TakeCountToInventory.cs` |
| `HaulAIUtility.PawnCanAutomaticallyHaulFast_NewTemp` | `Source/RimWorld/HaulAIUtility.cs` |
| `FoodUtility.BestFoodSourceOnMap` | `Source/RimWorld/FoodUtility.cs` |
| `SymbolResolver_RandomlyPlaceMealsOnTables` | `Source/RimWorld/BaseGen/` |
| `SymbolResolver_PlaceChairsNearTables` | `Source/RimWorld/BaseGen/` |
| 项目 vault 的 ISlotGroupParent 参考 | `Source/FullyAutomaticOmniCrafter/OuterrealmStorage/Building_OuterrealmVault.cs:78/370+` |
| 项目虚拟存储参考 | `Source/FullyAutomaticOmniCrafter/Building_VirtualStoreHost.cs` |
| 项目 FloatMenu provider 先例 | `Source/FullyAutomaticOmniCrafter/.../Patch_OmniResurrectorFloatMenu.cs` |

---

## 十二、未决问题记录

- 1x1 桌布是否值得支持（面向格问题）；
- 切换设定时被预约/被吃物品的销毁策略；
- 开关是否影响 AutoItemCollector（语义上应该影响，但需用户确认）；
- 彩蛋思绪是否要求“桌布上有食物”在每次检查时实时判断，还是用建筑缓存标志；
- 其它 mod（如 LWM Deep Storage）对 `ISlotGroupParent` 的 Postfix 兼容性，需实测。

---

## 十三、多格独立设定（v2）设计

> 本章为 2026-12-07 讨论并确认的方案，**已实现并双版本编译通过**；13.9 的映射验证需在游戏内完成。

### 13.1 核心数据模型

v1 使用单个 `ThingDef foodDef` 决定所有格的食物。v2 改为按格存储：

```csharp
// 键：建筑本地格坐标（相对 Position，并按当前 Rotation 归一化）
// 值：该格设定的食物；缺失 = 空槽，不补货
private Dictionary<IntVec3, ThingDef> cellFoods;
```

- 容量 = `AllSlotCellsList().Count`，由 `GenAdj.CellsOccupiedBy(this)` 派生，任意 1x1 / 1xN / NxN 都成立；
- 每格允许不同食物，也允许同种食物占多格；
- 默认空：新建筑不填 `MealSimple`；
- 存档：`Scribe_Collections.Look<IntVec3, ThingDef>(ref cellFoods, "cellFoods", LookMode.Value, LookMode.Def);`（`Dictionary<IntVec3, T>` 存档先例：`Source/RimWorld/Planet/Gravship.cs:192`）。

### 13.2 世界格 ↔ 本地键

```csharp
IntVec3 local = (cell - Position).RotatedBy(Rotation.Opposite); // 世界格 → 本地键
IntVec3 cell  = Position + local.RotatedBy(Rotation);            // 本地键 → 世界格
```

- `IntVec3.RotatedBy(Rot4)`：`Source/Verse/IntVec3Utility.cs:38`；
- `Rot4.Opposite`：`Source/Verse/Rot4.cs:232`；
- `GenAdj.CellsOccupiedBy(Thing)` 内部把 `Thing.Position` 当基准，并用 `AdjustForRotation` 处理旋转与偶数尺寸取整（`Source/Verse/GenAdj.cs:111-136`）。因此**不要假设本地坐标范围是 `0..size-1`**，每次都从当前占用格反算；
- `Normalize` 对每个反算出的 local 再做一次正向映射，确认落在 `OccupiedRect()` 内，避免取整误差误删。

### 13.3 旋转语义（`rotatable=true`）

- Def 增加 `<rotatable>true</rotatable>`；
- 语义：设定跟随**建筑本地布局**，而不是地图固定方位；
- 1x2 竖放转横放时，两个本地键仍在，只是映射到旋转后的两格；
- 3x3 旋转后 9 个本地键完整；
- 蓝图放置时的旋转在建成时写入 `Rotation`，`SpawnSetup` 按它归一化；
- `GenAdj.CellsOccupiedBy` 的遍历顺序随 `Rotation` 变化，因此 UI 槽位顺序必须按**本地坐标排序**（例如 z 优先、x 次之），不能用世界格顺序。

### 13.4 minify / 重新放置 / 读档

- `MinifyUtility.MakeMinified` 先 `DeSpawnOrDeselect`，再把建筑对象放入 `MinifiedThing.InnerThing`（`Source/RimWorld/MinifyUtility.cs:15-33`）；
- `MinifiedThing.ExposeData` 用 `Scribe_Deep` 保存 `innerContainer`，建筑（含 `cellFoods`）随对象存档；
- minify 期间 `Spawned=false`：`AllSlotCellsList()` 为空，**禁止 Normalize / 补货**，否则会误清字典；
- 重新放置后 `SpawnSetup` 重建 cells 缓存，按本地键恢复；`Normalize` 只删除当前尺寸/形状不存在的键；
- 食物不随建筑 minify，留在地图原地；重放后桌布为空，首帧 Tick 按设定补货；
- 旧档迁移：旧 `foodDef` 单值 → 给所有当前占用格的本地键填同值；
- 新建筑默认空（0 / Capacity）。

### 13.5 三栏 Dialog

| 区域 | 宽度 | 内容 |
|---|---|---|
| 左 | 170 | 分类树（`ThingCategoryDef.childCategories` 递归，`CategoryHasFood` 过滤空分类） |
| 中 | 自适应 | 顶部搜索框 + 当前分类下的物品列表 |
| 右 | 220 | 「已填 n / Capacity」+ 已填项列表（本地序号 + 图标 + 名称 + X 移除） |

- 右侧只显示已填项，空槽不显示；
- 中间点选 → 按本地排序找第一个空键加入；已满时灰显或提示；
- 右侧点移除 → 删除本地键，立即销毁该格食物，不补货；
- 同种食物可重复选择（不做去重）；
- 拖拽排序后续实现：数据结构已是本地键，交换两个键的值即可。

### 13.6 Building 改动点

- `int Capacity => AllSlotCellsList().Count;`
- `ThingDef FoodDefAt(IntVec3 cell)`：反算 local 查字典；
- `bool AddFood(ThingDef def)`：找第一个空本地格写入；
- `void SetFoodAt(IntVec3 cell, ThingDef def)`：覆盖设定，销毁该格旧食物并立即补；
- `void RemoveAt(IntVec3 cell)`：删除键，立即销毁该格食物；
- `CheckAndFill`：遍历占用格，按 `FoodDefAt` 逐格保留/销毁/补满；空键跳过；
- `Accepts`：`thing.def == FoodDefAt(thing.Position)`，`allowHaulAway` 分支不变；
- `HasFood`：任一已配置格上实际存在对应食物；
- `ExposeData`：字典 + 旧 `foodDef` 迁移标记；
- `SpawnSetup`：不再默认 `MealSimple`，只置 `dirty`；
- Gizmo 入口不变，`SetFoodDef` 由 `AddFood` / `SetFoodAt` 组合取代。

### 13.7 `rotatable` 的 Def / 图形注意

- 7 个尺寸变体共用 `OT_Doraemon_FoodTableclothBase`：`size` / `graphicData.texPath` / `drawSize` / `uiIconPath` 每变体写；`building`、`statBases`、`costList`、`graphicClass` 等继承基类（`statBases`/`costList` 统一采用 1x1 数值）；
- `Graphic_Single` 支持旋转绘制，无需换 `graphicClass`；
- `surfaceType=Eat`、`passability`、`canOverlapZones` 与旋转无关；
- `ISlotGroupParent` / `Accepts` / 补货逻辑不依赖朝向。

### 13.8 兼容性与影响面

- `MapComponent_FoodTableclothAura` 的 `HasFood` 改为「任一格有食物」；
- `Patch_CompRottable_Active`、`Patch_AteWithoutTable_Room`、右键携带 provider 不依赖单一 `foodDef`；
- 存储身份、Critical 优先级、位置判定 `Accepts`、防腐、心情/彩蛋机制保持 v1 不变；
- 无新增 Harmony、无新增 Def 类型；仅改 Building 坐标映射、Dialog UI、Def `rotatable` 与各尺寸 `drawSize`。

### 13.9 待游戏内验证点

1. 偶数尺寸旋转 90° 时 `AdjustForRotation` 的基准取整，需用 1x2、2x2、2x3、3x3 验证 local 反算与正向映射严格互逆；
2. 旋转已建成建筑在原版通常不可直接操作，主要验证「蓝图放置旋转」与「minify 后安装」两条路径；
3. minify 期间不补货、不 Normalize；
4. 槽位列表按本地顺序后，旋转不应打乱显示顺序；
5. 旧档迁移后旧 3x3 桌布外观保持不变；
6. 7 个变体在建筑菜单合并为一个「美食桌布」下拉，能正确生成各自蓝图；
7. 室外桌布格上的食物不再显示「老化中 室外」；
8. 站在多格桌布任意一侧边缘（含旋转后）都应能获得彩蛋思绪 / 免疫「在地上吃饭」。

### 13.10 尺寸变体与建筑菜单下拉（v2.1）

- 变体：`1x1`、`1x2`、`1x3`、`2x2`、`2x3`、`3x3`（原 defName）、`5x5`；`OT_Doraemon_FoodTableclothBase` 为 abstract 公共基类。
- `DesignatorDropdownGroupDef`：`OT_Doraemon_FoodTableclothGroup`，`label=food tablecloth`，`iconSource=Placed`，默认非网格菜单（列表式下拉）；中英 DefInjected 在 `DefInjected/DesignatorDropdownGroupDef/`。
- `preventDeteriorationOnTop=true` 统一写在基类 `<building>`（7 变体继承），修复室外 HP 老化（与 `CompRottable` 的腐烂是两套系统）。
- 距离判定统一改为 `CellRect.ClosestDistSquaredTo`（`CellRect.cs:706`），修复「多格桌布边缘偶尔不触发」的问题。

### 13.11 桌面叠放（v2.2，方案 A）

- 目标：让桌布可以直接铺在原版桌子（及其他家具）上，视觉上覆盖桌面，并且能放在任意地形。
- 最终做法（2026-12-08 定稿）：在基类 `OT_Doraemon_FoodTableclothBase` 顶层统一加三字段，7 个变体继承：
  - `<clearBuildingArea>false</clearBuildingArea>`：关键修复。`GenConstruct.BlocksConstruction`（`GenConstruct.cs:664`）在 `!clearBuildingArea` 时直接返回 false，不再把脚下 `Fillage>=Partial` 的桌子当阻挡物；否则会走 `FirstBlockingThing` → `HandleBlockingThingJob` 生成 `Deconstruct` 拆桌。
  - `<terrainAffordanceNeeded IsNull="True" />`：任意地形。`CanBuildOnTerrain`（`GenConstruct.cs:157-192`）在 `GetTerrainAffordanceNeed` 返回 null 时跳过整段地形检查，直接返回 true。
  - `<building><isEdifice>false</isEdifice><maxItemsInCell>1</maxItemsInCell><preventDeteriorationOnTop>true</preventDeteriorationOnTop></building>`（全部写在基类，7 变体已不再写 `<building>`，XmlInheritance 递归合并）：`GenSpawn.SpawningWipes`（`GenSpawn.cs:393`）只有 `def1.IsEdifice()` 为真才 wipe 旧 edifice；非 edifice 桌布不会摧毁桌子，`SpawnSetup` 也不注册 edificeGrid。
  - 不照抄长明书灯的 `passability=Standable`、`blocksAltitudes`：会改变通行或与层绑定；`altitudeLayer=BuildingOnTop` 已采用（见下，食物 `Item` 更高，不会被盖，此前判断有误）。
- 排查过程中新增的 `Patch_SpawningWipes_FoodTablecloth.cs`、`Patch_DiagnoseDestroy_FoodTablecloth.cs` 两个诊断补丁已在 2026-12-08 删除；功能 C# 全部保留。
- 视觉（2026-12-08 最终方案）：原版桌子 `drawerType=MapMeshOnly`；桌布保持继承的 `MapMeshOnly`，只把基类 `<altitudeLayer>` 抬到 `BuildingOnTop`。`SectionLayer_Things` 的 mesh 顶点高度取自 `Thing.DrawPos`（即 `altitudeLayer`），桌布比桌子（`Building`）更高、深度更近，即使桌子后打印也会被深度测试挡住；食物是 `Item`（高于 `BuildingOnTop`，且 `RealtimeOnly` 在网格层之后绘制），仍显示在桌布上方。曾试 `drawerType=RealtimeOnly` + 同高度，实测仍被桌子完全遮挡（共面深度），故放弃；也无需 `RefreshFoodDrawOrder`。贴图只需画「布面」，`castEdgeShadows=false`、`staticSunShadowHeight=0`。
- 副作用（可接受）：
  - `GetEdifice` 仍返回下方桌子；`GetMaxItemsAllowedInCell` 取桌子的 `maxItemsInCell`（默认 1，与桌布原设定一致）。
  - 手动直放物品可能绕过桌布的 `Accepts`（自动搬运仍走 `SlotGroupParentAt` → 桌布 `Accepts`）。
  - 同格点击优先选中桌布；需拆桌布后才能选中桌子。
  - 拆掉桌子后桌布留在地上继续工作；拆掉桌布后桌子保留。
  - `terrainAffordanceNeeded=null` 后水面也能放；如需排除水面需另加轻量 `PlaceWorker`（未实施）。
- 状态：基类字段已落盘，1.6/1.7 双版本编译 0 错误；待游戏内验证「桌上不拆桌、沙地/岩石/水面可放、视觉覆盖、存储/进食/右键、拆装与旧档」。

### 13.12 实时层与食物可见性（v2.2.1）

- `DrawerType` 四种：`None`（不绘制）、`RealtimeOnly`（只进 `DynamicDrawManager`，按注册顺序绘制）、`MapMeshOnly`（只进 `SectionLayer_Things`，按格子顺序打印）、`MapMeshAndRealTime`（网格层画主体，实时层只处理剪影/附加效果；`Thing.cs:1001` 的 `Graphic.Draw` 只在 `RealtimeOnly` 或未 Spawn 时执行，不会重复画主体）。
- 食物默认 `RealtimeOnly`（`ThingDef.cs:111`），与桌布在同一 `drawThings` 列表；`RegisterDrawable` 只是 `Add`，无 altitudeLayer 排序。桌布先 spawn、补货食物后注册 → 食物后画，显示在桌布之上。
- 最终方案（2026-12-08）：不必改 `drawerType`。只把 `altitudeLayer` 抬到 `BuildingOnTop` 即可——网格顶点高度来自 `Thing.DrawPos`，桌布高于桌子（`Building`），深度测试胜出；食物 `Item` 更高且实时层后画，仍在桌布上。`RealtimeOnly` 反而引入实时绘制与顺序竞争（重放时食物可能先注册被盖、需刷新注册顺序），已回退删除 `RefreshFoodDrawOrder` 方法。
- 重放/读档时已有食物可能先于桌布注册，桌布会盖住食物；`Building_FoodTablecloth.SpawnSetup` 末尾调用 `RefreshFoodDrawOrder()`，对格上已有食物 `DeRegisterDrawable` + `RegisterDrawable` 重排到列表末尾。正常补货的新食物天然在末尾，无需处理。
- 状态：已落盘，1.6/1.7 双版本编译 0 错误；待游戏内验证「桌子不外露、食物在桌布上」。

---

*本文档记录截至 2026-12-08 的设计与实现状态：v1 已实现并提交 `b154f740`；v2（任意尺寸 + 每格独立设定）、v2.1（7 个尺寸变体 + 下拉菜单、室外 HP 老化修复、最近格距离修复）与 v2.2（`isEdifice=false` + `clearBuildingArea=false` + `terrainAffordanceNeeded=null`，可铺桌面、可放任意地形，诊断补丁已删）、v2.2.1（`altitudeLayer=BuildingOnTop`，修复桌上显示不全）已实现、双版本编译通过，待游戏内验证。*

### 13.13 选择食物界面交互增强（v2.3，2026-12-15）

- 中栏列表每一行：
  - 悬停在条目区域（图标 + 名称，不含 i 按钮）时，通过 `TooltipHandler.TipRegion(clickRect, def.DescriptionDetailed)` 显示原版物品介绍；
  - 行末尾新增原版 `Widgets.InfoCardButton(infoRect, def)` i 按钮（24×24，行高 32 内垂直居中），点击打开 `Dialog_InfoCard(def)` 详细信息卡；
  - 行点击添加区域改为 `row.width - InfoButtonSize`，与 i 按钮互不重叠，点击 i 不会误触添加食物；满槽灰罩改到按钮之前绘制，避免压住按钮。
- 左栏分类栏正上方（“食物分类”标题与“全部食物”按钮之前）新增按钮，切换 `showSubcategoryItems`（默认开）：
  - 开：选中分类时列出该分类及其所有后代子类中的食品（自行递归 `childThingDefs` / `childCategories` 子树判断，不依赖原版仅在解析期构建的 `allChildThingDefsCached`）；
  - 关：只列出直接挂在 `selectedCategory.childThingDefs` 中的食品；
  - 按钮文案与悬停说明走 i18n：`FoodTablecloth_ShowSubcategoriesOn/Off/Desc`（中英文 Keyed 已补）；
  - `EnsureFiltered` 的缓存键加入 `selectedCategory` 与 `showSubcategoryItems`，状态变化即重建列表。
- 改动文件：`Source/FullyAutomaticOmniCrafter/Doraemon/Dialog_FoodTablecloth.cs`、`Languages/ChineseSimplified (简体中文)/Keyed/FoodTablecloth.xml`、`Languages/English/Keyed/FoodTablecloth.xml`。
- 编译：1.6 Debug 与 1.7 Debug17 均通过（0 错误），产物已更新落盘至 `1.6/Assemblies`、`1.7/Assemblies`。未做游戏内实测。

### 13.14 账单存储下拉空分组标签崩溃修复（2026-12-16）

- 现象：建造美食桌布后，工作台账单窗口 `Dialog_BillConfig` 的存放地点下拉报 `System.ArgumentNullException: Value cannot be null. (Parameter 'key')`，栈顶为 `Dictionary.ContainsKey` ← `Dialog_BillConfig.FillOutputDropdownOptions`。
- 原因：`Building_FoodTablecloth` 实现 `ISlotGroupParent` 但未继承 `Building_Storage`，Spawn 后其 `SlotGroup` 会进入 `HaulDestinationManager` 的优先级列表；原版 `FillOutputDropdownOptions` 对非 `Building_Storage`（或 `IRenameable`）的分组直接调用 `slotGroup.GroupingLabel` 作为字典键。桌布 Def 未配置 `groupingLabel`，原属性直接返回 `def.building.groupingLabel` 得到 `null`，导致 `ContainsKey(null)` 抛异常。
- 修复：`Building_FoodTablecloth.GroupingLabel` 在 `def.building.groupingLabel` 为空时回退到 `SlotYielderLabel()`（即 `LabelCap`）。属运行时属性，不写入存档，对旧存档中已存在的桌布同样生效；未改继承关系、存档结构或 UI。副作用是桌布会出现在账单取料/存放下拉中，存放仍被 `Accepts` 拒绝，不会吞入物品。
- 验证：1.6 Debug / 1.7 Debug17 双版本编译通过（0 错误），并已反编译确认产物包含回退逻辑；未做游戏内实测。
- 注意：存档中 Eternal Science 的导弹库 `EternalScienceofLostS1ght.Building_BallisticMissileStorage` 同样未继承 `Building_Storage`、`GroupingLabel` 直接取 `def.building?.groupingLabel`，且其 1.7 Def 未配置 `groupingLabel`，会独立触发同一异常；不属本模组修复范围，需另修其 Def 或属性回退。