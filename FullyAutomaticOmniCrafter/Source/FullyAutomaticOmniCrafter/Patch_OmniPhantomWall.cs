using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace FullyAutomaticOmniCrafter
{

    // ── 区域类型补丁：让幻影墙形成真正的房间边界（不产生无用单格房间）───────
    //
    // 原版 RegionTypeUtility.GetExpectedRegionType 会把 Standable 建筑格判定为 Normal。
    // 幻影墙必须保持 Standable，否则 PathGridJob 会把基础寻路成本写死为不可通行，
    // 后续的 IPathFindCostProvider 无法再按 Pawn 下调成本。因此这里不改建筑通行性，
    // 而是在 Region 系统层把幻影墙格替换成自定义 RegionType：
    //
    //   1. 自定义值带 Normal(2) 位 → RegionType.Passable() 仍为 true。
    //   2. 自定义值不等于 Normal/Fence/ImpassableFreeAirExchange 的精确值 →
    //      原版 ShouldBeInTheSameRoom 不会把它和普通房间合并。
    //   3. 自定义值不等于 Portal → 不会退化成大量单格门 Region，
    //      连续同类型幻影墙可以由 RegionMaker flood-fill 成多格 Region。
    //
    // 二代墙的规则可以动态变化。这里不再把“规则签名”直接 hash 到 RegionType，
    // 而是先把地图上的二代墙按“相邻且规则相同”合并成组件，再给相邻且规则不同
    // 的组件贪心涂色。涂色结果写入 cell -> RegionType 缓存，GetExpectedRegionType
    // 只做 O(1) 查询，避免在 RegionMaker 重建时反复扫描全图。
    [HarmonyPatch(typeof(RegionTypeUtility), nameof(RegionTypeUtility.GetExpectedRegionType))]
    public static class RegionTypeUtility_GetExpectedRegionType_Patch
    {
        // 二代墙固定使用这些桶，而不是生成任意 20..255 的值。
        //
        // 这些值都小于 255 且带 Normal(2) 位，所以：
        //   • 对 RegionType.Passable() 来说可通行；
        //   • 对原版房间合并逻辑来说不是 Normal/Fence 的精确值；
        //   • 不等于 Portal，不会变成单格 Region。
        //
        // 桶按从小到大的顺序排列。涂色时总是取第一个可用桶，优先复用小数字，
        // 只有局部邻接约束逼迫时才会使用更大的桶。18 与一代墙共用，
        // 所以贴着一代墙的二代组件会主动禁用 18，避免 flood-fill 合并两代墙。
        private static readonly RegionType[] PhantomWall2RegionTypeBuckets =
        {
            (RegionType)18,
            (RegionType)34,
            (RegionType)50,
            (RegionType)66,
            (RegionType)82,
            (RegionType)98,
            (RegionType)114,
            (RegionType)130,
            (RegionType)146,
            (RegionType)162,
            (RegionType)194,
            (RegionType)210,
            (RegionType)226,
            (RegionType)242
        };

        // 每张地图独立缓存二代墙的涂色结果。Region 重建期间会频繁调用
        // GetExpectedRegionType；缓存让大多数调用只需要一次数组索引。
        // ConcurrentDictionary 保证跨线程惰性创建/读取不会损坏内部状态
        // （RegionGrid 的 getter 访问会触发 TryRebuildDirtyRegionsAndRooms，
        // 理论上任何线程都可能进入 GetExpectedRegionType）。
        private static readonly ConcurrentDictionary<Map, PhantomWall2RegionColorCache> PhantomWall2ColorCaches =
            new ConcurrentDictionary<Map, PhantomWall2RegionColorCache>();

        // 同一次 Region 重建里会反复取同一张图的涂色缓存。这里记最近一次
        // (map, cache) 做无锁快路，避免每次都走 ConcurrentDictionary 的哈希与读锁。
        // 并发下 lastColorMap/lastColorCache 可能来自不同线程，用 IsForMap 校验后
        // 不匹配就回退字典，保证不会把别的图的缓存返回给当前图。
        private static volatile Map lastColorMap;
        private static volatile PhantomWall2RegionColorCache lastColorCache;

        // RegionType 值域很小（当前桶最大 242）。用 256 项查表把
        // “14 次线性比较”降为一次数组索引；表按桶数组自动生成，新增桶不需要
        // 再同步维护 switch。
        private static readonly bool[] PhantomWallRegionTypeLookup = BuildPhantomWallRegionTypeLookup();

        private static bool[] BuildPhantomWallRegionTypeLookup()
        {
            bool[] table = new bool[256];
            for (int i = 0; i < PhantomWall2RegionTypeBuckets.Length; i++)
                table[(int)PhantomWall2RegionTypeBuckets[i]] = true;
            table[(int)Building_OmniPhantomWall.PhantomWallRegionType] = true;
            return table;
        }

        /// <summary>清空全部地图的二代墙涂色缓存（新 Game 构造期调用）。</summary>
        public static void ClearAllStaticCaches()
        {
            PhantomWall2ColorCaches.Clear();
        }

        /// <summary>清除指定地图的二代墙涂色缓存（MapRemoved 时调用）。</summary>
        public static void ClearForMapStaticCaches(Map map)
        {
            if (map != null) PhantomWall2ColorCaches.TryRemove(map, out PhantomWall2RegionColorCache _);
        }

        private static readonly Action<RegionDirtyer, IntVec3, bool> NotifyWalkabilityChangedInvoker =
            CreateNotifyWalkabilityChangedInvoker();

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
                Log.Warning($"[OmniPhantomWall2] Failed to bind RegionDirtyer.Notify_WalkabilityChanged for coloring dirty: {ex}");
                return null;
            }
        }

        /// <summary>
        /// Harmony 后缀：在原版判定为 Normal 的格子上，把幻影墙格改成自定义 RegionType。
        /// </summary>
        public static void Postfix(IntVec3 c, Map map, ref RegionType __result)
        {
            // 只有当结果本来是 Normal（Standable 地块）才需要覆写
            if (__result == RegionType.Normal)
            {
                var edifice = c.GetEdifice(map);
                if (edifice is Building_OmniPhantomWall)
                {
                    __result = Building_OmniPhantomWall.PhantomWallRegionType;
                }
                else if (edifice is Building_OmniPhantomWall2 wall2)
                {
                    // 按当前地图上的相邻规则组件贪心涂色，使用固定桶让 RegionMaker 自动分割。
                    __result = GetRegionTypeForWall2Cell(map, c, wall2);
                }
            }
        }

        /// <summary>
        /// 只让涂色缓存失效，不脏化任何 Region。
        /// 用于 SpawnSetup 在 base 之前调用：base 内部的区域注册可能触发 Region 重建，
        /// 必须保证 RegionMaker 查询时不会读到上一版（不含这面墙）的涂色快照。
        /// </summary>
        public static void MarkPhantomWall2ColoringDirty(Map map)
        {
            if (map == null)
                return;
            GetPhantomWall2ColorCache(map).MarkDirty();
        }

        /// <summary>
        /// 标记指定地图的二代幻影墙涂色缓存已过期，下一次查询时会重新计算。
        /// </summary>
        public static void NotifyPhantomWall2ColoringDirty(Map map, bool dirtyAffectedRegions = true)
        {
            if (map == null)
                return;

            // 二代墙生成、移除、规则变化或强制重建时调用。
            // 先标记缓存过期，下一次 GetExpectedRegionType 查询时会重新涂色。
            PhantomWall2RegionColorCache cache = GetPhantomWall2ColorCache(map);
            cache.MarkDirty();

            if (!dirtyAffectedRegions)
                return;

            // 关键优化：立刻重建一次涂色，并与旧涂色逐格 diff。
            // 只有颜色真正变化的格子才需要让 Region 失效，避免“加一面墙就把
            // 全基地所有幻影墙的 Region 全部标脏”造成的 O(N²) 重建。
            //
            // 连续建造（同 tick 多面墙）也走同一条 diff 路径：单次全图涂色约 1ms，
            // 比重建数百个 Region（数十毫秒）便宜得多。
            List<int> changedCellIndices = cache.RebuildAndGetChangedCellIndices();
            if (changedCellIndices == null)
            {
                // 首次涂色（缓存刚建立）没有旧数组可 diff，退回全墙标脏保证正确。
                DirtyPhantomWall2RegionScope(map);
                return;
            }
            DirtyChangedPhantomWallCells(map, changedCellIndices);
        }

        /// <summary>
        /// 无法做增量 diff 时的兜底：把所有幻影墙格标记为区域脏。
        /// 此时 Region 可能已大面积 invalid，重复调用 SetRegionDirty 会直接早退。
        /// </summary>
        private static void DirtyPhantomWall2RegionScope(Map map)
        {
            if (map == null || NotifyWalkabilityChangedInvoker == null)
                return;

            DirtyPhantomWall2RegionScope(map, map.listerBuildings.allBuildingsColonist);
            DirtyPhantomWall2RegionScope(map, map.listerBuildings.allBuildingsNonColonist);
        }

        private static void DirtyPhantomWall2RegionScope(Map map, List<Building> buildings)
        {
            if (buildings == null)
                return;

            for (int i = 0; i < buildings.Count; i++)
            {
                Building_OmniPhantomWall2 wall = buildings[i] as Building_OmniPhantomWall2;
                if (wall == null || wall.Destroyed || !wall.Spawned || wall.Map != map)
                    continue;

                foreach (IntVec3 cell in wall.OccupiedRect())
                {
                    if (cell.InBounds(map))
                        NotifyWalkabilityChangedInvoker(map.regionDirtyer, cell, true);
                }
            }
        }

        /// <summary>
        /// 把涂色发生变化（或新增、移除）的格子标记为区域脏。
        /// RegionDirtyer.Notify_WalkabilityChanged 会处理该格 9 邻域内的 Region，
        /// 并把整段 Region 加入待重建集合；它自身对重复 Region 有幂等早退。
        /// </summary>
        private static void DirtyChangedPhantomWallCells(Map map, List<int> changedCellIndices)
        {
            if (map == null || changedCellIndices == null || changedCellIndices.Count == 0)
                return;
            if (NotifyWalkabilityChangedInvoker == null)
                return;

            CellIndices cellIndices = map.cellIndices;
            for (int i = 0; i < changedCellIndices.Count; i++)
            {
                IntVec3 cell = cellIndices.IndexToCell(changedCellIndices[i]);
                if (cell.InBounds(map))
                    NotifyWalkabilityChangedInvoker(map.regionDirtyer, cell, true);
            }
        }

        /// <summary>
        /// 判断给定 RegionType 是否属于一代或二代幻影墙保留的区域类型。
        /// </summary>
        public static bool IsPhantomWallRegion(RegionType type)
        {
            // 一次数组索引代替 14 次线性比较。RegionType 是 enum（底层 int），
            // 其他 mod 可能使用更大的值，越界一律视为非幻影墙。
            int value = (int)type;
            return (uint)value < (uint)PhantomWallRegionTypeLookup.Length
                && PhantomWallRegionTypeLookup[value];
        }

        /// <summary>
        /// 取幻影墙 Region 已缓存的格子列表；尚未物化时静默触发一次
        /// Region.Cells 枚举（其 Postfix 会写入缓存），随后重试。
        /// 供 Region.Allows、Room.Temperature 等热路径避免按 extentsClose 包围盒扫描。
        /// </summary>
        internal static List<IntVec3> GetCachedRegionCells(Region region)
        {
            List<IntVec3> cells;
            if (Patch_RegionCellsCache.TryGetCachedCells(region, out cells))
                return cells;

            // 首次枚举会走原版包围盒扫描，但 Postfix 会把结果物化进 CWT；
            // 之后所有调用都直接拿 List。只发生一次，可接受。
            foreach (IntVec3 _ in region.Cells)
                break;

            return Patch_RegionCellsCache.TryGetCachedCells(region, out cells) ? cells : null;
        }

        /// <summary>
        /// 获取某个二代幻影墙格当前应使用的 RegionType 桶。
        /// </summary>
        private static RegionType GetRegionTypeForWall2Cell(Map map, IntVec3 c, Building_OmniPhantomWall2 wall2)
        {
            if (map == null || wall2 == null)
                return PhantomWall2RegionTypeBuckets[0];

            // 这里不要现场计算邻接图。RegionMaker 会在 flood-fill 中重复调用
            // GetExpectedRegionType，现场计算会变成 O(n^2) 甚至诱发重建递归。
            return GetPhantomWall2ColorCache(map).GetRegionType(c);
        }

        /// <summary>
        /// 获取指定地图的二代墙涂色缓存；不存在或地图尺寸变化时创建新缓存。
        /// </summary>
        private static PhantomWall2RegionColorCache GetPhantomWall2ColorCache(Map map)
        {
            // 快路：同一次 Region 重建里会对同一张图反复调用，绝大多数命中这里。
            if (map == lastColorMap)
            {
                PhantomWall2RegionColorCache cached = lastColorCache;
                if (cached != null && cached.IsForMap(map))
                    return cached;
            }

            // GetOrAdd 是原子的：并发惰性创建时只发布一个有效缓存，不会像
            // 普通 Dictionary 那样因并发写入破坏内部状态。
            // 缓存实例本身是 copy-on-write（Rebuild 发布新数组），可安全跨线程读取。
            PhantomWall2RegionColorCache cache = PhantomWall2ColorCaches.GetOrAdd(
                map, m => new PhantomWall2RegionColorCache(m, PhantomWall2RegionTypeBuckets));
            lastColorCache = cache;
            lastColorMap = map;
            return cache;
        }

        private sealed class PhantomWall2RegionColorCache
        {
            // regionTypeByCell: 最终给 RegionMaker 使用的 cell -> RegionType。
            // copy-on-write：Rebuild 在局部构建新数组，最后通过 volatile 写一次性
            // 发布。读取方拿到的总是完整快照；并发 Rebuild 各自构建互不干扰的
            // 局部状态，最多导致重复计算，不会破坏共享数据（无锁、无死锁风险）。
            private readonly Map map;
            private readonly RegionType[] buckets;
            private volatile int[] regionTypeByCell;
            private bool dirty = true;

            // ── Rebuild 临时缓冲 ────────────────────────────────────────────
            // 325×325 地图每次 Rebuild 若都 new 3 个 int[NumGridCells]，就是
            // 约 1.27MB 的 Gen0 垃圾；连续建墙会频繁触发 GC，表现为“建造完成
            // 瞬间卡一下”。这里把中间数组与容器全部复用，只保留必须发布给
            // 读者的 newRegionType。
            //
            // Rebuild 现在由 bufferLock 串行化：并发 Rebuild 只会重复计算，
            // 复用同一组 scratch 会让两个线程互相覆盖。锁只在 dirty 时竞争，
            // 正常帧内不会进入。regionTypeByCell 的 volatile 发布仍在锁内完成，
            // 读者路径保持无锁。
            private readonly object bufferLock = new object();
            private int[] wallIndexByCell;
            private int[] componentByCell;
            private readonly List<int> scratchUsedCells = new List<int>();
            private readonly List<int> previousWallCells = new List<int>();
            private readonly List<Building_OmniPhantomWall2> wallsBuffer = new List<Building_OmniPhantomWall2>();
            private readonly List<int> wallCellsBuffer = new List<int>();
            private readonly List<IntVec3> floodStackBuffer = new List<IntVec3>();
            private readonly List<Component> componentsBuffer = new List<Component>();
            private readonly List<int> colorOrderBuffer = new List<int>();
            private readonly List<Component> componentPool = new List<Component>();
            private bool[] usedBuffer = new bool[0];
            // 变化格列表复用：Notify 拿到后立即遍历完即丢弃，不会跨调用保留。
            private readonly List<int> changedBuffer = new List<int>();
            // 预先绑定比较委托，避免每次 Rebuild 用 lambda 捕获 components 产生闭包。
            private readonly Comparison<int> colorComparison;

            /// <summary>
            /// 创建某张地图的二代墙 RegionType 涂色缓存。
            /// </summary>
            public PhantomWall2RegionColorCache(Map map, RegionType[] buckets)
            {
                this.map = map;
                this.buckets = buckets;
                this.colorComparison = CompareForColoring;
            }

            /// <summary>
            /// 判断缓存数组是否仍匹配当前地图尺寸。
            /// </summary>
            public bool MatchesMap
            {
                get
                {
                    int[] arr = regionTypeByCell;
                    return map != null
                        && arr != null
                        && arr.Length == map.cellIndices.NumGridCells;
                }
            }

            /// <summary>
            /// 判断缓存是否属于指定地图；用于 lastColorMap/lastColorCache 快路的并发校验。
            /// </summary>
            public bool IsForMap(Map other)
            {
                return map == other;
            }

            /// <summary>
            /// 将缓存标记为脏，使下一次 RegionType 查询触发完整重建。
            /// </summary>
            public void MarkDirty()
            {
                dirty = true;
            }

            /// <summary>
            /// 返回指定格子已涂色得到的 RegionType；缓存过期时会先重建。
            /// </summary>
            public RegionType GetRegionType(IntVec3 c)
            {
                if (dirty || !MatchesMap)
                    Rebuild();

                int[] arr = regionTypeByCell;
                int index = map.cellIndices.CellToIndex(c);
                int regionType = arr[index];
                return regionType != 0 ? (RegionType)regionType : buckets[0];
            }

            /// <summary>
            /// 重新扫描地图上的二代墙，构建组件图并完成 RegionType 贪心涂色。
            /// </summary>
            private void Rebuild()
            {
                RebuildAndGetChangedCellIndices();
            }

            /// <summary>
            /// 重建涂色缓存，并返回与上一版涂色相比发生变化的格子下标。
            /// 返回值用于把区域失效范围压缩到“颜色真正变了”的格子；
            /// 首次构建或地图尺寸变化时返回 null，调用方应走全量路径。
            /// </summary>
            public List<int> RebuildAndGetChangedCellIndices()
            {
                lock (bufferLock)
                {
                    return RebuildAndGetChangedCellIndicesLocked();
                }
            }

            /// <summary>
            /// 在 bufferLock 内执行的实际重建：复用全部临时缓冲，
            /// 每次只分配必须发布给读者的 newRegionType。
            /// </summary>
            private List<int> RebuildAndGetChangedCellIndicesLocked()
            {
                int cellCount = map.cellIndices.NumGridCells;
                int[] oldRegionType = regionTypeByCell;

                EnsureBuffers(cellCount);

                int[] newWallIndex = wallIndexByCell;
                int[] newComponent = componentByCell;
                List<Building_OmniPhantomWall2> walls = wallsBuffer;
                List<int> wallCells = wallCellsBuffer;
                List<IntVec3> floodStack = floodStackBuffer;
                List<Component> components = componentsBuffer;
                List<int> colorOrder = colorOrderBuffer;

                walls.Clear();
                wallCells.Clear();
                floodStack.Clear();
                components.Clear();
                colorOrder.Clear();

                // 1. 收集当前地图上的二代墙占用格；
                CollectWalls(map.listerBuildings.allBuildingsColonist, walls, wallCells, newWallIndex, scratchUsedCells);
                CollectWalls(map.listerBuildings.allBuildingsNonColonist, walls, wallCells, newWallIndex, scratchUsedCells);
                // 2. flood-fill 出“相邻且规则相同”的组件；
                BuildComponents(walls, wallCells, newWallIndex, newComponent, components, floodStack);
                // 3. 为相邻且规则不同的组件建冲突边；
                BuildEdges(wallCells, newComponent, components);
                // 4. 优先复用旧颜色，再按度数降序贪心涂色；
                ColorComponents(components, colorOrder, oldRegionType);
                // 5. 把组件颜色写回 cell -> RegionType 数组。
                int[] newRegionType = new int[cellCount];
                ApplyColorsToCells(wallCells, newComponent, components, newRegionType);

                // volatile 写原子发布完整结果；此后读取方只会看到整数组快照。
                regionTypeByCell = newRegionType;
                dirty = false;

                if (oldRegionType == null || oldRegionType.Length != cellCount)
                {
                    // 首次构建没有旧数组可 diff：只记录墙格，供下一版比较。
                    previousWallCells.Clear();
                    previousWallCells.AddRange(wallCells);
                    return null;
                }

                // diff 只扫“本版墙格 + 上一版墙格”，不再遍历 10 万格整图。
                // 非墙格的 RegionType 恒为 0，不可能发生变化。
                changedBuffer.Clear();
                for (int i = 0; i < wallCells.Count; i++)
                {
                    int idx = wallCells[i];
                    if (oldRegionType[idx] != newRegionType[idx])
                        changedBuffer.Add(idx);
                }

                for (int i = 0; i < previousWallCells.Count; i++)
                {
                    int idx = previousWallCells[i];
                    if (newWallIndex[idx] >= 0)
                        continue; // 仍是墙，上面已比较过
                    if (oldRegionType[idx] != 0)
                        changedBuffer.Add(idx);
                }

                previousWallCells.Clear();
                previousWallCells.AddRange(wallCells);
                return changedBuffer.Count > 0 ? changedBuffer : null;
            }

            /// <summary>
            /// 按地图尺寸准备 scratch 数组；尺寸不变时只重置上一版写过的墙格。
            /// </summary>
            private void EnsureBuffers(int cellCount)
            {
                if (wallIndexByCell == null || wallIndexByCell.Length != cellCount)
                {
                    wallIndexByCell = new int[cellCount];
                    componentByCell = new int[cellCount];
                    for (int i = 0; i < cellCount; i++)
                    {
                        wallIndexByCell[i] = -1;
                        componentByCell[i] = -1;
                    }
                    scratchUsedCells.Clear();
                    previousWallCells.Clear();
                    return;
                }

                // 只回滚上一版墙格的 -1，避免整图 10 万次写。
                for (int i = 0; i < scratchUsedCells.Count; i++)
                {
                    int idx = scratchUsedCells[i];
                    wallIndexByCell[idx] = -1;
                    componentByCell[idx] = -1;
                }
                scratchUsedCells.Clear();
            }

            /// <summary>
            /// 从组件池里取一个已重置的 Component，避免每次 Rebuild 分配上百个对象。
            /// </summary>
            private Component GetPooledComponent(int index)
            {
                Component component;
                if (index < componentPool.Count)
                {
                    component = componentPool[index];
                }
                else
                {
                    component = new Component();
                    componentPool.Add(component);
                }

                component.signature = 0;
                component.firstCellIndex = -1;
                component.colorIndex = -1;
                component.blocksFirstBucket = false;
                component.neighbors.Clear();
                return component;
            }

            /// <summary>
            /// 从建筑列表中收集二代幻影墙，并记录每个占用格对应的墙体索引。
            /// </summary>
            private void CollectWalls(
                List<Building> buildings,
                List<Building_OmniPhantomWall2> walls,
                List<int> wallCells,
                int[] wallIndexByCell,
                List<int> usedCells)
            {
                if (buildings == null)
                    return;

                // 通过 listerBuildings 只扫描建筑列表，而不是遍历整张地图。
                // 每个二代墙通常占一个格，但仍按 OccupiedRect 处理，兼容未来多格墙体。
                for (int i = 0; i < buildings.Count; i++)
                {
                    Building_OmniPhantomWall2 wall = buildings[i] as Building_OmniPhantomWall2;
                    if (wall == null || wall.Destroyed || !wall.Spawned || wall.Map != map)
                        continue;

                    int wallIndex = walls.Count;
                    bool hasCell = false;
                    foreach (IntVec3 cell in wall.OccupiedRect())
                    {
                        if (!cell.InBounds(map) || cell.GetEdifice(map) != wall)
                            continue;

                        int cellIndex = map.cellIndices.CellToIndex(cell);
                        if (wallIndexByCell[cellIndex] >= 0)
                            continue;

                        wallIndexByCell[cellIndex] = wallIndex;
                        wallCells.Add(cellIndex);
                        usedCells.Add(cellIndex);
                        hasCell = true;
                    }

                    if (hasCell)
                        walls.Add(wall);
                }
            }

            /// <summary>
            /// 将相邻且规则签名相同的二代墙格合并为同一个涂色组件。
            /// </summary>
            private void BuildComponents(
                List<Building_OmniPhantomWall2> walls,
                List<int> wallCells,
                int[] wallIndexByCell,
                int[] componentByCell,
                List<Component> components,
                List<IntVec3> floodStack)
            {
                // 组件是“规则签名相同且 4 邻接连通”的二代墙格集合。
                // 同组件必须拿同一个 RegionType，让 RegionMaker 把它们 flood-fill 成同一 Region。
                for (int i = 0; i < wallCells.Count; i++)
                {
                    int rootIndex = wallCells[i];
                    if (componentByCell[rootIndex] >= 0)
                        continue;

                    int wallIndex = wallIndexByCell[rootIndex];
                    if (wallIndex < 0)
                        continue;

                    Component component = GetPooledComponent(components.Count);
                    component.signature = GetWallSignature(walls[wallIndex]);
                    component.firstCellIndex = rootIndex;
                    int componentIndex = components.Count;
                    components.Add(component);

                    floodStack.Clear();
                    componentByCell[rootIndex] = componentIndex;
                    floodStack.Add(map.cellIndices.IndexToCell(rootIndex));

                    while (floodStack.Count > 0)
                    {
                        int last = floodStack.Count - 1;
                        IntVec3 cell = floodStack[last];
                        floodStack.RemoveAt(last);

                        int cellIndex = map.cellIndices.CellToIndex(cell);
                        if (cellIndex < component.firstCellIndex)
                            component.firstCellIndex = cellIndex;

                        for (int dir = 0; dir < 4; dir++)
                        {
                            IntVec3 neighbor = cell + GenAdj.CardinalDirections[dir];
                            if (!neighbor.InBounds(map))
                                continue;

                            int neighborIndex = map.cellIndices.CellToIndex(neighbor);
                            int neighborWallIndex = wallIndexByCell[neighborIndex];
                            if (neighborWallIndex >= 0)
                            {
                                if (componentByCell[neighborIndex] < 0
                                    && GetWallSignature(walls[neighborWallIndex]) == component.signature)
                                {
                                    componentByCell[neighborIndex] = componentIndex;
                                    floodStack.Add(neighbor);
                                }
                                continue;
                            }

                            Building edifice = neighbor.GetEdifice(map);
                            if (edifice is Building_OmniPhantomWall && !(edifice is Building_OmniPhantomWall2))
                            {
                                // 一代幻影墙固定使用 18，贴边的二代组件不能再使用 18，避免被 flood-fill 合并。
                                component.blocksFirstBucket = true;
                            }
                        }
                    }
                }
            }

            /// <summary>
            /// 为相邻且规则签名不同的组件建立冲突边。
            /// </summary>
            private void BuildEdges(List<int> wallCells, int[] componentByCell, List<Component> components)
            {
                // 组件图只记录“相邻且规则不同”的冲突。
                // 这些组件必须使用不同 RegionType，否则 RegionMaker 会跨规则边界合并。
                for (int i = 0; i < wallCells.Count; i++)
                {
                    int cellIndex = wallCells[i];
                    int componentIndex = componentByCell[cellIndex];
                    if (componentIndex < 0)
                        continue;

                    IntVec3 cell = map.cellIndices.IndexToCell(cellIndex);
                    Component component = components[componentIndex];
                    for (int dir = 0; dir < 4; dir++)
                    {
                        IntVec3 neighbor = cell + GenAdj.CardinalDirections[dir];
                        if (!neighbor.InBounds(map))
                            continue;

                        int neighborComponentIndex = componentByCell[map.cellIndices.CellToIndex(neighbor)];
                        if (neighborComponentIndex < 0 || neighborComponentIndex == componentIndex)
                            continue;

                        Component neighborComponent = components[neighborComponentIndex];
                        if (neighborComponent.signature == component.signature)
                            continue;

                        component.neighbors.Add(neighborComponentIndex);
                        neighborComponent.neighbors.Add(componentIndex);
                    }
                }
            }

            /// <summary>
            /// 优先复用旧涂色，再对剩余组件按度数降序贪心着色。
            /// 稳定复用是“增量脏化”的前提：新增/移除一面墙时，只有真正换色的
            /// 组件才会进入 diff，不会因为全局重排让所有组件都改色。
            /// </summary>
            private void ColorComponents(List<Component> components, List<int> colorOrder, int[] oldRegionType)
            {
                colorOrder.Clear();
                for (int i = 0; i < components.Count; i++)
                {
                    Component component = components[i];
                    component.colorIndex = -1;
                    colorOrder.Add(i);

                    // 组件第一格在旧涂色里是什么颜色，就优先沿用。
                    if (oldRegionType == null || component.firstCellIndex < 0
                        || component.firstCellIndex >= oldRegionType.Length)
                        continue;

                    int colorIndex = IndexOfBucket(oldRegionType[component.firstCellIndex]);
                    if (colorIndex < 0)
                        continue;
                    if (component.blocksFirstBucket && colorIndex == 0)
                        continue;
                    component.colorIndex = colorIndex;
                }

                // 旧颜色可能因为组件合并/拆分而与邻居撞色；撞色者放弃复用。
                for (int i = 0; i < components.Count; i++)
                {
                    Component component = components[i];
                    if (component.colorIndex < 0)
                        continue;

                    foreach (int neighborIndex in component.neighbors)
                    {
                        if (components[neighborIndex].colorIndex == component.colorIndex)
                        {
                            component.colorIndex = -1;
                            break;
                        }
                    }
                }

                // 剩余未着色组件按度数降序贪心，从最小桶开始找可用颜色。
                colorOrder.Sort(colorComparison);
                if (usedBuffer.Length != buckets.Length)
                    usedBuffer = new bool[buckets.Length];
                bool[] used = usedBuffer;

                for (int i = 0; i < colorOrder.Count; i++)
                {
                    Component component = components[colorOrder[i]];
                    if (component.colorIndex >= 0)
                        continue;

                    for (int j = 0; j < used.Length; j++)
                        used[j] = false;

                    if (component.blocksFirstBucket)
                        used[0] = true;

                    foreach (int neighborIndex in component.neighbors)
                    {
                        int neighborColor = components[neighborIndex].colorIndex;
                        if (neighborColor >= 0)
                            used[neighborColor] = true;
                    }

                    int colorIndex = FirstAvailableColor(used);
                    if (colorIndex < 0)
                    {
                        colorIndex = LeastConflictingColor(component, components);
                        Log.Warning($"[OmniPhantomWall2] RegionType 桶池已耗尽，使用 {buckets[colorIndex]}，可能产生局部冲突。");
                    }
                    component.colorIndex = colorIndex;
                }
            }

            /// <summary>
            /// 把一条 RegionType 值映射回桶下标；不是保留桶时返回 -1。
            /// </summary>
            private int IndexOfBucket(int regionTypeValue)
            {
                for (int i = 0; i < buckets.Length; i++)
                {
                    if ((int)buckets[i] == regionTypeValue)
                        return i;
                }
                return -1;
            }

            /// <summary>
            /// 预先绑定的比较委托：直接读取字段 componentsBuffer，避免每次 Sort
            /// 用 lambda 捕获局部变量而分配闭包对象。
            /// </summary>
            private int CompareForColoring(int a, int b)
            {
                return CompareComponentsForColoring(a, b, componentsBuffer);
            }

            /// <summary>
            /// 比较两个组件的涂色优先级：邻居多者优先，其次优先处理不能使用 18 的组件。
            /// </summary>
            private int CompareComponentsForColoring(int a, int b, List<Component> components)
            {
                Component componentA = components[a];
                Component componentB = components[b];
                int degreeCompare = componentB.neighbors.Count.CompareTo(componentA.neighbors.Count);
                if (degreeCompare != 0)
                    return degreeCompare;

                int blockCompare = componentB.blocksFirstBucket.CompareTo(componentA.blocksFirstBucket);
                if (blockCompare != 0)
                    return blockCompare;

                return componentA.firstCellIndex.CompareTo(componentB.firstCellIndex);
            }

            /// <summary>
            /// 从小到大返回第一个未被相邻组件占用的颜色桶索引。
            /// </summary>
            private int FirstAvailableColor(bool[] used)
            {
                for (int i = 0; i < used.Length; i++)
                {
                    if (!used[i])
                        return i;
                }
                return -1;
            }

            /// <summary>
            /// 在所有桶都被占用时，选择与相邻组件冲突数量最少的保底颜色。
            /// </summary>
            private int LeastConflictingColor(Component component, List<Component> components)
            {
                // 正常情况下 14 个桶远多于平面邻接图需要的颜色数。
                // 如果未来出现非平面或异常邻接导致桶耗尽，选择冲突最少的桶并打 warning，
                // 保证游戏不因无法分配 RegionType 而中断。
                int bestColor = component.blocksFirstBucket ? 1 : 0;
                int bestConflicts = int.MaxValue;
                for (int color = bestColor; color < buckets.Length; color++)
                {
                    int conflicts = 0;
                    foreach (int neighborIndex in component.neighbors)
                    {
                        if (components[neighborIndex].colorIndex == color)
                            conflicts++;
                    }

                    if (conflicts < bestConflicts)
                    {
                        bestConflicts = conflicts;
                        bestColor = color;
                        if (conflicts == 0)
                            break;
                    }
                }
                return bestColor;
            }

            /// <summary>
            /// 把每个组件分配到的颜色桶写回到每个墙格的 RegionType 缓存数组。
            /// </summary>
            private void ApplyColorsToCells(
                List<int> wallCells,
                int[] componentByCell,
                List<Component> components,
                int[] regionTypeByCell)
            {
                for (int i = 0; i < wallCells.Count; i++)
                {
                    int cellIndex = wallCells[i];
                    int componentIndex = componentByCell[cellIndex];
                    if (componentIndex < 0)
                        continue;

                    Component component = components[componentIndex];
                    regionTypeByCell[cellIndex] = (int)buckets[component.colorIndex];
                }
            }

            /// <summary>
            /// 读取二代幻影墙的通行规则签名；设置缺失时按默认签名 0 处理。
            /// </summary>
            private static int GetWallSignature(Building_OmniPhantomWall2 wall)
            {
                return wall.settings != null ? wall.settings.GetSignature() : 0;
            }

            private sealed class Component
            {
                public int signature;
                public int firstCellIndex;
                public int colorIndex = -1;
                public bool blocksFirstBucket;
                public readonly HashSet<int> neighbors = new HashSet<int>();
            }
        }
    }

    // ── AffectsRegions 补丁：使 SpawnSetup/DeSpawn 正确触发区域 dirty ─────────
    /// <summary>
    /// ThingDef.AffectsRegions 默认只对 Impassable/IsDoor/IsFence 返回 true。
    /// 幻影墙 passability=Standable，导致 Thing.SpawnSetup 和 Thing.DeSpawn 均不会调用
    /// Notify_ThingAffectingRegionsSpawned / Notify_ThingAffectingRegionsDespawned，
    /// 区域永远不 dirty，GetExpectedRegionType 补丁无法生效，围墙无法形成独立房间。
    ///
    /// 此补丁让 OmniPhantomWall 的 ThingDef 返回 AffectsRegions=true，
    /// 使 Thing.SpawnSetup/DeSpawn 走正常的区域 dirty 流程。
    /// </summary>
    [HarmonyPatch(typeof(ThingDef), "AffectsRegions", MethodType.Getter)]
    public static class ThingDef_AffectsRegions_Patch
    {
        // AffectsRegions 会被全游戏所有 Thing 的 SpawnSetup/DeSpawn 查询，
        // 热路径上不能做两次 IsAssignableFrom。这里在启动完成后缓存成 HashSet。
        private static volatile HashSet<ThingDef> phantomWallDefs;
        private static bool defCacheBuilding;

        /// <summary>
        /// 启动时由 OmniCrafterMod 调用一次：把所有幻影墙 Def 放入 HashSet。
        /// 必须在 DefDatabase 就绪之后调用。
        /// </summary>
        internal static void BuildDefCache()
        {
            if (defCacheBuilding)
                return;

            defCacheBuilding = true;
            try
            {
                HashSet<ThingDef> set = new HashSet<ThingDef>();
                List<ThingDef> allDefs = DefDatabase<ThingDef>.AllDefsListForReading;
                for (int i = 0; i < allDefs.Count; i++)
                {
                    ThingDef def = allDefs[i];
                    if (def == null || def.thingClass == null)
                        continue;
                    if (IsPhantomWallThingClass(def.thingClass))
                        set.Add(def);
                }

                phantomWallDefs = set;
            }
            finally
            {
                defCacheBuilding = false;
            }
        }

        /// <summary>
        /// 供其他补丁复用的类型判断：是否一代/二代幻影墙的建筑类（含子类）。
        /// </summary>
        internal static bool IsPhantomWallThingClass(Type thingClass)
        {
            if (thingClass == null)
                return false;

            // 支持子类：将来继承自 Building_OmniPhantomWall* 的类也会自动生效。
            return typeof(Building_OmniPhantomWall).IsAssignableFrom(thingClass)
                || typeof(Building_OmniPhantomWall2).IsAssignableFrom(thingClass);
        }

        public static void Postfix(ThingDef __instance, ref bool __result)
        {
            if (__result) return; // already true

            HashSet<ThingDef> cache = phantomWallDefs;
            if (cache != null)
            {
                if (cache.Contains(__instance))
                    __result = true;
                return;
            }

            // 缓存尚未建立（例如其他 mod 在启动早期就查询）时回退到类型判断，
            // 保证功能正确；启动完成后走 O(1) 的 HashSet 查找。
            if (IsPhantomWallThingClass(__instance.thingClass))
                __result = true;
        }
    }

    // ── 可达性补丁：敌方小人在 BFS 层无法穿越幻影墙区域 ─────────────────────
    /// <summary>
    /// 敌方小人不应在可达性 BFS（Region.Allows）层面穿越幻影墙区域。
    ///
    /// 否则敌人会"认为"能到达幻影墙内部，反复尝试寻路，产生无效 AI 行为。
    /// 友方小人（pawn=null 或 Faction=OfPlayer/HostFaction=OfPlayer）正常穿越。
    /// </summary>
    [HarmonyPatch(typeof(Region), nameof(Region.Allows))]
    public static class Region_Allows_PhantomWall_Patch
    {
        // Region → 该区域内的幻影墙。Region 一旦重建就是新对象，旧条目会随
        // ConditionalWeakTable 自动回收，不存在过期缓存的问题。
        // ConditionalWeakTable 以引用相等比较键（不受 Region 重写 Equals 影响），且线程安全。
        private static readonly ConditionalWeakTable<Region, Building> PhantomWallOfRegion =
            new ConditionalWeakTable<Region, Building>();

        public static void Postfix(Region __instance, TraverseParms tp, ref bool __result)
        {
            if (tp.pawn == null)
            {
                // 没有 Pawn 信息（纯区域检查），不拦截，以免破坏系统功能
                return;
            }

            if (!RegionTypeUtility_GetExpectedRegionType_Patch.IsPhantomWallRegion(__instance.type))
                return;

            // 原版已判定不可进入时不再放行：
            //   • RegionType 不可通行
            //   • 目标区域的危险度超过 maxDanger（高温/真空等）
            // 这里只做“额外封锁”，不做“额外放行”，否则会让 BFS 认为可达，
            // 而实际 A* 寻路失败，产生反复重试的无效 AI 行为。
            if (!__result)
                return;

            // 【关键】区域系统重建期间，RegionLink 里仍可能残留已失效的 Region
            // （Reachability.CheckRegionBasedReachability 只判空、不判 valid）。
            // 此时绝不能访问 Region.AnyCell：它内部走 RegionGrid.DirectGrid，
            // 会触发 TryRebuildDirtyRegionsAndRooms()，在遍历中途重入区域重建，
            // 把当前 Region 的格子从网格中清空，最终打出
            // "Couldn't find any cell in region Region(id=...)" 错误。
            // 同等防护见下方 Room_Temperature_Getter_Patch。
            if (!__instance.valid)
                return;

            Building building = GetPhantomWall(__instance);
            if (building == null)
            {
                // 过渡态（墙已拆除但 Region 尚未重建）：保留原版结果，不强制放行。
                return;
            }

            // 检查是否是 OmniPhantomWall2
            if (building is Building_OmniPhantomWall2 wall2)
            {
                __result = wall2.CanPawnPassInstance(tp.pawn);
                return;
            }

            // 检查是否是 OmniPhantomWall
            if (building is Building_OmniPhantomWall wall1)
            {
                var ext = wall1.def.GetModExtension<PhantomWallExtension>();
                __result = Building_OmniPhantomWall.CanPawnPass(tp.pawn, ext);
            }
        }

        /// <summary>
        /// 找出该 Region 内的幻影墙（带缓存）。
        ///
        /// 不直接使用 Region.AnyCell 的原因有两点：
        ///   1. AnyCell 走 RegionGrid.DirectGrid，会触发区域重建，在可达性/寻路
        ///      遍历中重入重建会破坏当前遍历（见上方 Postfix 注释）。
        ///   2. Region.Allows 是 BFS 热路径，每次都要扫 extentsClose 太贵。
        /// </summary>
        private static Building GetPhantomWall(Region region)
        {
            Building cached;
            if (PhantomWallOfRegion.TryGetValue(region, out cached))
                return cached;

            Building found = null;
            Map map = region.Map;
            if (map != null)
            {
                // 优先遍历已物化的 Cells：L 形/环形幻影墙 Region 的实际格子数
                // 远小于 extentsClose 包围盒面积，这里能省掉大量无效格检查。
                List<IntVec3> cells = RegionTypeUtility_GetExpectedRegionType_Patch.GetCachedRegionCells(region);
                if (cells != null)
                {
                    for (int i = 0; i < cells.Count; i++)
                    {
                        Building edifice = cells[i].GetEdifice(map);
                        if (edifice is Building_OmniPhantomWall2 || edifice is Building_OmniPhantomWall)
                        {
                            found = edifice;
                            break;
                        }
                    }
                }
                else
                {
                    // 缓存未建立时的兜底：使用 NoRebuild 版本，遍历过程中绝不触发区域重建。
                    RegionGrid regionGrid = map.regionGrid;
                    foreach (IntVec3 c in region.extentsClose)
                    {
                        if (regionGrid.GetRegionAt_NoRebuild_InvalidAllowed(c) != region)
                            continue;

                        Building edifice = c.GetEdifice(map);
                        if (edifice is Building_OmniPhantomWall2 || edifice is Building_OmniPhantomWall)
                        {
                            found = edifice;
                            break;
                        }
                    }
                }
            }

            if (found != null)
            {
                // GetValue 是原子的：并发惰性写入时不会抛重复键异常，
                // 多线程寻路（RegionTraverser 工作线程）下也能安全读取。
                return PhantomWallOfRegion.GetValue(region, _ => found);
            }

            return null;
        }
    }

    // ── 房间合并补丁：让幻影墙形成独立的房间区域 ───────────────────────────
    /// <summary>
    /// 修正幻影墙无法产生房间的问题。
    ///
    /// RimWorld 原逻辑中，只有 Normal/ImpassableFreeAirExchange/Fence 才能属于一个 Room。
    /// 此补丁允许 PhantomWallRegionType 区域互相合并进入同一个 Room，
    /// 但阻止它们与 Normal 等其他区域合并，从而在物理上和逻辑上切断内外连接，形成独立房间。
    /// 
    /// 对于OmniPhantomWall2，需要比对通行规则签名，规则相同的墙体才能合并为同一房间。
    /// </summary>
    [HarmonyPatch(typeof(RegionAndRoomUpdater), "ShouldBeInTheSameRoom")]
    public static class RegionAndRoomUpdater_ShouldBeInTheSameRoom_Patch
    {
        public static bool Prefix(District a, District b, ref bool __result)
        {
            RegionType typeA = a.RegionType;
            RegionType typeB = b.RegionType;

            bool isPhantomA = RegionTypeUtility_GetExpectedRegionType_Patch.IsPhantomWallRegion(typeA);
            bool isPhantomB = RegionTypeUtility_GetExpectedRegionType_Patch.IsPhantomWallRegion(typeB);

            // 如果两个都是幻影墙，且 RegionType 相同，则它们属于同一个房间。
            // 二代墙的涂色缓存会保证相邻的不同规则组件使用不同 RegionType。
            if (isPhantomA && isPhantomB)
            {
                __result = (typeA == typeB);
                return false;
            }

            // 如果其中一个是幻影墙（另一个必然不是），它们绝不属于同一个房间（隔离内外）
            if (isPhantomA || isPhantomB)
            {
                __result = false;
                return false;
            }

            // 其余情况执行原版逻辑
            return true;
        }
    }

    // ── 子弹穿透补丁 ──────────────────────────────────────────────────
    /// <summary>
    /// 让玩家发射的子弹穿过幻影墙，敌人发射的子弹被挡住。
    /// </summary>
    [HarmonyPatch(typeof(Projectile), "CanHit")]
    public static class Projectile_CanHit_Patch
    {
        // 【临时诊断】定位「我方弹停在墙上」用；最多打印 40 条，定位完成后可整段删除。
        private static int diagCount;

        public static void Postfix(Projectile __instance, Thing thing, ref bool __result)
        {
            if (!PhantomWallCombatRules.IsPhantomWall(thing))
                return;

            // 我方发射、且目标不是我方 → 子弹穿过幻影墙；
            // 其余情况（敌方/中立/无发射者，或我方打我方）→ 被幻影墙拦下。
            // 绝大多数非我方弹会在 Projectile.CheckForFreeIntercept 中被直接吞掉，不会走到这里。
            Thing launcher = __instance.Launcher;
            bool mayPierce = PhantomWallCombatRules.MayPierce(launcher, __instance.intendedTarget);
            __result = !mayPierce;

            if (diagCount < 40)
            {
                diagCount++;
                Log.Message(
                    $"[PhantomWallDiag] CanHit wall: mayPierce={mayPierce}, " +
                    $"launcher={launcher?.ToStringSafe() ?? "null"}, " +
                    $"launcherFaction={launcher?.Faction?.ToStringSafe() ?? "null"}, " +
                    $"launcherIsOurs={PhantomWallCombatRules.IsOurs(launcher)}, " +
                    $"intendedTarget={__instance.intendedTarget}, " +
                    $"targetIsOurs={PhantomWallCombatRules.TargetIsOurs(__instance.intendedTarget)}, " +
                    $"hitFlags={__instance.HitFlags}, pos={__instance.Position}");
            }
        }
    }

    // ── 破墙攻击 AI 补丁 ───────────────────────────────────────────────
    /// <summary>
    /// 防止破墙攻击（Breaching）的袭击者将幻影墙视为目标。
    /// </summary>
    [HarmonyPatch(typeof(BreachingUtility), "ShouldBreachBuilding")]
    public static class BreachingUtility_ShouldBreachBuilding_Patch
    {
        public static bool Postfix(bool __result, Thing thing)
        {
            if (!__result) return false;

            if (thing is Building_OmniPhantomWall || thing is Building_OmniPhantomWall2)
            {
                // 如果是幻影墙，我们通常不希望它被爆破。
                // 如果小人本身就被允许通过，那么爆破它是多余的。
                // 如果小人被禁止通过，根据上一轮的需求，我们依然拦截爆破行为，
                // 这将迫使 AI 寻找其他爆破路径（绕过幻影墙）。
                return false;
            }

            return __result;
        }
    }

    /// <summary>
    /// 防止破墙攻击路径算法将幻影墙所在的格子视为“阻塞”。
    /// 如果格子被视为阻塞，AI 会倾向于避开它，或者尝试爆破它。
    /// 我们配合 ShouldBreachBuilding 补丁（防止爆破），使 AI 在不可通行时倾向于绕道。
    /// </summary>
    [HarmonyPatch(typeof(BreachingUtility), "BlocksBreaching")]
    public static class BreachingUtility_BlocksBreaching_Patch
    {
        public static void Postfix(Map map, IntVec3 c, ref bool __result)
        {
            Building edifice = c.GetEdifice(map);
            if (edifice is Building_OmniPhantomWall wall1)
            {
                // 一代幻影墙目前没有任何模式允许敌对单位通过
                // 因此对于破墙 AI（敌方）来说，它始终是阻塞的
                __result = true;
            }
            else if (edifice is Building_OmniPhantomWall2 wall2)
            {
                // 二代幻影墙根据其设置决定是否阻塞敌对单位
                if (!wall2.settings.allowHostiles)
                {
                    __result = true;
                }
                else
                {
                    __result = false;
                }
            }
        }
    }

    // ── 性能优化：Harmony Patch 统一管理幻影墙区域温度 ───────────────────────────
    /// <summary>
    /// 当幻影墙数量巨大（如上万个）时，MapComponent 定时遍历房间虽然比逐个建筑 Tick 高效，
    /// 但仍存在不必要的开销。通过 Patch Room.Temperature 的 Getter，可以在不产生任何
    /// 定时计算开销的情况下，让幻影墙区域始终表现为恒温。
    /// </summary>
    [HarmonyPatch(typeof(Room), "get_Temperature")]
    public static class Room_Temperature_Getter_Patch
    {
        public static void Postfix(Room __instance, ref float __result)
        {
            // 只有当房间属于幻影墙区域时才拦截
            Region firstRegion = __instance.FirstRegion;
            if (firstRegion == null || !RegionTypeUtility_GetExpectedRegionType_Patch.IsPhantomWallRegion(firstRegion.type))
                return;

            // 防止在区域系统重建中途（invalid 或尚无 cells）访问 AnyCell，
            // 否则 Region.AnyCell → RegionGrid.DirectGrid 会触发递归重建，
            // 导致 "Could not register region" / "Couldn't find any cell in region" 错误。
            if (!firstRegion.valid)
                return;

            Map map = __instance.Map;
            if (map == null)
                return;

            // 仿 AnyCell 逻辑，但优先使用已缓存的格子列表；缓存未命中时
            // 静默物化一次，之后不再按包围盒逐格扫描。
            IntVec3 cell = IntVec3.Invalid;
            List<IntVec3> cells = RegionTypeUtility_GetExpectedRegionType_Patch.GetCachedRegionCells(firstRegion);
            if (cells != null && cells.Count > 0)
            {
                cell = cells[0];
            }
            else
            {
                RegionGrid regionGrid = map.regionGrid;
                foreach (IntVec3 c in firstRegion.extentsClose)
                {
                    if (regionGrid.GetRegionAt_NoRebuild_InvalidAllowed(c) == firstRegion)
                    {
                        cell = c;
                        break;
                    }
                }
            }
            if (!cell.IsValid)
                return;

            Building building = cell.GetEdifice(map);
            var ext = building?.def.GetModExtension<PhantomWallExtension>();
            __result = ext?.targetTemperature ?? 21f;
        }
    }

    [HarmonyPatch(typeof(Room), "set_Temperature")]
    public static class Room_Temperature_Setter_Patch
    {
        public static bool Prefix(Room __instance, ref float value)
        {
            // 如果是幻影墙房间，阻止任何温度修改，使其永远保持在 getter 返回的值
            Region firstRegion = __instance.FirstRegion;
            if (firstRegion != null && firstRegion.valid && RegionTypeUtility_GetExpectedRegionType_Patch.IsPhantomWallRegion(firstRegion.type))
            {
                return false;
            }
            return true;
        }
    }

    // ── 万能幻影墙耐久补丁 ───────────────────────────────────────────────
    //
    // 目的：让 OmniPhantomWall2 的 MaxHitPoints 不随所选材质浮动，固定为
    //       1,000,000,000。部分第三方 mod 会读取建筑耐久做判断（破墙 AI、
    //       价值/威胁评估等）；幻影墙本身已 PreApplyDamage 全吸收、HitPoints
    //       getter 恒满，改大耐久只是给这些判断提供“不可破坏”的信号。
    //
    // 为什么不能只改 XML：
    //   材质倍率在 StatWorker.GetValueUnfinalized 内部相乘
    //   （Source/RimWorld/StatWorker.cs:262，
    //    a *= req.StuffDef.stuffProps.statFactors.GetStatFactorFromList(this.stat)）。
    //   第三方材料可能给出 ×1000 的 MaxHitPoints factor；基础值再大，一旦乘出来
    //   超过 int.MaxValue（2,147,483,647），Thing.MaxHitPoints 里的
    //   Mathf.RoundToInt(float)（Source/Verse/Thing.cs:77-80）会走到未定义行为，
    //   x86 上通常得到 int.MinValue（负数），比“不够大”更糟。
    //
    // 为什么补丁打在 StatWorker.GetValue(StatRequest, bool)：
    //   它是 GetValue(Thing) / GetValue(Thing, Pawn) / GetValueAbstract 的共同出口
    //   （Source/RimWorld/StatWorker.cs:77-90），一处覆盖三类读法：
    //     · thing.MaxHitPoints
    //     · thing.GetStatValue(StatDefOf.MaxHitPoints)
    //     · def.BaseMaxHitPoints / def.GetStatValueAbstract(StatDefOf.MaxHitPoints)
    //   且 GetValue(Thing) 自带 10 tick 缓存（StatWorker.cs:47-67），
    //   调用频率远低于每帧读取的 Thing.MaxHitPoints getter，故不在 getter 上打补丁。
    //
    // 为什么用 Prefix：
    //   命中目标时直接返回常量并跳过原方法，材质乘法与 FinalizeValue 都不执行，
    //   既杜绝溢出，又比“先算一遍再 Postfix 覆盖”少一次完整 stat 计算。
    //
    // 数值边界（修改 FixedMaxHitPoints 前务必阅读）：
    //   1,000,000,000 在 float 中可精确表示，×2 后仍是 2e9 < int.MaxValue；
    //   若要调大，不要超过 2,000,000,000，也不要写 2,147,483,647f
    //   （2^31 无法被 float 精确表示，Mathf.RoundToInt 会溢出成负数）。
    //
    // 兼容问题定位：
    //   若某第三方 mod 仍读到非 1e9 的耐久，按以下顺序排查：
    //     1. 该 mod 直接反射读 Thing.hitPointsInt 私有字段——Building_OmniPhantomWall2
    //        的 HitPoints setter 是空实现，底层字段可能仍是 -1（既有行为，非本补丁引入）；
    //     2. 该 mod 直接调用 StatWorker.GetValueUnfinalized（绕过本补丁）；
    //     3. 该 mod 在更早的 [StaticConstructorOnStartup] 里缓存了旧值——
    //        OmniCrafterHarmonyBootstrap 末尾已调用 TryClearCache() 清理一次。
    [HarmonyPatch(typeof(StatWorker), nameof(StatWorker.GetValue),
        new[] { typeof(StatRequest), typeof(bool) })]
    public static class Patch_OmniPhantomWall2_MaxHitPoints
    {
        /// <summary>
        /// 固定耐久基数。在 float 中可精确表示，×2 后仍低于 int.MaxValue。
        /// 调整时只改这里；硬上限 2,000,000,000。
        /// </summary>
        private const float FixedMaxHitPoints = 1000000000f;

        public static bool Prefix(StatWorker __instance, StatRequest req, ref float __result)
        {
            // 绝大多数 stat 计算只多一次引用比较。StatDef.Worker 是 lazy 缓存实例，
            // 这里不缓存到静态字段，避免在 DefOf 初始化前访问。
            if (__instance != StatDefOf.MaxHitPoints.Worker)
                return true;

            // 已建成物 / thing.GetStatValue 路径。
            if (req.Thing is Building_OmniPhantomWall2)
            {
                __result = FixedMaxHitPoints;
                return false;
            }

            // def 层 / GetStatValueAbstract 路径（req.Thing == null）。
            // OmniPhantomWall2Base 及三个派生 Def 的 thingClass 都是同一类型。
            ThingDef thingDef = req.Def as ThingDef;
            if (thingDef != null && thingDef.thingClass == typeof(Building_OmniPhantomWall2))
            {
                __result = FixedMaxHitPoints;
                return false;
            }

            return true;
        }
    }
}
