using System.Collections.Generic;
using Verse;
using UnityEngine;

namespace FullyAutomaticOmniCrafter
{
    /// <summary>
    /// 超维存储仓右键菜单的重新生成模式（§4 右键菜单性能优化）。
    /// 右键 vault 建筑时全部视图副本进入点击目标集，全量重生成开销 O(副本数×workgiver数)，
    /// 此设置控制菜单打开期间的重新生成频率以缓解卡顿。
    /// </summary>
    public enum VaultMenuRefreshMode
    {
        /// <summary>快照模式：打开后永不重新生成，点击选项时由 PreOptionChosen 校验兜底。性能最好，默认。</summary>
        Lazy,
        /// <summary>每 N 渲染帧全量重新生成一次（默认 60 帧）。</summary>
        Periodic,
        /// <summary>每 N 真实秒全量重新生成一次（最少 4 帧间隔），帧率无关。</summary>
        Adaptive,
    }

    /// <summary>
    /// 超维存储仓右键菜单的显示形态（每建筑独立，见 Building_OuterrealmVault.RightClickMenuMode）。
    /// 自定义模式：右键该 vault 时打开大型可搜索列表界面并暂停游戏（仅该 vault 的菜单生效）。
    /// </summary>
    public enum RightClickMenuMode
    {
        /// <summary>原版右键菜单（默认）。</summary>
        Vanilla,
        /// <summary>自制大列表（搜索 + 暂停 + 视口裁剪）。</summary>
        CustomList,
    }

    /// <summary>
    /// 超维存储仓启用自定义右键菜单后的内部样式（每建筑独立）。
    /// </summary>
    public enum VaultCustomMenuMode
    {
        /// <summary>兼容旧实现：一次生成全部目标的全部操作，再显示可搜索大列表。</summary>
        FullOptionList,
        /// <summary>性能模式：先显示轻量物品列表，选择物品后只生成该目标的操作。</summary>
        ItemThenOption,
    }

    // ─── Global Settings (cross-save favorites) ───────────────────────────────
    public class OmniCrafterSettings : ModSettings
    {
        public List<string> globalFavorites = new List<string>();
        public List<SurgeryTemplate> globalSurgeryTemplates = new List<SurgeryTemplate>();

        /// <summary>
        /// 超维存储仓右键菜单重新生成模式（§4）。
        /// </summary>
        public VaultMenuRefreshMode vaultMenuRefreshMode = VaultMenuRefreshMode.Lazy;

        /// <summary>Periodic 模式的重新生成间隔（渲染帧数，默认 60 = 1 秒 @60FPS）。</summary>
        public int vaultMenuRefreshFrames = 60;

        /// <summary>Adaptive 模式的重新生成间隔（百分之一秒，默认 100 = 1.0 秒）。</summary>
        public int vaultMenuRefreshHundredths = 100;

        /// <summary>
        /// 超维存储仓中的物品是否不计入殖民地财富（默认开启）。
        /// 开启后，vault 视图副本的市值从 WealthWatcher.CalculateWealthItems 结果中排除，
        /// 不影响袭击点数计算（借出/正在搬运中的物化副本仍正常计入，因其已真 Spawned 在地图上）。
        /// </summary>
        public bool vaultExcludeFromWealth = true;

        /// <summary>
        /// 是否启用拼音搜索（支持全拼和首字母缩写）。
        /// 可在搜索栏旁的"拼"按钮中切换，也可在 Mod 设置页面切换。
        /// </summary>
        public bool enablePinyinSearch = false;

        /// <summary>
        /// 万能重生平台操作界面是否加载并显示 Pawn 图像（头像）。
        /// 默认关闭：界面打开时不加载 Pawn 图像，显著加速界面打开速度；
        /// 打开界面后可在界面内或 Mod 设置页打开此开关，此时才加载并显示图像。
        /// </summary>
        public bool resurrectorShowPawnIcons = false;

        // ─── Power cost polynomial coefficients ───────────────────────────
        // X = marketValue [+ mass if xIncludeMass] [+ maxHP if xIncludeHitPoints]
        // Y = a + b*X + c*X^2 + d*X^3 + e*X^4 + g*log10(X) + n*ln(X)
        // Final cost = Y * qualityMultiplier * count
        public float powerCostA = 0f;
        public float powerCostB = 1f;
        public float powerCostC = 0f;
        public float powerCostD = 0f;
        public float powerCostE = 0f;
        public float powerCostG = 0f;
        public float powerCostN = 0f;

        /// <summary>是否将物品重量（Mass）加入 X 的计算。</summary>
        public bool xIncludeMass = false;
        /// <summary>是否将物品最大耐久（MaxHitPoints）加入 X 的计算。</summary>
        public bool xIncludeHitPoints = false;

        // ─── MEC energy polynomial coefficients ───────────────────────────────
        // X = marketValue [+ mass if mecXIncludeMass] [+ maxHP if mecXIncludeHitPoints]
        // Y = a + b*X + c*X^2 + d*X^3 + e*X^4 + g*log10(X) + n*ln(X)
        // Energy per item = Y * qualityMultiplier * stackCount
        public float mecEnergyA = 0f;
        public float mecEnergyB = 1f;
        public float mecEnergyC = 0f;
        public float mecEnergyD = 0f;
        public float mecEnergyE = 0f;
        public float mecEnergyG = 0f;
        public float mecEnergyN = 0f;

        /// <summary>是否将物品重量（Mass）加入 MEC 转化公式的 X。</summary>
        public bool mecXIncludeMass = true;
        /// <summary>是否将物品最大耐久（MaxHitPoints）加入 MEC 转化公式的 X。</summary>
        public bool mecXIncludeHitPoints = true;
        
        public OmniPhantomWall2_PassabilitySettings customPassabilitySettings = new OmniPhantomWall2_PassabilitySettings();

        // ─── 万能工作站代理状态悬浮监视面板（OmniWorkstationMonitor）─────────
        /// <summary>
        /// 【已弃用】悬浮监视面板的可见性已迁移到**存档级**（GameComponent_OmniWorkProxyRegistry.MonitorVisible），
        /// 以满足"新存档默认不显示"。本字段仅为兼容旧配置文件而保留读取，不再参与任何显示判定。
        /// </summary>
        public bool omniWorkstationMonitorVisible = false;
        /// <summary>悬浮面板左上角锚点（逻辑屏幕坐标）；小于 0 表示从未拖动、使用默认位置。</summary>
        public float omniWorkstationMonitorX = -1f;
        public float omniWorkstationMonitorY = -1f;
        /// <summary>悬浮监视窗口尺寸；小于等于 0 表示使用默认尺寸。</summary>
        public float omniWorkstationMonitorWidth = -1f;
        public float omniWorkstationMonitorHeight = -1f;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Collections.Look(ref globalFavorites, "globalFavorites", LookMode.Value);
            if (globalFavorites == null) globalFavorites = new List<string>();

            Scribe_Collections.Look(ref globalSurgeryTemplates, "globalSurgeryTemplates", LookMode.Deep);
            if (globalSurgeryTemplates == null) globalSurgeryTemplates = new List<SurgeryTemplate>();

            Scribe_Values.Look(ref enablePinyinSearch, "enablePinyinSearch", false);
            if (Scribe.mode == LoadSaveMode.LoadingVars) enablePinyinSearch = false;
            Scribe_Values.Look(ref resurrectorShowPawnIcons, "resurrectorShowPawnIcons", false);

            // ── 超维存储仓物品是否计入殖民地财富（默认不计入） ──
            Scribe_Values.Look(ref vaultExcludeFromWealth, "vaultExcludeFromWealth", true);

            // ── §4 超维存储仓右键菜单刷新模式 ──
            Scribe_Values.Look(ref vaultMenuRefreshMode, "vaultMenuRefreshMode", VaultMenuRefreshMode.Lazy);
            Scribe_Values.Look(ref vaultMenuRefreshFrames, "vaultMenuRefreshFrames", 60);
            Scribe_Values.Look(ref vaultMenuRefreshHundredths, "vaultMenuRefreshHundredths", 100);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                vaultMenuRefreshFrames = Mathf.Max(1, vaultMenuRefreshFrames);
                vaultMenuRefreshHundredths = Mathf.Max(0, vaultMenuRefreshHundredths);
            }
            // ── §4 右键 vault 菜单显示形态：已迁移为每建筑独立字段（Building_OuterrealmVault），
            // 随存档保存，不再作为全局 Mod 设置（旧配置文件中的遗留节点由 Scribe 自动忽略）。
            Scribe_Values.Look(ref powerCostA, "powerCostA", 0f);
            Scribe_Values.Look(ref powerCostB, "powerCostB", 1f);
            Scribe_Values.Look(ref powerCostC, "powerCostC", 0f);
            Scribe_Values.Look(ref powerCostD, "powerCostD", 0f);
            Scribe_Values.Look(ref powerCostE, "powerCostE", 0f);
            Scribe_Values.Look(ref powerCostG, "powerCostG", 0f);
            Scribe_Values.Look(ref powerCostN, "powerCostN", 0f);
            Scribe_Values.Look(ref xIncludeMass, "xIncludeMass", false);
            Scribe_Values.Look(ref xIncludeHitPoints, "xIncludeHitPoints", false);
            Scribe_Values.Look(ref mecEnergyA, "mecEnergyA", 0f);
            Scribe_Values.Look(ref mecEnergyB, "mecEnergyB", 1f);
            Scribe_Values.Look(ref mecEnergyC, "mecEnergyC", 0f);
            Scribe_Values.Look(ref mecEnergyD, "mecEnergyD", 0f);
            Scribe_Values.Look(ref mecEnergyE, "mecEnergyE", 0f);
            Scribe_Values.Look(ref mecEnergyG, "mecEnergyG", 0f);
            Scribe_Values.Look(ref mecEnergyN, "mecEnergyN", 0f);
            Scribe_Values.Look(ref mecXIncludeMass, "mecXIncludeMass", true);
            Scribe_Values.Look(ref mecXIncludeHitPoints, "mecXIncludeHitPoints", true);
            
            Scribe_Deep.Look(ref customPassabilitySettings, "customPassabilitySettings");
            if (customPassabilitySettings == null) customPassabilitySettings = new OmniPhantomWall2_PassabilitySettings();

            // ── 万能工作站代理状态悬浮监视面板状态 ──
            Scribe_Values.Look(ref omniWorkstationMonitorVisible, "omniWorkstationMonitorVisible", false);
            Scribe_Values.Look(ref omniWorkstationMonitorX, "omniWorkstationMonitorX", -1f);
            Scribe_Values.Look(ref omniWorkstationMonitorY, "omniWorkstationMonitorY", -1f);
            Scribe_Values.Look(ref omniWorkstationMonitorWidth, "omniWorkstationMonitorWidth", -1f);
            Scribe_Values.Look(ref omniWorkstationMonitorHeight, "omniWorkstationMonitorHeight", -1f);

            // ── 万能工作站跨图入口授权模式 ──
            Scribe_Values.Look(ref entryAuthStrict, "entryAuthStrict", true);

            // ── 万能工作站任务日志窗口 ──
            Scribe_Values.Look(ref omniWorkJournalX, "omniWorkJournalX", -1f);
            Scribe_Values.Look(ref omniWorkJournalY, "omniWorkJournalY", -1f);
            Scribe_Values.Look(ref omniWorkJournalWidth, "omniWorkJournalWidth", -1f);
            Scribe_Values.Look(ref omniWorkJournalHeight, "omniWorkJournalHeight", -1f);

            // ── 万能工作站工作诊断面板 ──
            Scribe_Values.Look(ref omniWorkDiagnosticsX, "omniWorkDiagnosticsX", -1f);
            Scribe_Values.Look(ref omniWorkDiagnosticsY, "omniWorkDiagnosticsY", -1f);
            Scribe_Values.Look(ref omniWorkDiagnosticsWidth, "omniWorkDiagnosticsWidth", -1f);
            Scribe_Values.Look(ref omniWorkDiagnosticsHeight, "omniWorkDiagnosticsHeight", -1f);
            Scribe_Values.Look(ref omniWorkDiagnosticsScanInterval, "omniWorkDiagnosticsScanInterval", 600);

            // ── 非工作型任务拦截（默认开启） ──
            Scribe_Values.Look(ref rejectNonWorkProxyJobs, "rejectNonWorkProxyJobs", true);
        }

        /// <summary>
        /// 跨图入口授权是否严格（默认 true）。
        /// true = 未授权的地图直接拒绝派发（`ThinkResult.NoJob`）；false = 仅警告，仍放行但写日志便于诊断。
        /// </summary>
        public bool entryAuthStrict = true;

        // ─── 万能工作站任务日志窗口 ─────────────────────────────────────────
        /// <summary>任务日志窗口左上角锚点（逻辑屏幕坐标）；小于 0 表示使用默认位置。</summary>
        public float omniWorkJournalX = -1f;
        public float omniWorkJournalY = -1f;
        /// <summary>任务日志窗口尺寸；小于等于 0 表示使用默认尺寸。</summary>
        public float omniWorkJournalWidth = -1f;
        public float omniWorkJournalHeight = -1f;

        // ─── 万能工作站工作诊断面板 ────────────────────────────────────────
        /// <summary>工作诊断面板左上角锚点（逻辑屏幕坐标）；小于 0 表示使用默认位置。</summary>
        public float omniWorkDiagnosticsX = -1f;
        public float omniWorkDiagnosticsY = -1f;
        /// <summary>工作诊断面板尺寸；小于等于 0 表示使用默认尺寸。</summary>
        public float omniWorkDiagnosticsWidth = -1f;
        public float omniWorkDiagnosticsHeight = -1f;
        /// <summary>工作诊断自动重扫间隔（tick），可选 60/180/300/600。</summary>
        public int omniWorkDiagnosticsScanInterval = 600;

        /// <summary>
        /// 代理是否拒绝第三方 ThinkNode 派发的非工作型任务（默认开启）。
        /// 若发现第三方用 JobGiver 派发的合法工作被误伤，可关闭并用任务日志确认来源。
        /// </summary>
        public bool rejectNonWorkProxyJobs = true;
    }

}
