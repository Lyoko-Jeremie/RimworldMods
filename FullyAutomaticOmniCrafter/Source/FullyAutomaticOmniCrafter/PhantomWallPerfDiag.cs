using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using Verse.Glow;

namespace FullyAutomaticOmniCrafter
{
    /// <summary>
    /// 【临时诊断】万能幻影墙（Building_OmniPhantomWall2）建造/拆除卡顿。
    ///
    /// 统计点：
    ///   1. SpawnSetup / DeSpawn 总耗时，以及其中 NotifyPhantomWall2ColoringDirty 的耗时。
    ///   2. base.SpawnSetup 内部的阶段耗时：RegisterInRegions、Notify_ThingAffectingRegionsSpawned、
    ///      Room.get_Temperature、Room.Notify_ContainedThingSpawnedOrDespawned。
    ///   3. 建造/拆除瞬间 DirtyCells 的增量。
    ///   4. 真正执行的那次 RegionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms 耗时，
    ///      以及重建后幻影墙 Region 的 CellCount / extentsClose.Area（验证包围盒放大）。
    ///
    /// 注意：TryRebuild 在 working=true / !Enabled / 无脏格时会直接 return，
    /// 这类空调用不算“重建”，Prefix 里会跳过，避免把 0ms 调用误报成重建。
    ///
    /// 用法：开启开发者模式（DevMode）后，在基地里建/拆一面二代幻影墙，
    /// 日志中会出现 [PhantomWallPerf] 开头的行；Player.log 里也能看到。
    /// 开发者工具里勾选 DebugViewSettings.drawRegionDirties 可直观看到标脏范围。
    ///
    /// 定位完成后整文件删除，并移除 .csproj 中的 Compile 项。
    /// </summary>
    public static class PhantomWallPerfDiag
    {
        /// <summary>总开关；定位结束后可直接改 false 或删除本文件。</summary>
        public static bool Enabled = true;

        private const string LogPrefix = "[PhantomWallPerf] ";
        private const int MaxRegionDetail = 20;
        private const int MaxReports = 60;

        private static int reportCount;
        private static int spawnDepth;
        private static bool pendingNextFrame;
        private static string pendingReason;
        private static long spawnStartTs;
        private static int spawnDirtyBefore;
        private static int spawnWallCount;

        private static double lastNotifyMs = -1;
        private static int lastNotifyWalls;
        private static int lastNotifyCells;

        private static long rebuildStartTs;
        private static int rebuildDirtyBefore;

        // base.SpawnSetup 内部的阶段耗时（仅 spawnDepth > 0 时累计）。
        private static double registerMs;
        private static double dirtyRegionMs;
        private static double tempMs;
        private static int tempCalls;
        private static double roomNotifyMs;

        // base.SpawnSetup 内部其它嫌疑点的累计耗时（key 为短名，见 BuildPhaseDetail）。
        private static readonly Dictionary<string, double> phaseMs = new Dictionary<string, double>();

        // Thing.SpawnSetup patch 命中诊断：Prefix 调用次数 / 类型命中次数 / Postfix 次数。
        public static int BasePrefixCalls;
        public static int BasePrefixTypeHits;
        public static int BasePostfixCalls;

        // GlowGrid 诊断：lights 总数、命中当前格的 lights 数、这些 lights 的 AffectedRect 面积和。
        // 用于判断 LightBlockerAdded 的 DirtyLightsAround 成本来自“光源多”还是“单个光源覆盖大”。
        public static int GlowLights;
        public static int GlowHits;
        public static int GlowArea;

        private static System.Reflection.FieldInfo glowLightsField;
        private static System.Reflection.FieldInfo glowLightPositionField;
        private static System.Reflection.FieldInfo glowLightRadiusField;
        private static System.Reflection.FieldInfo glowLightDiameterField;

        // ── Region 重建分阶段诊断（仅在 rebuildWindow 期间累计）──
        private static bool rebuildWindow;
        public static bool InRebuild => rebuildWindow;
        private static int windowOpenCount;

        private static readonly Dictionary<string, double> regionPhase = new Dictionary<string, double>();
        private static readonly Dictionary<string, int> regionPhaseCalls = new Dictionary<string, int>();
        private static int regionGenCount;
        private static long regionGenBbox;
        private static double regionGenMs;
        private static double regionGenMaxMs;

        // 一次性调试预算：用于打印 base 段 Prefix/Postfix 的原始时间戳。
        public static int DebugBudget = 5;

        private static System.Reflection.FieldInfo updaterMapField;
        private static System.Reflection.FieldInfo updaterWorkingField;

        /// <summary>SpawnSetup / DeSpawn 开始时调用。</summary>
        public static void BeginSpawn(Building_OmniPhantomWall2 wall, Map map, string kind)
        {
            if (!Enabled || wall == null || map == null)
                return;

            spawnDepth++;
            spawnStartTs = Stopwatch.GetTimestamp();
            spawnDirtyBefore = map.regionDirtyer.DirtyCells.Count;
            spawnWallCount = CountWalls(map);

            lastNotifyMs = -1;
            lastNotifyWalls = 0;
            lastNotifyCells = 0;

            registerMs = 0;
            dirtyRegionMs = 0;
            tempMs = 0;
            tempCalls = 0;
            roomNotifyMs = 0;
            phaseMs.Clear();
            BasePrefixCalls = 0;
            BasePrefixTypeHits = 0;
            BasePostfixCalls = 0;
            GlowLights = 0;
            GlowHits = 0;
            GlowArea = 0;

            pendingNextFrame = true;
            pendingReason = kind;
        }

        /// <summary>SpawnSetup / DeSpawn 结束时调用。</summary>
        public static void EndSpawn(Building_OmniPhantomWall2 wall, Map map, string kind)
        {
            if (!Enabled || wall == null)
                return;

            if (spawnDepth > 0)
                spawnDepth--;
            if (map == null)
                return;

            double totalMs = ElapsedMs(spawnStartTs);
            int dirtyAfter = map.regionDirtyer.DirtyCells.Count;

            Log.Message(string.Format(
                "{0}{1} ({2},{3}) walls={4} total={5:F1}ms notify={6} notifyWalls={7} notifyCells={8} dirtyCells {9}->{10} (+{11}) phases: register={12:F1}ms dirtyRegion={13:F1}ms temp={14:F1}ms/{15} roomNotify={16:F1}ms baseHits={18} hits={19}/{20} ph={17} glowLights={21} glowHits={22} glowArea={23}",
                LogPrefix,
                kind,
                wall.Position.x,
                wall.Position.z,
                spawnWallCount,
                totalMs,
                lastNotifyMs < 0 ? "n/a" : lastNotifyMs.ToString("F1") + "ms",
                lastNotifyWalls,
                lastNotifyCells,
                spawnDirtyBefore,
                dirtyAfter,
                dirtyAfter - spawnDirtyBefore,
                registerMs,
                dirtyRegionMs,
                tempMs,
                tempCalls,
                roomNotifyMs,
                BuildPhaseDetail(),
                BasePrefixCalls,
                BasePrefixTypeHits,
                BasePostfixCalls,
                GlowLights,
                GlowHits,
                GlowArea));

            // 等下一次真正有 dirtyCells 的重建。
            pendingNextFrame = true;
            pendingReason = kind;
        }

        /// <summary>NotifyPhantomWall2ColoringDirty 的 Postfix 调用。</summary>
        public static void RecordNotify(double ms, int walls, int cells)
        {
            lastNotifyMs = ms;
            lastNotifyWalls = walls;
            lastNotifyCells = cells;
        }

        /// <summary>当前是否处于 SpawnSetup/DeSpawn 阶段（供轻量 hook 早退）。</summary>
        public static bool IsSpawnPhase()
        {
            return Enabled && spawnDepth > 0;
        }

        public static void AddRegisterMs(double ms)
        {
            if (IsSpawnPhase())
                registerMs += ms;
        }

        public static void AddDirtyRegionMs(double ms)
        {
            if (IsSpawnPhase())
                dirtyRegionMs += ms;
        }

        public static void AddTempMs(double ms)
        {
            if (IsSpawnPhase())
            {
                tempMs += ms;
                tempCalls++;
            }
        }

        public static void AddRoomNotifyMs(double ms)
        {
            if (IsSpawnPhase())
                roomNotifyMs += ms;
        }

        /// <summary>累计一个命名阶段的耗时（仅 spawn 期间有效）。</summary>
        public static void AddMs(string key, double ms)
        {
            if (!IsSpawnPhase())
                return;

            double old;
            phaseMs.TryGetValue(key, out old);
            phaseMs[key] = old + ms;
        }

        /// <summary>统计 GlowGrid 光源总数与命中当前格的 lights（诊断用，反射访问 NativeList）。</summary>
        public static void CaptureGlowStats(GlowGrid grid, IntVec3 cell)
        {
            try
            {
                if (glowLightsField == null)
                    glowLightsField = AccessTools.Field(typeof(GlowGrid), "lights");
                if (glowLightPositionField == null)
                {
                    glowLightPositionField = AccessTools.Field(typeof(GlowLight), "position");
                    glowLightRadiusField = AccessTools.Field(typeof(GlowLight), "radius");
                    glowLightDiameterField = AccessTools.Field(typeof(GlowLight), "diameter");
                }

                object list = glowLightsField.GetValue(grid);
                if (list == null)
                    return;

                Type listType = list.GetType();
                var lengthProp = listType.GetProperty("Length");
                var itemProp = listType.GetProperty("Item");
                int len = (int)lengthProp.GetValue(list);

                int hits = 0;
                int area = 0;
                for (int i = 0; i < len; i++)
                {
                    object light = itemProp.GetValue(list, new object[] { i });
                    IntVec3 pos = (IntVec3)glowLightPositionField.GetValue(light);
                    int radius = (int)glowLightRadiusField.GetValue(light);
                    int diameter = (int)glowLightDiameterField.GetValue(light);
                    IntVec3 start = pos - new IntVec3(radius, 0, radius);
                    int dx = cell.x - start.x;
                    int dz = cell.z - start.z;
                    if (dx >= 0 && dx < diameter && dz >= 0 && dz < diameter)
                    {
                        hits++;
                        area += diameter * diameter;
                    }
                }

                GlowLights = len;
                GlowHits = hits;
                GlowArea = area;
            }
            catch (Exception e)
            {
                Log.WarningOnce("[PhantomWallPerf] CaptureGlowStats 失败：" + e.Message, 0x5A0F01);
            }
        }

        // ───────────── Region 重建分阶段诊断 ─────────────

        public static long StartTs()
        {
            return Stopwatch.GetTimestamp();
        }

        public static double TsToMs(long ts)
        {
            return ElapsedMs(ts);
        }

        /// <summary>进入一次真实重建窗口；由 OnRebuildPrefix 在确认要重建时调用。</summary>
        public static void BeginRebuildWindow()
        {
            windowOpenCount++;
            if (windowOpenCount == 1)
                LogPatchCheck();
            ResetRegionStats();
            rebuildWindow = true;
        }

        /// <summary>窗口首次打开时打印关键目标方法的 Harmony 挂载情况，用于区分“窗口没开”与“补丁没挂”。</summary>
        private static void LogPatchCheck()
        {
            try
            {
                var regen = AccessTools.Method(typeof(RegionAndRoomUpdater), "RegenerateNewRegionsFromDirtyCells");
                var lister = AccessTools.Method(typeof(RegionMaker), "RegisterThingsInRegionListers");
                var tryGen = AccessTools.Method(typeof(RegionMaker), "TryGenerateRegionFrom");
                var districts = AccessTools.Method(typeof(RegionAndRoomUpdater), "CreateOrAttachToExistingDistricts");
                Log.Message("[PhantomWallPerf] patchCheck"
                    + " regen=" + PatchCount(regen)
                    + " lister=" + PatchCount(lister)
                    + " tryGen=" + PatchCount(tryGen)
                    + " districts=" + PatchCount(districts));
            }
            catch (Exception e)
            {
                Log.Warning("[PhantomWallPerf] patchCheck 失败：" + e.Message);
            }
        }

        private static string PatchCount(System.Reflection.MethodBase method)
        {
            if (method == null)
                return "methodNull";
            var info = HarmonyLib.Harmony.GetPatchInfo(method);
            if (info == null)
                return "noPatchInfo";
            return "p" + info.Prefixes.Count + "/q" + info.Postfixes.Count;
        }

        /// <summary>结束重建窗口；由 OnRebuildPostfix 在入口处调用。</summary>
        public static void EndRebuildWindow()
        {
            rebuildWindow = false;
        }

        private static void ResetRegionStats()
        {
            regionPhase.Clear();
            regionPhaseCalls.Clear();
            regionGenCount = 0;
            regionGenBbox = 0;
            regionGenMs = 0;
            regionGenMaxMs = 0;
        }

        /// <summary>累计一个 Region 重建子阶段的耗时与调用次数。</summary>
        public static void AddRegionPhase(string key, double ms)
        {
            if (!InRebuild)
                return;
            double old;
            regionPhase.TryGetValue(key, out old);
            regionPhase[key] = old + ms;
            int calls;
            regionPhaseCalls.TryGetValue(key, out calls);
            regionPhaseCalls[key] = calls + 1;
        }

        /// <summary>记录一次 TryGenerateRegionFrom 的耗时、次数与包围盒面积。</summary>
        public static void AddRegionGen(double ms, Region region)
        {
            if (!InRebuild || region == null)
                return;
            regionGenCount++;
            regionGenMs += ms;
            if (ms > regionGenMaxMs)
                regionGenMaxMs = ms;
            regionGenBbox += region.extentsClose.Area;
        }

        /// <summary>把 regionPhase 拼成 Rebuild 行尾部的分阶段文本。</summary>
        private static string BuildRegionPhaseDetail()
        {
            if (regionPhase.Count == 0 && regionGenCount == 0)
                return " | RegionPhaseEmpty(opens=" + windowOpenCount + " win=" + rebuildWindow + " gen=" + regionGenCount + ")";

            string[] order = { "regen", "districts", "rooms", "notifyRooms", "setClean", "lister", "roomShape", "roof" };
            var sb = new StringBuilder(256);
            for (int i = 0; i < order.Length; i++)
            {
                double ms;
                if (!regionPhase.TryGetValue(order[i], out ms))
                    continue;
                int calls;
                regionPhaseCalls.TryGetValue(order[i], out calls);
                sb.Append(' ').Append(order[i]).Append('=').Append(ms.ToString("F1")).Append("ms/").Append(calls);
            }

            if (regionGenCount > 0)
            {
                sb.Append(" regionGen=").Append(regionGenMs.ToString("F1")).Append("ms/")
                  .Append(regionGenCount).Append("(max=").Append(regionGenMaxMs.ToString("F1"))
                  .Append("ms bbox=").Append(regionGenBbox).Append(')');
            }

            return sb.Length > 0 ? " |" + sb.ToString() : string.Empty;
        }

        /// <summary>把 phaseMs 拼成 " | base=… lister=… " 形式的尾部文本。</summary>
        private static string BuildPhaseDetail()
        {
            if (phaseMs.Count == 0)
                return string.Empty;

            string[] order = { "base", "building", "edifice", "blister", "mapmesh", "glow", "snow", "home", "smooth", "bevents", "lister", "mesh", "events", "attack", "zone", "cover", "link", "haul", "draw", "tooltip" };
            var sb = new StringBuilder(200);
            for (int i = 0; i < order.Length; i++)
            {
                double ms;
                if (!phaseMs.TryGetValue(order[i], out ms))
                    continue;

                sb.Append(' ').Append(order[i]).Append('=').Append(ms.ToString("F1")).Append("ms");
            }

            return sb.Length > 0 ? " |" + sb.ToString() : string.Empty;
        }

        /// <summary>TryRebuildDirtyRegionsAndRooms 的 Prefix；返回本次调用是否真的要重建。</summary>
        public static bool OnRebuildPrefix(RegionAndRoomUpdater updater)
        {
            if (!Enabled || !pendingNextFrame || updater == null)
                return false;
            if (!updater.Enabled)
                return false;
            if (IsWorking(updater))
                return false;
            if (!updater.AnythingToRebuild)
                return false;

            BeginRebuildWindow();
            rebuildStartTs = Stopwatch.GetTimestamp();
            Map map = GetMap(updater);
            rebuildDirtyBefore = map != null ? map.regionDirtyer.DirtyCells.Count : -1;
            return true;
        }

        /// <summary>TryRebuildDirtyRegionsAndRooms 的 Postfix；只有 captured=true 时才处理。</summary>
        public static void OnRebuildPostfix(RegionAndRoomUpdater updater, bool captured)
        {
            // 只有真正开过窗口的那次（captured=true）才关窗口。
            // 重建过程中会再次调用 TryRebuildDirtyRegionsAndRooms（working=true 早退），
            // 那些内层调用的 captured=false，若在这里无条件关窗，会把外层统计窗口提前关掉。
            if (captured)
                EndRebuildWindow();
            if (!captured || !Enabled || !pendingNextFrame)
                return;

            // 没有实际脏格时不要误报，继续等真正重建的那一次。
            if (rebuildDirtyBefore <= 0)
                return;

            pendingNextFrame = false;

            Map map = GetMap(updater);
            if (map == null)
                return;

            double ms = ElapsedMs(rebuildStartTs);
            int dirtyAfter = map.regionDirtyer.DirtyCells.Count;
            string kind = spawnDepth > 0 ? "during-spawn" : "next-frame";

            if (++reportCount > MaxReports)
                return;

            var sb = new StringBuilder(1024);
            sb.Append(LogPrefix)
              .Append("Rebuild(").Append(kind).Append(") reason=").Append(pendingReason)
              .Append(" ms=").Append(ms.ToString("F1"))
              .Append(" dirtyCells=").Append(rebuildDirtyBefore)
              .Append("->").Append(dirtyAfter);
            AppendWallRegions(sb, map);
            sb.Append(BuildRegionPhaseDetail());
            Log.Message(sb.ToString());
        }

        /// <summary>供补丁调用的耗时换算。</summary>
        public static double ElapsedMsPublic(long startTs)
        {
            return ElapsedMs(startTs);
        }

        /// <summary>统计当前地图上已生成的二代幻影墙数量与占用格数。</summary>
        public static void CountWallsAndCells(Map map, out int walls, out int cells)
        {
            walls = 0;
            cells = 0;
            if (map == null || map.listerBuildings == null)
                return;

            CountWallsAndCells(map.listerBuildings.allBuildingsColonist, ref walls, ref cells);
            CountWallsAndCells(map.listerBuildings.allBuildingsNonColonist, ref walls, ref cells);
        }

        private static void CountWallsAndCells(List<Building> buildings, ref int walls, ref int cells)
        {
            if (buildings == null)
                return;

            for (int i = 0; i < buildings.Count; i++)
            {
                Building_OmniPhantomWall2 wall = buildings[i] as Building_OmniPhantomWall2;
                if (wall == null || wall.Destroyed || !wall.Spawned)
                    continue;

                walls++;
                CellRect rect = wall.OccupiedRect();
                cells += rect.Width * rect.Height;
            }
        }

        private static int CountWalls(Map map)
        {
            int walls;
            int cells;
            CountWallsAndCells(map, out walls, out cells);
            return walls;
        }

        /// <summary>
        /// 统计所有 valid 的幻影墙 Region。故意使用 AllRegions_NoRebuild_InvalidAllowed，
        /// 避免诊断本身触发区域重建。
        /// </summary>
        private static void AppendWallRegions(StringBuilder sb, Map map)
        {
            int regionCount = 0;
            int cellCount = 0;
            long bboxSum = 0;
            int maxBbox = 0;
            var details = new List<string>(MaxRegionDetail);

            foreach (Region region in map.regionGrid.AllRegions_NoRebuild_InvalidAllowed)
            {
                if (region == null || !region.valid)
                    continue;
                if (!RegionTypeUtility_GetExpectedRegionType_Patch.IsPhantomWallRegion(region.type))
                    continue;

                int cells = region.CellCount;
                int bbox = region.extentsClose.Width * region.extentsClose.Height;
                regionCount++;
                cellCount += cells;
                bboxSum += bbox;
                if (bbox > maxBbox)
                    maxBbox = bbox;

                if (details.Count < MaxRegionDetail)
                {
                    details.Add(string.Format(
                        "type={0} cells={1} bbox={2} ratio={3:F1}",
                        (int)region.type,
                        cells,
                        bbox,
                        cells > 0 ? (float)bbox / cells : 0f));
                }
            }

            sb.Append(" wallRegions=").Append(regionCount)
              .Append(" wallCells=").Append(cellCount)
              .Append(" bboxSum=").Append(bboxSum)
              .Append(" bboxPerCell=")
              .Append(cellCount > 0 ? ((float)bboxSum / cellCount).ToString("F1") : "n/a")
              .Append(" maxBbox=").Append(maxBbox);

            if (details.Count > 0)
            {
                sb.Append("\n  ").Append(string.Join(" | ", details.ToArray()));
                if (regionCount > details.Count)
                    sb.Append(" | ...");
            }
        }

        private static Map GetMap(RegionAndRoomUpdater updater)
        {
            if (updater == null)
                return null;

            if (updaterMapField == null)
                updaterMapField = AccessTools.Field(typeof(RegionAndRoomUpdater), "map");

            return updaterMapField != null ? updaterMapField.GetValue(updater) as Map : null;
        }

        private static bool IsWorking(RegionAndRoomUpdater updater)
        {
            if (updater == null)
                return false;

            if (updaterWorkingField == null)
                updaterWorkingField = AccessTools.Field(typeof(RegionAndRoomUpdater), "working");

            return updaterWorkingField != null && (bool)updaterWorkingField.GetValue(updater);
        }

        private static double ElapsedMs(long startTs)
        {
            long now = Stopwatch.GetTimestamp();
            return (now - startTs) * 1000.0 / Stopwatch.Frequency;
        }
    }

    /// <summary>统计 SpawnSetup 总耗时。</summary>
    [HarmonyPatch(typeof(Building_OmniPhantomWall2), nameof(Building_OmniPhantomWall2.SpawnSetup))]
    public static class Patch_OmniPhantomWall2_SpawnSetup_PerfDiag
    {
        public static void Prefix(Building_OmniPhantomWall2 __instance, Map map)
        {
            PhantomWallPerfDiag.BeginSpawn(__instance, map, "SpawnSetup");
        }

        public static void Postfix(Building_OmniPhantomWall2 __instance, Map map)
        {
            PhantomWallPerfDiag.EndSpawn(__instance, map, "SpawnSetup");
        }
    }

    /// <summary>统计 DeSpawn 总耗时；Map 在 DeSpawn 后可能被清空，用 __state 保存。</summary>
    [HarmonyPatch(typeof(Building_OmniPhantomWall2), nameof(Building_OmniPhantomWall2.DeSpawn))]
    public static class Patch_OmniPhantomWall2_DeSpawn_PerfDiag
    {
        public static void Prefix(Building_OmniPhantomWall2 __instance, out Map __state)
        {
            __state = __instance.Map;
            PhantomWallPerfDiag.BeginSpawn(__instance, __state, "DeSpawn");
        }

        public static void Postfix(Building_OmniPhantomWall2 __instance, Map __state)
        {
            PhantomWallPerfDiag.EndSpawn(__instance, __state, "DeSpawn");
        }
    }

    /// <summary>统计 NotifyPhantomWall2ColoringDirty 本身耗时与扫描到的墙数/格数。</summary>
    [HarmonyPatch(typeof(RegionTypeUtility_GetExpectedRegionType_Patch),
        nameof(RegionTypeUtility_GetExpectedRegionType_Patch.NotifyPhantomWall2ColoringDirty))]
    public static class Patch_NotifyPhantomWall2ColoringDirty_PerfDiag
    {
        private static long startTs;
        private static bool active;

        public static bool Prefix(Map map)
        {
            if (!PhantomWallPerfDiag.Enabled || map == null)
                return true;

            startTs = Stopwatch.GetTimestamp();
            active = true;
            return true;
        }

        public static void Postfix(Map map)
        {
            if (!active)
                return;

            active = false;
            double ms = PhantomWallPerfDiag.ElapsedMsPublic(startTs);
            int walls;
            int cells;
            PhantomWallPerfDiag.CountWallsAndCells(map, out walls, out cells);
            PhantomWallPerfDiag.RecordNotify(ms, walls, cells);
        }
    }

    /// <summary>统计 RegionListersUpdater.RegisterInRegions 在 spawn 期间的耗时。</summary>
    [HarmonyPatch(typeof(RegionListersUpdater), nameof(RegionListersUpdater.RegisterInRegions))]
    public static class Patch_RegisterInRegions_PerfDiag
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddRegisterMs(PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    /// <summary>统计 RegionDirtyer.Notify_ThingAffectingRegionsSpawned 在 spawn 期间的耗时。</summary>
    [HarmonyPatch(typeof(RegionDirtyer), "Notify_ThingAffectingRegionsSpawned")]
    public static class Patch_NotifyThingAffectingRegionsSpawned_PerfDiag
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddDirtyRegionMs(PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    /// <summary>统计 spawn 期间 Room.get_Temperature 的调用次数与累计耗时（含项目自身的温度 Postfix）。</summary>
    [HarmonyPatch(typeof(Room), "get_Temperature")]
    public static class Patch_RoomTemperature_PerfDiag
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddTempMs(PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    /// <summary>统计 Room.Notify_ContainedThingSpawnedOrDespawned 在 spawn 期间的耗时。</summary>
    [HarmonyPatch(typeof(Room), nameof(Room.Notify_ContainedThingSpawnedOrDespawned))]
    public static class Patch_RoomNotifyContainedThing_PerfDiag
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddRoomNotifyMs(PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    /// <summary>统计真正执行的那次 TryRebuildDirtyRegionsAndRooms 的耗时。</summary>
    [HarmonyPatch(typeof(RegionAndRoomUpdater), nameof(RegionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms))]
    public static class Patch_RegionAndRoomUpdater_Rebuild_PerfDiag
    {
        public static void Prefix(RegionAndRoomUpdater __instance, out bool __state)
        {
            __state = PhantomWallPerfDiag.OnRebuildPrefix(__instance);
        }

        public static void Postfix(RegionAndRoomUpdater __instance, bool __state)
        {
            PhantomWallPerfDiag.OnRebuildPostfix(__instance, __state);
        }
    }

    /// <summary>统计 base.SpawnSetup 本身（Thing.SpawnSetup）的耗时，仅二代幻影墙。</summary>
    [HarmonyPatch(typeof(Thing), nameof(Thing.SpawnSetup))]
    public static class Patch_ThingSpawnSetup_PerfDiag
    {
        public static void Prefix(Thing __instance, out long __state)
        {
            if (PhantomWallPerfDiag.IsSpawnPhase())
            {
                PhantomWallPerfDiag.BasePrefixCalls++;
                if (__instance is Building_OmniPhantomWall2)
                    PhantomWallPerfDiag.BasePrefixTypeHits++;
            }

            __state = PhantomWallPerfDiag.IsSpawnPhase() && __instance is Building_OmniPhantomWall2
                ? Stopwatch.GetTimestamp()
                : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state == 0)
                return;

            PhantomWallPerfDiag.BasePostfixCalls++;
            long now = Stopwatch.GetTimestamp();
            PhantomWallPerfDiag.AddMs("base", PhantomWallPerfDiag.ElapsedMsPublic(__state));

            if (PhantomWallPerfDiag.DebugBudget > 0)
            {
                PhantomWallPerfDiag.DebugBudget--;
                double ms = (now - __state) * 1000.0 / Stopwatch.Frequency;
                Log.Message("[PhantomWallPerf] DEBUG base state=" + __state + " now=" + now
                    + " freq=" + Stopwatch.Frequency + " diff=" + (now - __state) + " ms=" + ms.ToString("F3"));
            }
        }
    }

    /// <summary>统计 ListerThings.Add 的耗时（base.SpawnSetup 内）。</summary>
    [HarmonyPatch(typeof(ListerThings), nameof(ListerThings.Add), new[] { typeof(Thing) })]
    public static class Patch_ListerThings_Add_PerfDiag
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddMs("lister", PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    /// <summary>统计 Thing.DirtyMapMesh 的耗时（base.SpawnSetup 内）。</summary>
    [HarmonyPatch(typeof(Thing), nameof(Thing.DirtyMapMesh), new[] { typeof(Map) })]
    public static class Patch_ThingDirtyMapMesh_PerfDiag
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddMs("mesh", PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    /// <summary>统计 MapEvents.Notify_ThingSpawned 的耗时（第三方回调嫌疑点）。</summary>
    [HarmonyPatch(typeof(MapEvents), nameof(MapEvents.Notify_ThingSpawned), new[] { typeof(Thing) })]
    public static class Patch_MapEvents_NotifyThingSpawned_PerfDiag
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddMs("events", PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    /// <summary>统计 AttackTargetsCache.Notify_ThingSpawned 的耗时。</summary>
    [HarmonyPatch(typeof(AttackTargetsCache), nameof(AttackTargetsCache.Notify_ThingSpawned), new[] { typeof(Thing) })]
    public static class Patch_AttackTargetsCache_NotifyThingSpawned_PerfDiag
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddMs("attack", PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    /// <summary>统计 ZoneManager.Notify_NoZoneOverlapThingSpawned 的耗时（internal，用字符串 patch）。</summary>
    [HarmonyPatch(typeof(ZoneManager), "Notify_NoZoneOverlapThingSpawned")]
    public static class Patch_ZoneManager_NotifyNoZoneOverlap_PerfDiag
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddMs("zone", PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    /// <summary>统计 CoverGrid.Register 的耗时。</summary>
    [HarmonyPatch(typeof(CoverGrid), nameof(CoverGrid.Register), new[] { typeof(Thing) })]
    public static class Patch_CoverGrid_Register_PerfDiag
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddMs("cover", PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    /// <summary>统计 LinkGrid.Notify_LinkerCreatedOrDestroyed 的耗时。</summary>
    [HarmonyPatch(typeof(LinkGrid), nameof(LinkGrid.Notify_LinkerCreatedOrDestroyed), new[] { typeof(Thing) })]
    public static class Patch_LinkGrid_NotifyLinker_PerfDiag
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddMs("link", PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    /// <summary>统计 HaulDestinationManager.AddHaulDestination 的耗时。</summary>
    [HarmonyPatch(typeof(HaulDestinationManager), nameof(HaulDestinationManager.AddHaulDestination), new[] { typeof(IHaulDestination) })]
    public static class Patch_HaulDestination_Add_PerfDiag
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddMs("haul", PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    /// <summary>统计 DynamicDrawManager.RegisterDrawable 的耗时。</summary>
    [HarmonyPatch(typeof(DynamicDrawManager), nameof(DynamicDrawManager.RegisterDrawable), new[] { typeof(Thing) })]
    public static class Patch_DynamicDraw_Register_PerfDiag
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddMs("draw", PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    /// <summary>统计 TooltipGiverList.Notify_ThingSpawned 的耗时。</summary>
    [HarmonyPatch(typeof(TooltipGiverList), nameof(TooltipGiverList.Notify_ThingSpawned), new[] { typeof(Thing) })]
    public static class Patch_TooltipGiverList_NotifyThingSpawned_PerfDiag
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddMs("tooltip", PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    /// <summary>
    /// 统计 Building.SpawnSetup 总段（仅幻影墙）。
    /// Thing.SpawnSetup 只占其中 0.01~1.2ms，剩余耗时应落在 edificeGrid.Register、
    /// listerBuildings.Add、MapMeshDirty、glowGrid、AutoHomeAreaMaker、各 lister、
    /// SmoothSurfaceDesignatorUtility、map.events.Notify_BuildingSpawned 等步骤。
    /// 类名加 Patch_Optional_ 前缀，走引导器的 try/catch 分支，签名出错也不会中断其它补丁。
    /// </summary>
    [HarmonyPatch(typeof(Building), nameof(Building.SpawnSetup))]
    public static class Patch_Optional_PhantomWallPerf_BuildingSpawnSetup
    {
        public static void Prefix(Building __instance, out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() && __instance is Building_OmniPhantomWall2
                ? Stopwatch.GetTimestamp()
                : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddMs("building", PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    /// <summary>统计 edificeGrid.Register（ThingGrid.Register）的耗时。</summary>
    [HarmonyPatch(typeof(ThingGrid), nameof(ThingGrid.Register), new[] { typeof(Thing) })]
    public static class Patch_Optional_PhantomWallPerf_ThingGridRegister
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddMs("edifice", PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    /// <summary>统计 ListerBuildings.Add 的耗时。</summary>
    [HarmonyPatch(typeof(ListerBuildings), nameof(ListerBuildings.Add), new[] { typeof(Building) })]
    public static class Patch_Optional_PhantomWallPerf_ListerBuildingsAdd
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddMs("blister", PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    /// <summary>统计 MapDrawer.MapMeshDirty 的耗时（含相邻格/相邻 section 标记）。</summary>
    [HarmonyPatch(typeof(MapDrawer), nameof(MapDrawer.MapMeshDirty), new[] { typeof(IntVec3), typeof(ulong), typeof(bool), typeof(bool) })]
    public static class Patch_Optional_PhantomWallPerf_MapMeshDirty
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddMs("mapmesh", PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    /// <summary>统计 GlowGrid.LightBlockerAdded 的耗时。</summary>
    [HarmonyPatch(typeof(GlowGrid), nameof(GlowGrid.LightBlockerAdded), new[] { typeof(IntVec3) })]
    public static class Patch_Optional_PhantomWallPerf_LightBlockerAdded
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(GlowGrid __instance, IntVec3 cell, long __state)
        {
            if (__state == 0)
                return;
            PhantomWallPerfDiag.AddMs("glow", PhantomWallPerfDiag.ElapsedMsPublic(__state));
            PhantomWallPerfDiag.CaptureGlowStats(__instance, cell);
        }
    }

    /// <summary>统计 SnowGrid.SetDepth 的耗时。</summary>
    [HarmonyPatch(typeof(SnowGrid), nameof(SnowGrid.SetDepth), new[] { typeof(IntVec3), typeof(float) })]
    public static class Patch_Optional_PhantomWallPerf_SnowSetDepth
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddMs("snow", PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    /// <summary>统计 AutoHomeAreaMaker.Notify_BuildingSpawned 的耗时。</summary>
    [HarmonyPatch(typeof(AutoHomeAreaMaker), nameof(AutoHomeAreaMaker.Notify_BuildingSpawned), new[] { typeof(Thing) })]
    public static class Patch_Optional_PhantomWallPerf_AutoHomeArea
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddMs("home", PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    /// <summary>统计 SmoothSurfaceDesignatorUtility.Notify_BuildingSpawned 的耗时。</summary>
    [HarmonyPatch(typeof(SmoothSurfaceDesignatorUtility), nameof(SmoothSurfaceDesignatorUtility.Notify_BuildingSpawned), new[] { typeof(Building) })]
    public static class Patch_Optional_PhantomWallPerf_SmoothSurface
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddMs("smooth", PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    /// <summary>统计 MapEvents.Notify_BuildingSpawned 的耗时（含所有 MapComponent 订阅者）。</summary>
    [HarmonyPatch(typeof(MapEvents), nameof(MapEvents.Notify_BuildingSpawned), new[] { typeof(Building) })]
    public static class Patch_Optional_PhantomWallPerf_MapEventsBuildingSpawned
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.IsSpawnPhase() ? Stopwatch.GetTimestamp() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddMs("bevents", PhantomWallPerfDiag.ElapsedMsPublic(__state));
        }
    }

    // ───────────── Region 重建分阶段诊断 ─────────────

    /// <summary>统计 RegenerateNewRegionsFromDirtyCells（逐脏格尝试生成 Region）的耗时。</summary>
    [HarmonyPatch(typeof(RegionAndRoomUpdater), "RegenerateNewRegionsFromDirtyCells")]
    public static class Patch_Optional_PhantomWallPerf_RegenRegions
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.InRebuild ? PhantomWallPerfDiag.StartTs() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddRegionPhase("regen", PhantomWallPerfDiag.TsToMs(__state));
        }
    }

    /// <summary>统计 CreateOrAttachToExistingDistricts（district 合并/flood）的耗时。</summary>
    [HarmonyPatch(typeof(RegionAndRoomUpdater), "CreateOrAttachToExistingDistricts")]
    public static class Patch_Optional_PhantomWallPerf_CreateDistricts
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.InRebuild ? PhantomWallPerfDiag.StartTs() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddRegionPhase("districts", PhantomWallPerfDiag.TsToMs(__state));
        }
    }

    /// <summary>统计 CreateOrAttachToExistingRooms（room 合并/flood）的耗时。</summary>
    [HarmonyPatch(typeof(RegionAndRoomUpdater), "CreateOrAttachToExistingRooms")]
    public static class Patch_Optional_PhantomWallPerf_CreateRooms
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.InRebuild ? PhantomWallPerfDiag.StartTs() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddRegionPhase("rooms", PhantomWallPerfDiag.TsToMs(__state));
        }
    }

    /// <summary>统计 NotifyAffectedDistrictsAndRoomsAndUpdateTemperatureVacuum（含 RoomShapeChanged）的耗时。</summary>
    [HarmonyPatch(typeof(RegionAndRoomUpdater), "NotifyAffectedDistrictsAndRoomsAndUpdateTemperatureVacuum")]
    public static class Patch_Optional_PhantomWallPerf_NotifyRooms
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.InRebuild ? PhantomWallPerfDiag.StartTs() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddRegionPhase("notifyRooms", PhantomWallPerfDiag.TsToMs(__state));
        }
    }

    /// <summary>统计 RegionDirtyer.SetAllClean（遍历 dirtyCells 重置温度缓存）的耗时。</summary>
    [HarmonyPatch(typeof(RegionDirtyer), "SetAllClean")]
    public static class Patch_Optional_PhantomWallPerf_SetAllClean
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.InRebuild ? PhantomWallPerfDiag.StartTs() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddRegionPhase("setClean", PhantomWallPerfDiag.TsToMs(__state));
        }
    }

    /// <summary>统计单次 RegionMaker.TryGenerateRegionFrom 的耗时、次数与包围盒面积。</summary>
    [HarmonyPatch(typeof(RegionMaker), nameof(RegionMaker.TryGenerateRegionFrom))]
    public static class Patch_Optional_PhantomWallPerf_TryGenerateRegion
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.InRebuild ? PhantomWallPerfDiag.StartTs() : 0;
        }

        public static void Postfix(long __state, Region __result)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddRegionGen(PhantomWallPerfDiag.TsToMs(__state), __result);
        }
    }

    /// <summary>统计 RegisterThingsInRegionListers（按 extentsClose 包围盒 × 9 邻域注册 lister）的耗时。</summary>
    [HarmonyPatch(typeof(RegionMaker), "RegisterThingsInRegionListers")]
    public static class Patch_Optional_PhantomWallPerf_RegionListers
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.InRebuild ? PhantomWallPerfDiag.StartTs() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddRegionPhase("lister", PhantomWallPerfDiag.TsToMs(__state));
        }
    }

    /// <summary>统计 Room.Notify_RoomShapeChanged（含 temperature tracker 与 auto-roof 入队）的耗时。</summary>
    [HarmonyPatch(typeof(Room), nameof(Room.Notify_RoomShapeChanged))]
    public static class Patch_Optional_PhantomWallPerf_RoomShapeChanged
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.InRebuild ? PhantomWallPerfDiag.StartTs() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddRegionPhase("roomShape", PhantomWallPerfDiag.TsToMs(__state));
        }
    }

    /// <summary>统计 AutoBuildRoofAreaSetter.TryGenerateAreaNow（Cells×8 邻域 + innerCells O(n²) Contains）的耗时。</summary>
    [HarmonyPatch(typeof(AutoBuildRoofAreaSetter), "TryGenerateAreaNow")]
    public static class Patch_Optional_PhantomWallPerf_AutoRoof
    {
        public static void Prefix(out long __state)
        {
            __state = PhantomWallPerfDiag.InRebuild ? PhantomWallPerfDiag.StartTs() : 0;
        }

        public static void Postfix(long __state)
        {
            if (__state != 0)
                PhantomWallPerfDiag.AddRegionPhase("roof", PhantomWallPerfDiag.TsToMs(__state));
        }
    }
}
