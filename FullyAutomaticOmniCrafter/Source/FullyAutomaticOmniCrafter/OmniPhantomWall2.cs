using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI.Group;
using Verse.Sound;

namespace FullyAutomaticOmniCrafter
{

    /// <summary>
    /// 幻影墙建筑类。
    ///
    /// 设计
    /// 1所有新建的墙体方块预设一套“默认通行规则”
    /// 例如，默认设置可以如下：
    /// 宠物：允许通行
    /// 商人：允许通行
    /// 其他实体：禁止通行
    /// 囚犯：禁止通行
    /// 野生动物：禁止通行
    /// 2 墙体建成后，玩家可以选中单个方块，或同时选中多个方块（使用 SHIFT+点击 进行多选），随后点击相应的交互按钮（Gizmo），即可切换或调整允许/禁止特定类型单位通行的规则
    /// 3设计一个标记工具 (Designator) 用来批量设置墙的通过性属性/规则
    /// 4通过性规则的可视化，让玩家可以直接看出哪个墙体的规则是什么 TODO 绘制规则可视化
    /// 5保持当前的room特性不变，特别是墙体包围的区域能够围成房间，以及连续的墙体会自成房间
    /// 6让规则不同的墙各自生成不连续的房间，即使这些墙连接在一起
    ///
    /// 可视化方案（优缺点分析）：
    /// 颜色叠加 重写 DrawColor 根据规则返回不同颜色 简单直观，但颜色有限且可能与材质颜色冲突
    /// Overlay 系统 类似电力网络的覆盖层显示 可切换显示/隐藏
    /// 图标覆盖 在 Draw() 中绘制小图标 信息丰富，但可能视觉杂乱
    ///
    /// -----------------------------------------------------------------
    /// 
    /// 寻路机制说明（RimWorld 1.6 Unity Jobs 架构）：
    ///
    /// 寻路管线分三阶段：
    ///   ① PathGridJob.CostForCell  [BurstCompile, IJobParallelFor]
    ///      — 预计算与小人无关的基础代价网格 grid[]
    ///      — 此阶段由 ThingDef.passability 决定：需设为 Standable，
    ///        否则 grid[index] = 10000，对所有人封路。
    ///        （IPathFindCostProvider 仅在阶段②写入 providerCost，
    ///          阶段③取 max(grid, providerCost)，无法下调已为 10000 的 grid）
    ///
    ///   ② PathGridDoorsBlockedJob.Execute  [普通托管 IJob]
    ///      — 遍历地图上所有 IPathFindCostProvider，调用 PathFindCostFor(pawn)
    ///      — 结果存入 providerCost[index]（每个小人独立计算）
    ///
    ///   ③ PathFinderJob.IndexCost(index)  [BurstCompile, IJob，A* 主循环]
    ///      — providerCost[index] == ushort.MaxValue → 返回 10000（不可通行）
    ///      — 否则: max(grid[index], providerCost[index])
    ///
    /// 真空隔离机制：
    ///   RimWorld 的真空系统分两层：
    ///   A) 房间层 (Room/VacuumComponent)：
    ///      — 真空在房间之间流动，前提是两侧是「不同的房间」。
    ///      — 房间边界由 Region 系统决定：passability=Standable 会被
    ///        RegionTypeUtility.GetExpectedRegionType 判定为 RegionType.Normal，
    ///        不形成房间边界，两侧合并成同一房间——真空无法隔离。
    ///      — 修复：Harmony patch 将幻影墙格返回自定义 RegionType(18)，
    ///        连续幻影墙合并为一个多格区域，室内/室外各成独立房间，
    ///        不产生大量无用 Portal 单格房间。
    ///   B) 单格层 (VacuumUtility.EverInVacuum)：
    ///      — 检查单个格子是否暴露于真空。
    ///      — 需要 IsAirtight=true → ExchangeVacuum=false，才会返回 false
    ///        （即幻影墙格本身不存在真空，穿越的小人不受真空伤害）。
    ///      — 修复：覆写 IsAirtight / ExchangeVacuum。
    /// </summary>
    public class Building_OmniPhantomWall2 : Building, IPathFindCostProvider
    {
        private static readonly Action<RegionDirtyer, IntVec3, bool> NotifyWalkabilityChangedInvoker = CreateNotifyWalkabilityChangedInvoker();
        
        private static Action<RegionDirtyer, IntVec3, bool> CreateNotifyWalkabilityChangedInvoker()
        {
            try
            {
                var method = AccessTools.Method(typeof(RegionDirtyer), "Notify_WalkabilityChanged");
                if (method == null)
                    return null;

                return AccessTools.MethodDelegate<Action<RegionDirtyer, IntVec3, bool>>(method);
            }
            catch (Exception ex)
            {
                Log.Warning($"[OmniPhantomWall2] Failed to bind RegionDirtyer.Notify_WalkabilityChanged: {ex}");
                return null;
            }
        }

        /// <summary>
        /// 重写绘制颜色：保留材料的基础颜色，但强制将透明度改为 0.3
        /// </summary>
        public override Color DrawColor
        {
            get
            {
                var alpha = 0.5f;
                
                // base.DrawColor 会自动计算并返回当前材料(Stuff)的颜色，或者派系的颜色
                Color originalColor = base.DrawColor;
                
                // 返回 R, G, B 不变，强制将 Alpha 通道设为 0.3f (30% 不透明度)
                return new Color(originalColor.r, originalColor.g, originalColor.b, alpha);
            }
        }
        
        // ── 无敌判定 ──────────────────────────────────────────────────

        /// <summary>
        /// 始终视为满血，不显示血条损耗。
        /// Thing.HitPoints 是 virtual property，覆写 getter 后游戏 UI 和逻辑
        /// 均读取此值，血条永远满格，彻底隐去"耐久"概念。
        /// setter 维持原始存储（不影响序列化等内部流程）。
        /// </summary>
        public override int HitPoints
        {
            get => MaxHitPoints;
            set { /* 忽略任何写入，维持无耐久状态 */ }
        }

        /// <summary>
        /// 吸收所有伤害，作为双重保险（防止绕过 HitPoints 直接调用 TakeDamage 的情况）。
        /// </summary>
        public override void PreApplyDamage(ref DamageInfo dinfo, out bool absorbed)
        {
            absorbed = true; // 绝对无敌
        }

        /// <summary>
        /// VoidDeleter 等外部系统设置此标志后，
        /// 下一次 Destroy(Vanish) 调用将被放行（且自动清除标志）。
        /// </summary>
        [ThreadStatic]
        internal static bool _authorizedVanish = false;
        
        /// <summary>
        /// 合法销毁途径：
        ///   • DestroyMode.Deconstruct  — 玩家主动下达拆除指令（唯一正常移除方式）
        ///   • allowDestroyNonDestroyable — 系统级强制销毁（地图卸载等内部流程）
        ///
        /// 阻断途径（静默忽略）：
        ///   • Vanish / KillFinalize / KillFinalizeLeavingsOnly — 战斗/脚本销毁
        ///   • WillReplace — 玩家通过"在上面直接建造"
        ///   • Cancel / Refund / FailConstruction — 仅作用于蓝图/框架阶段，
        ///     对已建成建筑实际上不会触发，阻断无害，统一处理以防万一
        /// </summary>
        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        {

            // 如果是 Minify（打包），检查是否被允许。
            // 当 MinifyUtility.MakeMinified 调用时，mode 通常是 Vanish。
            
            // 玩家主动拆除指令
            if (mode == DestroyMode.Deconstruct)
            {
                base.Destroy(mode);
                return;
            }
            // mod脚本拆除
            if (mode == DestroyMode.Vanish)
            {
                // 如果处于上帝模式，允许销毁
                if (DebugSettings.godMode)
                {
                    base.Destroy(mode);
                    return;
                }
                if (!_authorizedVanish)
                {
                    Log.Message($"[OmniPhantomWall2] 阻止销毁：{this}，DestroyMode={mode}");
                    return;
                }
                _authorizedVanish = false;
                base.Destroy(mode);
                return;
            }
            // 在上面替换建造其他建筑导致的销毁
            if (mode == DestroyMode.WillReplace)
            {
                base.Destroy(mode);
                return;
            }
            // 系统级强制销毁（地图卸载、开发者 allowDestroyNonDestroyable）
            if (Thing.allowDestroyNonDestroyable)
            {
                base.Destroy(mode);
                return;
            }
            // 其余所有途径静默阻断
        }

        public void DestroyByScript(DestroyMode mode = DestroyMode.Vanish)
        {
            base.Destroy(mode);
        }

        // ── 真空隔离 ──────────────────────────────────────────────────
        /// <summary>
        /// 始终视为气密（不依赖材质）。
        /// Building.IsAirtight 原逻辑：isAirtight || (isStuffableAirtight && stuff.isAirtight)
        /// 这里直接返回 true，确保任何材质都能完全隔离真空。
        /// </summary>
        public override bool IsAirtight => true;

        /// <summary>
        /// 不与任何相邻房间交换真空。
        /// VacuumComponent.MergeRoomsIntoGroups 检查此属性来决定是否在房间组之间
        /// 建立真空交流通道。返回 false → 幻影墙彻底切断真空传播。
        /// </summary>
        public override bool ExchangeVacuum => false;

        // ── Passable ──────────────────────────────────────────────────
        
        public OmniPhantomWall2_PassabilitySettings settings = new OmniPhantomWall2_PassabilitySettings();

        /// <summary>
        /// 隔墙射击规则：是否允许我方射击（直射、爆炸弹、光束与曲射）穿过该墙。
        /// 与通行规则完全独立，默认允许；旧档缺少此键时按允许读取。
        /// </summary>
        public bool allowFriendlyShotsThrough = true;

        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        {
            // 先让缓存失效：base 内部的区域注册可能触发 Region 重建，必须保证
            // RegionMaker 查询时不会读到上一版（不含这面墙）的涂色快照。
            RegionTypeUtility_GetExpectedRegionType_Patch.MarkPhantomWall2ColoringDirty(map);

            base.SpawnSetup(map, respawningAfterLoad);

            // base 之后墙已进入 listerBuildings，才能重建涂色、diff 出变化格并
            // 只脏化这些格子。读档时地图本就会全量重建 Region，逐墙标脏会退化成
            // O(N²)，只让缓存失效即可。
            RegionTypeUtility_GetExpectedRegionType_Patch.NotifyPhantomWall2ColoringDirty(
                map, dirtyAffectedRegions: !respawningAfterLoad);
        }

        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        {
            Map map = Map;
            base.DeSpawn(mode);

            // 必须放在 base 之后：缓存重建时要看不到这面墙，才能算出拆墙后的新涂色。
            RegionTypeUtility_GetExpectedRegionType_Patch.NotifyPhantomWall2ColoringDirty(map);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Deep.Look(ref settings, "settings");
            if (settings == null)
                settings = new OmniPhantomWall2_PassabilitySettings();
            Scribe_Values.Look(ref allowFriendlyShotsThrough, "allowFriendlyShotsThrough", true);
        }

        /// <summary>
        /// 修改本墙的隔墙射击规则。只改独立布尔值：不触碰通行设置，
        /// 也不触发区域涂色、房间/区域重建或寻路刷新。
        /// </summary>
        public void SetAllowFriendlyShotsThrough(bool allow)
        {
            allowFriendlyShotsThrough = allow;
        }

        /// <summary>本墙隔墙射击规则的本地化摘要，供检查面板与工具面板显示。</summary>
        public string GetShotThroughSummary()
        {
            return (allowFriendlyShotsThrough ? "OPW_ShotThrough_Allowed" : "OPW_ShotThrough_Blocked").Translate();
        }
        
        
        /// <summary>
        /// 修改规则后触发区域重建
        /// </summary>
        public void ApplySettings(OmniPhantomWall2_PassabilitySettings newSettings, bool rebuild = true)
        {
            int oldSig = settings.GetSignature();
            
            // 复制新设置
            settings.CopyFrom(newSettings);
            
            int newSig = settings.GetSignature();
            
            // 规则变化时只脏化涂色真正改变的格子；批量改规则的 rebuild=false
            // 路径只让缓存失效，最后统一由 ForceRebuildAll 全量重建。
            if (oldSig != newSig && Spawned)
            {
                RegionTypeUtility_GetExpectedRegionType_Patch.NotifyPhantomWall2ColoringDirty(Map, rebuild);

                // 先脏化
                if (NotifyWalkabilityChangedInvoker != null)
                {
                    NotifyWalkabilityChangedInvoker(Map.regionDirtyer, Position, rebuild);
                }
                else if (rebuild)
                {
                    // 备选方案：通过 TryRebuildDirtyRegionsAndRooms 触发重建
                    Map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
                }

                if (rebuild)
                {
                    ForceRePath(Map);
                }
            }
        }
        
        /// <summary>
        /// 实例级通行判断（替代原静态方法）
        /// </summary>
        public bool CanPawnPassInstance(Pawn pawn)
        {
            return CanPawnPassWithSettings(pawn, settings);
        }

        /// <summary>
        /// 用给定规则评估 Pawn 能否通过，不依赖地图或墙体实例；
        /// 实例判断与只读的放行规则诊断共用同一份逻辑，避免两处判定逐渐不一致。
        /// </summary>
        public static bool CanPawnPassWithSettings(Pawn pawn, OmniPhantomWall2_PassabilitySettings settings)
        {
            if (pawn == null || settings == null) return false;
            
            // 敌对单位 （优先排除敌对单位，如果禁止敌对单位的话）
            if (!settings.allowHostiles && pawn.HostileTo(Faction.OfPlayer))
                return false;
            
            // 玩家的囚犯
            if (pawn.IsPrisonerOfColony)
                return settings.allowColonyPrisoners;
            
            // 任意囚犯 （包括其他派系的囚犯）
            if (pawn.IsPrisoner)
                return settings.allowPrisoners;
            
            // 玩家单位
            if (pawn.Faction == Faction.OfPlayer)
            {
                if (pawn.RaceProps.Humanlike)
                    return settings.allowColonists;
                
                // 异常实体 (IsAnomalyEntity)
                if (pawn.RaceProps.IsAnomalyEntity)
                    return settings.allowEntities;

                // 机械族 (IsMechanoid)
                if (pawn.RaceProps.IsMechanoid)
                    return settings.allowMechanoids;
                
                // 树精 (Dryads)
                if (pawn.RaceProps.Dryad)
                    return settings.allowDryad;

                // 虫族 (基于 FleshType)
                if (pawn.RaceProps.Insect)
                    return settings.allowInsectoids;
                
                if (pawn.RaceProps.Animal)
                {
                    if (pawn.Roamer && settings.allowRoamers)
                        return true;
                    
                    if (pawn.RaceProps.trainability != null && pawn.RaceProps.trainability != TrainabilityDefOf.None && settings.allowTrainableAnimals)
                        return true;

                    return settings.allowPets;
                }
            }
            
            // 敌对单位
            if (pawn.HostileTo(Faction.OfPlayer))
                return settings.allowHostiles;

            // 商人 (Trader)
            if (settings.allowTraders &&
                // 非敌对
                !pawn.HostileTo(Faction.OfPlayer) &&
                // 有派系但不属于我们
                pawn.Faction != null && pawn.Faction != Faction.OfPlayer &&
                // 具有领主（Lord）的群体单位
                pawn.GetLord() != null)
                return settings.allowTraders;
            
            // 异常实体 (IsAnomalyEntity)
            if (pawn.RaceProps.IsAnomalyEntity)
                return settings.allowEntities;

            // 机械族 (IsMechanoid)
            if (pawn.RaceProps.IsMechanoid)
                return settings.allowMechanoids;
            
            // 树精 (Dryads)
            if (pawn.RaceProps.Dryad)
                return settings.allowDryad;

            // 虫族 (基于 FleshType)
            if (pawn.RaceProps.Insect)
                return settings.allowInsectoids;
            
            // 动物 (Animal)
            // 原版定义: !ToolUser && IsFlesh && !IsAnomalyEntity
            if (pawn.RaceProps.Animal)
            {
                // 野生动物 (无派系)
                if (pawn.Faction == null)
                    return settings.allowWildAnimals;
            }

            // 2. 高级属性/回退检查
            if (settings.allowHumanlikes && pawn.RaceProps.Humanlike)
                return true;

            // 智力达到“工具使用”等级 (ToolUser) 可使用工具
            if (settings.allowToolUsers && pawn.RaceProps.ToolUser)
                return true;

            // 具有派系的人员
            if (settings.allowFactioned && pawn.Faction != null)
                return true;

            // 具有领主（Lord）的群体单位
            if (settings.allowLords && pawn.GetLord() != null)
                return true;

            // 无派系且无领主的角色 (确保野人等特殊中立角色能通过)
            if (settings.allowUnfactions && pawn.Faction == null && pawn.GetLord() == null)
                return true;

            return false;
        }

        // ── IPathFindCostProvider ─────────────────────────────────────
        /// <summary>
        /// 寻路代价：能通过返回 0，不能通过返回 ushort.MaxValue。
        /// </summary>
        public ushort PathFindCostFor(Pawn pawn)
        {
            return CanPawnPassInstance(pawn) ? (ushort)0 : ushort.MaxValue;
        }

        public CellRect GetOccupiedRect() => this.OccupiedRect();

        public override void DrawExtraSelectionOverlays()
        {
            base.DrawExtraSelectionOverlays();
            if (Find.Selector.NumSelected == 1 && Find.Selector.SingleSelectedThing == this)
            {
                // 如果当前正在使用设置工具，则不在这里重复绘制信息面板，避免遮挡工具界面
                Designator selectedDesignator = Find.DesignatorManager.SelectedDesignator;
                if (selectedDesignator is Designator_PhantomWall2Passability
                    || selectedDesignator is Designator_PhantomWall2ShotThrough)
                {
                    return;
                }
                Designator_PhantomWall2Passability.DrawWallInfo(this);
            }
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (Gizmo gizmo in base.GetGizmos())
            {
                yield return gizmo;
            }

            if (!Spawned) yield break;

            yield return new Command_Action
            {
                defaultLabel = "OPW_ForceRebuildRegionsLabel".Translate(),
                defaultDesc = "OPW_ForceRebuildRegionsDesc".Translate(),
                icon = TexButton.AutoRebuild,
                action = delegate
                {
                    ForceRebuildAll(Map);
                }
            };

            if (Find.Selector.NumSelected == 1)
            {
                yield return new Command_Action
                {
                    defaultLabel = "OPW_ExtractAndCopySettingsLabel".Translate(),
                    defaultDesc = "OPW_ExtractAndCopySettingsDesc".Translate(),
                    icon = PhantomWall2Tex.IconSelectPreset,
                    action = delegate
                    {
                        PassabilityPreset matchedPreset = GetCurrentPreset();
                        Designator_PhantomWall2Passability.currentPreset = matchedPreset;
                        if (matchedPreset == PassabilityPreset.Custom)
                        {
                            Designator_PhantomWall2Passability.customSettings.CopyFrom(this.settings);
                        }

                        // 工具实例由 DesignationCategoryDef.ResolveDesignators() 依据
                        // Defs/ThingDefs_Buildings/DesignationCategoryDef.xml 里的 specialDesignatorClasses 统一创建，
                        // 直接从建筑分类里取即可。
                        // 不能查 Find.ReverseDesignatorDatabase：那是原版硬编码列表，不含任何 Mod 的 Designator。
                        Designator_PhantomWall2Passability designator = null;
                        DesignationCategoryDef omniCategory = DefDatabase<DesignationCategoryDef>.GetNamed("OmniCrafter_Category", false);
                        if (omniCategory != null)
                        {
                            List<Designator> designators = omniCategory.AllResolvedDesignators;
                            for (int i = 0; i < designators.Count; i++)
                            {
                                if (designators[i] is Designator_PhantomWall2Passability found)
                                {
                                    designator = found;
                                    break;
                                }
                            }
                        }

                        if (designator != null)
                        {
                            Find.DesignatorManager.Select(designator);
                        }
                        else
                        {
                            Messages.Message("OPW_DesignatorNotFound".Translate(), MessageTypeDefOf.RejectInput, false);
                        }
                    }
                };
            }
            
            // yield return new Command_Action
            // {
            //     defaultLabel = "OPW_SelectPreset".Translate(),
            //     defaultDesc = "OPW_CurrentPassability".Translate() + ": " + GetPassabilitySummary(),
            //     icon = PhantomWall2Tex.IconSelectPreset,
            //     action = delegate
            //     {
            //         List<FloatMenuOption> list = new List<FloatMenuOption>();
            //         PassabilityPreset currentPreset = GetCurrentPreset();
            //         
            //         foreach (PassabilityPreset preset in (PassabilityPreset[])Enum.GetValues(typeof(PassabilityPreset)))
            //         {
            //             PassabilityPreset localPreset = preset;
            //             string label = Designator_PhantomWall2Passability.GetPresetLabel(localPreset);
            //             if (localPreset == currentPreset)
            //             {
            //                 label += " (" + "Current".Translate() + ")";
            //             }
            //             
            //             list.Add(new FloatMenuOption(label, delegate
            //             {
            //                 ApplyPresetToSelectedWalls(localPreset);
            //             }));
            //         }
            //         Find.WindowStack.Add(new FloatMenu(list));
            //     }
            // };
        }

        public override string GetInspectString()
        {
            string str = base.GetInspectString();
            if (Spawned)
            {
                if (!string.IsNullOrEmpty(str))
                {
                    str += "\n";
                }

                str += "OPW_CurrentPassability".Translate() + ": " + GetPassabilitySummary();
                str += "\n" + "OPW_ShotThrough_Inspect".Translate(GetShotThroughSummary());
            }
            return str;
        }

        public string GetPassabilitySummary()
        {
            // 这里根据 settings 生成简短描述
            // 模仿 Designator 的预设判断
            foreach (PassabilityPreset preset in (PassabilityPreset[])Enum.GetValues(typeof(PassabilityPreset)))
            {
                if (preset == PassabilityPreset.Custom) continue;
                var presetSettings = Designator_PhantomWall2Passability.GetSettingsFromPreset(preset);
                if (settings.Equals(presetSettings))
                {
                    return Designator_PhantomWall2Passability.GetPresetLabel(preset);
                }
            }
            return Designator_PhantomWall2Passability.GetPresetLabel(PassabilityPreset.Custom);
        }

        private PassabilityPreset GetCurrentPreset()
        {
            foreach (PassabilityPreset preset in (PassabilityPreset[])Enum.GetValues(typeof(PassabilityPreset)))
            {
                if (preset == PassabilityPreset.Custom) continue;
                var presetSettings = Designator_PhantomWall2Passability.GetSettingsFromPreset(preset);
                if (settings.Equals(presetSettings))
                {
                    return preset;
                }
            }
            return PassabilityPreset.Custom;
        }

        private void ApplyPresetToSelectedWalls(PassabilityPreset preset)
        {
            var newSettings = Designator_PhantomWall2Passability.GetSettingsFromPreset(preset);
            Map map = Map;
            
            // 处理当前选中的所有幻影墙
            int count = 0;
            foreach (object obj in Find.Selector.SelectedObjects)
            {
                if (obj is Building_OmniPhantomWall2 wall)
                {
                    wall.ApplySettings(newSettings, false);
                    count++;
                }
            }
            
            if (count > 0 && map != null)
            {
                map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
                ForceRePath(map);
                
                Messages.Message(
                    "OPW_PresetAppliedBatch".Translate(count, Designator_PhantomWall2Passability.GetPresetLabel(preset)),
                    MessageTypeDefOf.TaskCompletion,
                    false
                );
            }
        }

        public static void ForceRePath(Map map)
        {
            // 强制所有 Pawn 重新寻路
            foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned)
            {
                var pather = pawn.pather;
                if (pather == null) continue;

                // 标记当前路径已陈旧
                pather.curPathJobIsStale = true;

                // 如果小人正在移动，强制其重置路径
                // 这会清除 curPath 并触发新的路径请求
                if (pather.Moving)
                {
                    pather.ResetToCurrentPosition();
                }
            }
        }

        public static void ForceRebuildAll(Map map)
        {
            if (map == null) return;

            // 1. 强制重新计算所有路径成本并脏化缓存
            map.pathing.RecalculateAllPerceivedPathCosts();

            // 2. 清除可达性缓存
            map.reachability.ClearCache();

            // 3. 刷新二代墙涂色缓存，然后交给原版整图区域/房间重建。
            // RebuildAllRegionsAndRooms 会重置温度缓存、SetAllDirty 并立即 TryRebuild。
            RegionTypeUtility_GetExpectedRegionType_Patch.NotifyPhantomWall2ColoringDirty(map, false);
            map.regionAndRoomUpdater.RebuildAllRegionsAndRooms();

            ForceRePath(map);
            
            Messages.Message("OPW_MapRebuildComplete".Translate(), MessageTypeDefOf.TaskCompletion, false);
        }

        // ── 自定义区域类型常量 ─────────────────────────────────────────────
        /// <summary>
        /// 幻影墙专用 RegionType，值 = 18 = 0b10010 = Normal(2) | 高位标志(0x10)。
        ///
        /// 关键特性（RegionTypeUtility 中无逐 bit 处理，均为精确值比较）：
        ///   • (18 & Set_Passable=0xE) = 2 ≠ 0 → Passable()=true：BFS 可达性可穿越 ✓
        ///   • 18 ≠ Portal(4) → IsOneCellRegion()=false：洪水填充，连续幻影墙 = 一个区域 ✓
        ///   • 18 ≠ Normal(2)/ImpassableFreeAirExchange(1)/Fence(8)：
        ///     ShouldBeInTheSameRoom 返回 false → 不与 Normal 房间合并 ✓
        ///   • 幻影墙区域 door=null → IsDoorway=false → 真空隔离走 ExchangeVacuum=false ✓
        /// </summary>
        internal const RegionType PhantomWallRegionType = (RegionType)18;
    }

    [StaticConstructorOnStartup]
    public static class PhantomWall2Tex
    {
        public static readonly Texture2D IconSelectPreset =
            ContentFinder<Texture2D>.Get("UI/Designators/PhantomWallPassability", true) ?? BaseContent.WhiteTex;
    }
}
