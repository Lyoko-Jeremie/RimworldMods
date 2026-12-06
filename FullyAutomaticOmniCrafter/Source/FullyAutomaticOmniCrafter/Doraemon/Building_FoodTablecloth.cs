using System.Collections.Generic;
using RimWorld;
using Verse;

namespace OuterrealmTech_Doraemon
{
    /// <summary>
    /// 美食桌布：地毯形建筑，自带只出不进的食品存储。
    /// 食物真实 spawn 在建筑占用的格子上；每格一叠满堆，拿走/吃掉后自动补满。
    /// 通过自实现 ISlotGroupParent 获得“已存储”身份，用位置判定 Accepts 阻止外部食物被搬入，
    /// 并用 StoragePriority.Critical 避免被更高优先级的存储吸走。
    /// </summary>
    public class Building_FoodTablecloth : Building, ISlotGroupParent
    {
        private const int ReconcileInterval = 15;

        private ThingDef foodDef;
        private SlotGroup slotGroup;
        private StorageSettings settings;
        private List<IntVec3> cells;
        private bool dirty = true;
        private bool allowHaulAway;

        public Building_FoodTablecloth()
        {
            slotGroup = new SlotGroup(this);
            settings = new StorageSettings(this);
            settings.Priority = StoragePriority.Critical;
            // 过滤全部禁止：外部放入由 Accepts 的位置判定拒绝，这里只用于隐藏/锁定存储设置。
            settings.filter.SetDisallowAll();
        }

        /// <summary>当前设定的食物。null 表示未设定，不生成。</summary>
        public ThingDef FoodDef => foodDef;

        /// <summary>临时允许把桌上食物搬到其他存储区。</summary>
        public bool AllowHaulAway => allowHaulAway;

        /// <summary>每格最多一叠。</summary>
        public override int MaxItemsInCell => 1;

        /// <summary>桌布格上是否已有当前设定的食物（彩蛋思绪/心情判定用）。</summary>
        public bool HasFood
        {
            get
            {
                if (!Spawned || foodDef == null)
                {
                    return false;
                }
                List<IntVec3> slotCells = AllSlotCellsList();
                for (int i = 0; i < slotCells.Count; i++)
                {
                    List<Thing> things = Map.thingGrid.ThingsListAt(slotCells[i]);
                    for (int j = 0; j < things.Count; j++)
                    {
                        Thing thing = things[j];
                        if (thing.def == foodDef && thing.stackCount > 0)
                        {
                            return true;
                        }
                    }
                }
                return false;
            }
        }

        /// <summary>是否为可放进桌布的食品。</summary>
        public static bool IsValidFood(ThingDef def)
        {
            return def != null
                && def.category == ThingCategory.Item
                && def.ingestible != null
                && def.IsWithinCategory(ThingCategoryDefOf.Foods)
                && def.EverHaulable;
        }

        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        {
            base.SpawnSetup(map, respawningAfterLoad);
            cells = null;
            // 新放置时给一个默认食物（简单餐），避免桌布空着等玩家选择。
            if (foodDef == null)
            {
                foodDef = ThingDefOf.MealSimple;
            }
            // 读档时建筑先于地图物品加载，禁止在这里补货；延到首帧 Tick。
            dirty = true;
            map.GetComponent<MapComponent_FoodTableclothAura>()?.Register(this);
        }

        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        {
            Map?.GetComponent<MapComponent_FoodTableclothAura>()?.Unregister(this);
            base.DeSpawn(mode);
            cells = null;
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Defs.Look(ref foodDef, "foodDef");
            Scribe_Values.Look(ref allowHaulAway, "allowHaulAway", false);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (!IsValidFood(foodDef))
                {
                    foodDef = null;
                }
                cells = null;
                dirty = true;
            }
        }

        protected override void Tick()
        {
            base.Tick();
            if (!Spawned)
            {
                return;
            }
            // 15 tick 对账一次，用 thingIDNumber 打散，避免所有桌布同 tick 集中生成。
            if (!dirty && (Find.TickManager.TicksGame + thingIDNumber) % ReconcileInterval != 0)
            {
                return;
            }
            dirty = false;
            CheckAndFill();
        }

        /// <summary>对账：销毁异类食品、补满当前设定食物、空格生成满堆。</summary>
        private void CheckAndFill()
        {
            if (foodDef == null || !Spawned || Map == null)
            {
                return;
            }
            List<IntVec3> slotCells = AllSlotCellsList();
            for (int i = 0; i < slotCells.Count; i++)
            {
                IntVec3 cell = slotCells[i];
                List<Thing> things = Map.thingGrid.ThingsListAt(cell);
                Thing existing = null;
                // 倒序遍历：Destroy 会从 ThingGrid 列表移除元素。
                for (int j = things.Count - 1; j >= 0; j--)
                {
                    Thing thing = things[j];
                    if (thing.def.category != ThingCategory.Item)
                    {
                        continue;
                    }
                    if (thing.def == foodDef)
                    {
                        existing = thing;
                        continue;
                    }
                    if (thing.def.ingestible != null)
                    {
                        // 切换设定后留下的旧食物：立即移除，随后补满新设定。
                        thing.Destroy(DestroyMode.Vanish);
                    }
                }
                if (existing != null)
                {
                    int limit = existing.def.stackLimit;
                    if (existing.stackCount < limit)
                    {
                        existing.stackCount = limit;
                    }
                    continue;
                }
                if (CellHasAnyItem(cell))
                {
                    // 格子上有非食品物品，跳过，避免顶掉玩家放置物。
                    continue;
                }
                Thing food = ThingMaker.MakeThing(foodDef, null);
                food.stackCount = foodDef.stackLimit;
                GenSpawn.Spawn(food, cell, Map);
            }
        }

        private bool CellHasAnyItem(IntVec3 cell)
        {
            List<Thing> things = Map.thingGrid.ThingsListAt(cell);
            for (int i = 0; i < things.Count; i++)
            {
                if (things[i].def.category == ThingCategory.Item)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>切换设定：销毁不符合新设定的食物，并立即补满。</summary>
        public void SetFoodDef(ThingDef def)
        {
            if (!IsValidFood(def))
            {
                return;
            }
            foodDef = def;
            if (!Spawned || Map == null)
            {
                dirty = true;
                return;
            }
            List<IntVec3> slotCells = AllSlotCellsList();
            for (int i = 0; i < slotCells.Count; i++)
            {
                List<Thing> things = Map.thingGrid.ThingsListAt(slotCells[i]);
                for (int j = things.Count - 1; j >= 0; j--)
                {
                    Thing thing = things[j];
                    if (thing.def.category == ThingCategory.Item && thing.def.ingestible != null && thing.def != foodDef)
                    {
                        thing.Destroy(DestroyMode.Vanish);
                    }
                }
            }
            dirty = false;
            CheckAndFill();
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (Gizmo gizmo in base.GetGizmos())
            {
                yield return gizmo;
            }
            yield return new Command_Action
            {
                defaultLabel = "FoodTablecloth_SelectFood".Translate(),
                defaultDesc = "FoodTablecloth_SelectFoodDesc".Translate(),
                icon = BaseContent.WhiteTex,
                action = () => Find.WindowStack.Add(new Dialog_FoodTablecloth(this))
            };
            yield return new Command_Toggle
            {
                defaultLabel = "FoodTablecloth_AllowHaulAway".Translate(),
                defaultDesc = "FoodTablecloth_AllowHaulAwayDesc".Translate(),
                icon = BaseContent.WhiteTex,
                isActive = () => allowHaulAway,
                toggleAction = () =>
                {
                    allowHaulAway = !allowHaulAway;
                    Notify_SettingsChanged();
                }
            };
        }

        // ── ISlotGroupParent ───────────────────────────────────────────────

        public bool IgnoreStoredThingsBeauty => true;

        public IEnumerable<IntVec3> AllSlotCells()
        {
            if (!Spawned)
            {
                yield break;
            }
            foreach (IntVec3 cell in GenAdj.CellsOccupiedBy(this))
            {
                yield return cell;
            }
        }

        public List<IntVec3> AllSlotCellsList()
        {
            if (cells == null)
            {
                cells = new List<IntVec3>(def.size.x * def.size.z);
                foreach (IntVec3 cell in AllSlotCells())
                {
                    cells.Add(cell);
                }
            }
            return cells;
        }

        public void Notify_ReceivedThing(Thing newItem)
        {
        }

        public void Notify_LostThing(Thing newItem)
        {
        }

        public string SlotYielderLabel()
        {
            return LabelCap;
        }

        public string GroupingLabel => def.building.groupingLabel;

        public int GroupingOrder => def.building.groupingOrder;

        public SlotGroup GetSlotGroup()
        {
            return slotGroup;
        }

        // ── IStoreSettingsParent ──────────────────────────────────────────

        bool IStoreSettingsParent.StorageTabVisible => false;

        public StorageSettings GetStoreSettings()
        {
            return settings;
        }

        public StorageSettings GetParentStoreSettings()
        {
            return StorageSettings.EverStorableFixedSettings();
        }

        public void Notify_SettingsChanged()
        {
            if (Spawned && slotGroup != null && Map != null)
            {
                Map.listerHaulables.Notify_SlotGroupChanged(slotGroup);
            }
        }

        // ── IHaulDestination ──────────────────────────────────────────────

        public bool HaulDestinationEnabled => true;

        /// <summary>
        /// 只接受“已经站在本桌布格上”的当前设定食物。
        /// 外部食物当前位置不在格上，永远返回 false，因此不会被搬入。
        /// allowHaulAway 开启时连桌上食物也返回 false，使其不再被视为“已存储”，从而可被搬走。
        /// </summary>
        public bool Accepts(Thing thing)
        {
            if (thing == null || !thing.Spawned || thing.Map != Map)
            {
                return false;
            }
            if (allowHaulAway)
            {
                return false;
            }
            if (thing.def != foodDef)
            {
                return false;
            }
            return this.OccupiedRect().Contains(thing.Position);
        }
    }
}
