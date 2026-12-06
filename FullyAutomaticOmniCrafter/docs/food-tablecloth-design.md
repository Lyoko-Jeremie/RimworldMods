# 美食桌布（Food Tablecloth）设计文档

> 项目：FullyAutomaticOmniCrafter（超维科技）
> 适用版本：RimWorld 1.6 / 1.7（源码依据以 1.7 反编译源码为主，1.6 关键链路一致）
> 状态：设计阶段，**尚未实现任何代码**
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
| 14 | 彩蛋思绪定时获得 | `ThoughtDef` + `MapComponent` 每 2500 tick + `TryGainMemoryFast` |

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
- `MapComponent.MapComponentTick` 每 2500 tick 检查一次；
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

    // ② 双方室外 + 半径 50（中心点）
    Room clothRoom = cloth.GetRoom();
    bool clothOutdoors = clothRoom == null || clothRoom.PsychologicallyOutdoors;
    if (pawnOutdoors && clothOutdoors
        && (pawn.Position - cloth.Position).LengthHorizontalSquared <= 2500)
        return false;
}
return true;
```

依据：

- `Room.PsychologicallyOutdoors`：`Source/Verse/Room.cs:319`；
- `IntVec3.LengthHorizontalSquared`：`Source/Verse/IntVec3.cs:39`；
- `Thing.GetRoom()`：`Source/Verse/RegionAndRoomQuery.cs:46`；
- 每顿饭最多一次，非热路径。

---

## 四、Def 设计

### 4.1 建筑 `ThingDef`

文件：`Defs/ThingDefs_Buildings/Building_FoodTablecloth.xml`（路径按项目现有结构）

```xml
<ThingDef ParentName="FurnitureBase">
  <defName>OT_Doraemon_FoodTablecloth</defName>
  <label>food tablecloth</label>
  <description>...</description>
  <thingClass>OuterrealmTech_Doraemon.Building_FoodTablecloth</thingClass>
  <category>Building</category>
  <size>(3,3)</size>
  <graphicData>
    <texPath>Things/Building/Doraemon/FoodTablecloth</texPath>
    <graphicClass>Graphic_Single</graphicClass>
    <drawSize>(3,3)</drawSize>
  </graphicData>
  <altitudeLayer>Building</altitudeLayer>
  <fillPercent>0.1</fillPercent>
  <passability>PassThroughOnly</passability>
  <pathCost>1</pathCost>
  <surfaceType>Eat</surfaceType>
  <blockLight>false</blockLight>
  <blockWind>false</blockWind>
  <castEdgeShadows>false</castEdgeShadows>
  <staticSunShadowHeight>0</staticSunShadowHeight>
  <canOverlapZones>false</canOverlapZones>
  <rotatable>false</rotatable>
  <tickerType>Normal</tickerType>
  <terrainAffordanceNeeded>Light</terrainAffordanceNeeded>
  <designationCategory>OmniCrafter_Category</designationCategory>
  <minifiedDef>MinifiedThing</minifiedDef>
  <building>
    <maxItemsInCell>1</maxItemsInCell>
  </building>
  <comps>
    <!-- 不要加 CompGatherSpot！ -->
  </comps>
</ThingDef>
```

要点：

- `surfaceType=Eat`：让桌上/面向格 `HasEatSurface` 为 true，并让房间被判为餐厅；
- `passability=PassThroughOnly`：地毯可走；`canOverlapZones` 会被自动置 false；
- `tickerType=Normal`：必须有，否则不 `Tick`；
- `rotatable=false`：`AllSlotCellsList` 可安全缓存；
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

参数（待最终拍板）：`durationDays=0.25`（6 小时）、`baseMoodEffect=+2`、刷新间隔 2500 tick。

### 4.3 Languages

- 建筑 label/description：`Languages/ChineseSimplified (简体中文)/DefInjected/ThingDef/OT_Doraemon_FoodTablecloth.xml`
- 思绪：`Languages/ChineseSimplified (简体中文)/DefInjected/ThoughtDef/OT_Doraemon_FoodTableclothJoy.xml`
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
- 同房间 / 双方室外 + 50 格中心点；
- 每顿饭一次，非热路径。

### 5.5 `MapComponent_FoodTableclothAura`

文件：`Source/FullyAutomaticOmniCrafter/Doraemon/MapComponent_FoodTableclothAura.cs`

```csharp
public class MapComponent_FoodTableclothAura : MapComponent
{
    private const int CheckInterval = 2500;
    private const int AuraRadiusSq = 25;
    public readonly List<Building_FoodTablecloth> Cloths = new List<Building_FoodTablecloth>();
    // MapComponentTick：降频遍历 AllPawnsSpawned
}
```

- `Cloths` 由建筑 `SpawnSetup` / `DeSpawn` 维护；
- `FinalizeInit` 时用 `map.listerBuildings.AllBuildingsColonistOfClass<Building_FoodTablecloth>()` 重建一次，防读档遗漏；
- 每 2500 tick：
  - 空列表早退；
  - 遍历 `map.mapPawns.AllPawnsSpawned`，跳过 `needs?.mood == null`；
  - 命中：同房间，或 5 格内且桌布上有食物；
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
4. 彩蛋思绪每 2500 tick 一次，空列表早退，遍历 `FreeColonistsSpawned`/`AllPawnsSpawned` 现成 List；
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

### 9.2 待拍板

1. 尺寸：1x1 / 3x3 / 5x5（推荐 3x3）；
2. 开关粒度：每建筑 / 全局；是否影响 AutoItemCollector；
3. 右键携带：是否无视负重；携带一份还是全部；
4. 拆除/摧毁：食物保留在地上 / 清空；
5. 成本、研究、默认食物（推荐 `MealSimple`）、3x3 贴图、切换设定是否二次确认；
6. 切换设定时被预约或正在被吃的食物如何处理；
7. 彩蛋思绪：`baseMoodEffect`（+1/+2）、`durationDays`（0.25/0.5/1）、刷新间隔（600/2500 tick）、`showBubble`；
8. 房间级豁免是否加每桌布开关、是否要求 `ProperRoom`；
9. 是否保留 `surfaceType=Eat`（推荐保留）。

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

*本文档记录截至 2026-12-06 的设计讨论；实现前需用户对 9.2 的待拍板项给出最终决定。*
