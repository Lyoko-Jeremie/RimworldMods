using System.Collections.Generic;
using RimWorld;
using Verse;

namespace OuterrealmTech_Doraemon
{
    /// <summary>
    /// 美食桌布：地毯形建筑，自带只出不进的食品存储。
    /// 食物真实 spawn 在建筑占用的格子上；每格一叠满堆，拿走/吃掉后自动补满。
    /// v2：每一格可以独立设定一种食物（可重复），数据以建筑本地坐标存储，
    /// 因此支持任意尺寸、旋转、minify 重放与读档。
    /// 通过自实现 ISlotGroupParent 获得“已存储”身份，用位置判定 Accepts 阻止外部食物被搬入，
    /// 并用 StoragePriority.Critical 避免被更高优先级的存储吸走。
    /// </summary>
    public class Building_FoodTablecloth : Building, ISlotGroupParent
    {
        private const int ReconcileInterval = 15;

        /// <summary>
        /// 键 = 建筑本地格坐标（相对 Position，并按 Rotation 归一化），值 = 该格设定的食物。
        /// 缺失 = 空槽，不补货。用本地坐标而不是世界坐标，minify 重放/旋转后设定仍跟随建筑。
        /// </summary>
        private Dictionary<IntVec3, ThingDef> cellFoods;

        /// <summary>旧版本单一 foodDef，仅用于旧存档迁移。</summary>
        private ThingDef legacyFoodDef;
        private bool needMigrateLegacy;
        private bool normalizePending;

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

        /// <summary>桌布容量：占用格数（1x1=1、3x3=9、5x5=25）。</summary>
        public int Capacity => Spawned ? AllSlotCellsList().Count : 0;

        /// <summary>临时允许把桌上食物搬到其他存储区。</summary>
        public bool AllowHaulAway => allowHaulAway;

        /// <summary>每格最多一叠。</summary>
        public override int MaxItemsInCell => 1;

        /// <summary>世界格 → 建筑本地键。</summary>
        private IntVec3 ToLocal(IntVec3 cell)
        {
            return (cell - Position).RotatedBy(Rotation.Opposite);
        }

        /// <summary>建筑本地键 → 世界格。</summary>
        private IntVec3 ToWorld(IntVec3 local)
        {
            return Position + local.RotatedBy(Rotation);
        }

        /// <summary>取某世界格上设定的食物；空槽返回 null。</summary>
        public ThingDef FoodDefAt(IntVec3 cell)
        {
            if (cellFoods == null)
            {
                return null;
            }
            return cellFoods.TryGetValue(ToLocal(cell), out ThingDef def) ? def : null;
        }

        /// <summary>
        /// 按建筑本地坐标顺序返回占用格（z 优先、x 次之）。
        /// 旋转世界格顺序会变，用本地顺序可让 UI 槽位保持稳定。
        /// </summary>
        public List<IntVec3> GetOrderedCells()
        {
            List<IntVec3> ordered = new List<IntVec3>(AllSlotCellsList());
            ordered.Sort((a, b) =>
            {
                IntVec3 la = ToLocal(a);
                IntVec3 lb = ToLocal(b);
                int compare = la.z.CompareTo(lb.z);
                return compare != 0 ? compare : la.x.CompareTo(lb.x);
            });
            return ordered;
        }

        /// <summary>桌布格上是否已有设定的食物（彩蛋思绪/心情判定用）。</summary>
        public bool HasFood
        {
            get
            {
                if (!Spawned || cellFoods == null || cellFoods.Count == 0)
                {
                    return false;
                }
                List<IntVec3> slotCells = AllSlotCellsList();
                for (int i = 0; i < slotCells.Count; i++)
                {
                    ThingDef def = FoodDefAt(slotCells[i]);
                    if (def == null)
                    {
                        continue;
                    }
                    List<Thing> things = Map.thingGrid.ThingsListAt(slotCells[i]);
                    for (int j = 0; j < things.Count; j++)
                    {
                        Thing thing = things[j];
                        if (thing.def == def && thing.stackCount > 0)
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
            if (cellFoods == null)
            {
                cellFoods = new Dictionary<IntVec3, ThingDef>();
            }
            // 新放置默认空；旧档迁移在 Normalize 里处理。
            normalizePending = true;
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
            Scribe_Collections.Look<IntVec3, ThingDef>(
                ref cellFoods, "cellFoods", LookMode.Value, LookMode.Def);
            // 旧版本字段：读取后由 NormalizeCellFoods 填满所有占用格，之后不再写回。
            Scribe_Defs.Look(ref legacyFoodDef, "foodDef");
            Scribe_Values.Look(ref allowHaulAway, "allowHaulAway", false);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (cellFoods == null)
                {
                    cellFoods = new Dictionary<IntVec3, ThingDef>();
                }
                if (!IsValidFood(legacyFoodDef))
                {
                    legacyFoodDef = null;
                }
                needMigrateLegacy = legacyFoodDef != null;
                cells = null;
                dirty = true;
                normalizePending = true;
            }
        }

        protected override void Tick()
        {
            base.Tick();
            if (!Spawned)
            {
                return;
            }
            EnsureNormalized();
            // 15 tick 对账一次，用 thingIDNumber 打散，避免所有桌布同 tick 集中生成。
            if (!dirty && (Find.TickManager.TicksGame + thingIDNumber) % ReconcileInterval != 0)
            {
                return;
            }
            dirty = false;
            CheckAndFill();
        }

        private void EnsureNormalized()
        {
            if (normalizePending)
            {
                NormalizeCellFoods();
                normalizePending = false;
            }
        }

        /// <summary>
        /// 对齐本地键与当前占用格：
        /// 1) 删除尺寸/形状已不存在的键；2) 旧档单一 foodDef 填满所有格。
        /// 未 spawn（minify 期间）时直接跳过，避免误清空。
        /// </summary>
        private void NormalizeCellFoods()
        {
            if (!Spawned || Map == null)
            {
                return;
            }
            if (cellFoods == null)
            {
                cellFoods = new Dictionary<IntVec3, ThingDef>();
            }
            List<IntVec3> slotCells = AllSlotCellsList();
            HashSet<IntVec3> validKeys = new HashSet<IntVec3>();
            for (int i = 0; i < slotCells.Count; i++)
            {
                validKeys.Add(ToLocal(slotCells[i]));
            }
            if (cellFoods.Count > 0)
            {
                List<IntVec3> removeKeys = new List<IntVec3>();
                foreach (KeyValuePair<IntVec3, ThingDef> pair in cellFoods)
                {
                    if (!validKeys.Contains(pair.Key))
                    {
                        removeKeys.Add(pair.Key);
                    }
                }
                for (int i = 0; i < removeKeys.Count; i++)
                {
                    cellFoods.Remove(removeKeys[i]);
                }
            }
            if (needMigrateLegacy && legacyFoodDef != null && cellFoods.Count == 0)
            {
                foreach (IntVec3 local in validKeys)
                {
                    cellFoods[local] = legacyFoodDef;
                }
            }
            needMigrateLegacy = false;
            legacyFoodDef = null;
        }

        /// <summary>对账：逐格按设定销毁异类食品、补满一叠；空槽跳过。</summary>
        private void CheckAndFill()
        {
            if (!Spawned || Map == null || cellFoods == null || cellFoods.Count == 0)
            {
                return;
            }
            List<IntVec3> slotCells = AllSlotCellsList();
            for (int i = 0; i < slotCells.Count; i++)
            {
                IntVec3 cell = slotCells[i];
                ThingDef foodDef = FoodDefAt(cell);
                if (foodDef == null)
                {
                    // 空槽：不补货，也不动玩家自己放在格上的物品。
                    continue;
                }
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

        /// <summary>在第一个空槽（按本地顺序）加入一种食物；已满返回 false。</summary>
        public bool AddFood(ThingDef def)
        {
            if (!IsValidFood(def) || !Spawned)
            {
                return false;
            }
            EnsureNormalized();
            List<IntVec3> ordered = GetOrderedCells();
            for (int i = 0; i < ordered.Count; i++)
            {
                IntVec3 cell = ordered[i];
                if (FoodDefAt(cell) != null)
                {
                    continue;
                }
                cellFoods[ToLocal(cell)] = def;
                dirty = false;
                CheckAndFill();
                return true;
            }
            return false;
        }

        /// <summary>为指定格设定食物；覆盖旧设定并立即补货。</summary>
        public void SetFoodAt(IntVec3 cell, ThingDef def)
        {
            if (!IsValidFood(def) || !Spawned)
            {
                return;
            }
            EnsureNormalized();
            cellFoods[ToLocal(cell)] = def;
            dirty = false;
            CheckAndFill();
        }

        /// <summary>移除指定格的设定，并立即销毁该格食物；之后不再补货。</summary>
        public void RemoveAt(IntVec3 cell)
        {
            if (!Spawned)
            {
                return;
            }
            EnsureNormalized();
            IntVec3 local = ToLocal(cell);
            if (!cellFoods.Remove(local))
            {
                return;
            }
            List<Thing> things = Map.thingGrid.ThingsListAt(cell);
            for (int i = things.Count - 1; i >= 0; i--)
            {
                Thing thing = things[i];
                if (thing.def.category == ThingCategory.Item && thing.def.ingestible != null)
                {
                    thing.Destroy(DestroyMode.Vanish);
                }
            }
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
                icon = DoraemonTex.SelectFood,
                action = () => Find.WindowStack.Add(new Dialog_FoodTablecloth(this))
            };
            yield return new Command_Toggle
            {
                defaultLabel = "FoodTablecloth_AllowHaulAway".Translate(),
                defaultDesc = "FoodTablecloth_AllowHaulAwayDesc".Translate(),
                icon = DoraemonTex.AllowHaulAway,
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

        // 原版账单存储下拉把 GroupingLabel 当作字典键；自定义 ISlotGroupParent 未配置 groupingLabel 时
        // 必须回退为非空标签，否则 ContainsKey(null) 直接抛 ArgumentNullException。
        public string GroupingLabel =>
            !string.IsNullOrEmpty(def.building.groupingLabel) ? def.building.groupingLabel : SlotYielderLabel();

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
        /// 只接受“已经站在本桌布对应格上”的该格设定食物。
        /// 外部食物当前位置不在对应格，永远返回 false，因此不会被搬入。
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
            ThingDef def = FoodDefAt(thing.Position);
            return def != null && thing.def == def;
        }
    }
}
