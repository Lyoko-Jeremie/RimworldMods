using System.Collections.Generic;
using Verse;
using UnityEngine;

namespace FullyAutomaticOmniCrafter
{

    public class OmniCrafterMod : Mod
    {
        public static OmniCrafterMod Instance { get; private set; }
        public static HarmonyLib.Harmony HarmonyInstance { get; private set; }

        public static OmniCrafterSettings Settings;
        private Vector2 _scrollPos = Vector2.zero;

        // 超维存储仓右键菜单刷新间隔输入缓冲（避免 TextField 重绘吞掉中间输入）
        private string _vaultFramesBuffer;
        private string _vaultSecondsBuffer;

        // Graph display range / scale options
        private float _powerGraphXMin = 0f;
        private float _powerGraphXMax = 500f;
        private float _powerGraphYMin = 0f;
        private float _powerGraphYMax = 500f;
        private bool  _powerLogX      = false;
        private bool  _powerLogY      = false;

        private float _mecGraphXMin = 0f;
        private float _mecGraphXMax = 500f;
        private float _mecGraphYMin = 0f;
        private float _mecGraphYMax = 500f;
        private bool  _mecLogX      = false;
        private bool  _mecLogY      = false;

        public OmniCrafterMod(ModContentPack content) : base(content)
        {
            Instance = this;
            Settings = GetSettings<OmniCrafterSettings>();
            
            // HarmonyLib.Harmony.DEBUG = true;
            HarmonyInstance = new HarmonyLib.Harmony("Jeremie.Fully.Automatic.OmniCrafter");

            // 【重要】这里绝不能安装任何补丁。
            // 本构造函数运行于 LoadedModManager.CreateModClasses()，此时 DefDatabase 尚未填充。
            // 而 Harmony 2.4 底层走 MonoMod，建立 detour 时会调用
            // System.RuntimeMethodHandle.GetFunctionPointer()，Mono 会借此运行
            // "被 patch 方法所属类型"的静态构造。若该类型像 RJW 的 rjw.xxx 那样在 cctor 里
            // 用 DefDatabase<T>.GetNamed 取值，其字段就会被永久钉成 null（静态字段只初始化
            // 一次），导致该 mod 全面失效。全部补丁安装因此移到 [StaticConstructorOnStartup]
            // （def 加载之后），见本文件末尾的 OmniCrafterHarmonyBootstrap。
        }

        // ── Formula evaluation ────────────────────────────────────────────────
        private static float EvalPoly(float a, float b, float c, float d, float e, float g, float n, float x)
        {
            float logTerm = (g != 0f && x > 0f) ? g * Mathf.Log10(x) : 0f;
            float lnTerm  = (n != 0f && x > 0f) ? n * Mathf.Log(x)   : 0f;
            return a + b * x + c * x * x + d * x * x * x + e * x * x * x * x + logTerm + lnTerm;
        }

        // ── Graph drawing ─────────────────────────────────────────────────────
        /// <summary>
        /// Draws a preview of the polynomial over [xMin,xMax] × [yMin,yMax].
        /// Supports optional log10 scaling (only when the respective min > 0).
        /// Draws the X-axis (y=0) and Y-axis (x=0) when they fall within the range,
        /// enabling display of all four quadrants.
        /// </summary>
        private static void DrawFormulaGraph(
            Rect rect,
            float a, float b, float c, float d, float e, float g, float n,
            float xMin, float xMax, float yMin, float yMax, bool logX, bool logY)
        {
            const int   samples = 300;
            const float padL    = 56f;
            const float padB    = 22f;
            const float padR    = 8f;
            const float padT    = 8f;

            Widgets.DrawBoxSolid(rect, new Color(0.08f, 0.08f, 0.08f, 0.9f));

            float plotW = rect.width  - padL - padR;
            float plotH = rect.height - padT - padB;
            if (plotW <= 0f || plotH <= 0f) return;

            // Log scale is only valid when the entire range is positive
            bool useLogX = logX && xMin > 0f && xMax > 0f;
            bool useLogY = logY && yMin > 0f && yMax > 0f;

            float lxLo = useLogX ? Mathf.Log10(Mathf.Max(xMin, 1e-6f)) : 0f;
            float lxHi = useLogX ? Mathf.Log10(xMax) : 0f;
            float lyLo = useLogY ? Mathf.Log10(Mathf.Max(yMin, 1e-6f)) : 0f;
            float lyHi = useLogY ? Mathf.Log10(yMax) : 0f;

            // Normalised [0,1] mapping (0 = min edge, 1 = max edge)
            float NormX(float x)
            {
                if (useLogX) return x <= 0f ? 0f : (Mathf.Log10(x) - lxLo) / (lxHi - lxLo);
                return (xMax != xMin) ? (x - xMin) / (xMax - xMin) : 0f;
            }
            float NormY(float y)
            {
                if (useLogY) return y <= 0f ? -1f : (Mathf.Log10(y) - lyLo) / (lyHi - lyLo);
                return (yMax != yMin) ? (y - yMin) / (yMax - yMin) : 0f;
            }

            // Sample X-values uniformly in linear or log space
            float SampleX(int i)
            {
                float t = (float)i / samples;
                if (useLogX) return Mathf.Pow(10f, lxLo + (lxHi - lxLo) * t);
                return xMin + (xMax - xMin) * t;
            }

            // Screen-space helpers (no clamping, let clip handle it)
            float Sx(float nx) => rect.x + padL + nx * plotW;
            float Sy(float ny) => rect.y + padT + plotH - ny * plotH;

            // ── Grid lines ────────────────────────────────────────────────
            Color gridColor = new Color(0.3f, 0.3f, 0.3f, 0.5f);
            for (int gi = 1; gi <= 4; gi++)
            {
                float t  = gi / 4f;
                float gx = useLogX ? Mathf.Pow(10f, lxLo + (lxHi - lxLo) * t) : xMin + (xMax - xMin) * t;
                float gy = useLogY ? Mathf.Pow(10f, lyLo + (lyHi - lyLo) * t) : yMin + (yMax - yMin) * t;

                float sx = Sx(NormX(gx));
                Widgets.DrawLine(new Vector2(sx, rect.y + padT),
                                 new Vector2(sx, rect.y + padT + plotH), gridColor, 1f);

                float sy = Sy(NormY(gy));
                Widgets.DrawLine(new Vector2(rect.x + padL, sy),
                                 new Vector2(rect.x + padL + plotW, sy), gridColor, 1f);
            }

            // ── Border ────────────────────────────────────────────────────
            Color borderColor = new Color(0.5f, 0.5f, 0.5f, 0.8f);
            float bL = rect.x + padL, bR = rect.x + padL + plotW;
            float bT = rect.y + padT, bB = rect.y + padT + plotH;
            Widgets.DrawLine(new Vector2(bL, bT), new Vector2(bR, bT), borderColor, 1f);
            Widgets.DrawLine(new Vector2(bL, bB), new Vector2(bR, bB), borderColor, 1f);
            Widgets.DrawLine(new Vector2(bL, bT), new Vector2(bL, bB), borderColor, 1f);
            Widgets.DrawLine(new Vector2(bR, bT), new Vector2(bR, bB), borderColor, 1f);

            // ── Axes (drawn at x=0 / y=0 when within the visible range) ──
            Color axisColor = new Color(0.85f, 0.85f, 0.85f, 1f);
            // Horizontal axis (y = 0)
            if (yMin <= 0f && yMax >= 0f)
            {
                float sy = Sy(NormY(0f));
                Widgets.DrawLine(new Vector2(bL, sy), new Vector2(bR, sy), axisColor, 1.5f);
            }
            // Vertical axis (x = 0)
            if (xMin <= 0f && xMax >= 0f)
            {
                float sx = Sx(NormX(0f));
                Widgets.DrawLine(new Vector2(sx, bT), new Vector2(sx, bB), axisColor, 1.5f);
            }

            // ── Tick labels ───────────────────────────────────────────────
            GUI.color = new Color(0.8f, 0.8f, 0.8f);
            for (int ti = 0; ti <= 4; ti++)
            {
                float t  = ti / 4f;
                float tx = useLogX ? Mathf.Pow(10f, lxLo + (lxHi - lxLo) * t) : xMin + (xMax - xMin) * t;
                float sx = Sx(NormX(tx));
                Widgets.Label(new Rect(sx - 18f, bB + 2f, 36f, 16f), tx.ToString("G3"));
            }
            for (int ti = 0; ti <= 4; ti++)
            {
                float t  = ti / 4f;
                float ty = useLogY ? Mathf.Pow(10f, lyLo + (lyHi - lyLo) * t) : yMin + (yMax - yMin) * t;
                float sy = Sy(NormY(ty));
                Widgets.Label(new Rect(rect.x, sy - 8f, padL - 4f, 16f), ty.ToString("G3"));
            }
            GUI.color = Color.white;

            // ── Curve (clipped to plot area) ──────────────────────────────
            GUI.BeginClip(new Rect(bL, bT, plotW, plotH));
            Vector2? prev = null;
            for (int i = 0; i <= samples; i++)
            {
                float x  = SampleX(i);
                float y  = EvalPoly(a, b, c, d, e, g, n, x);
                float ny = NormY(y);
                // Discard points far outside the visible band to keep GL clean
                if (ny < -0.1f || ny > 1.1f) { prev = null; continue; }
                Vector2 cur = new Vector2(
                    Mathf.Clamp01(NormX(x)) * plotW,
                    plotH - Mathf.Clamp(ny, 0f, 1f) * plotH
                );
                if (prev.HasValue)
                    Widgets.DrawLine(prev.Value, cur, Color.cyan, 1.5f);
                prev = cur;
            }
            GUI.EndClip();
        }

        public override string SettingsCategory() => "OuterrealmTech 超维科技";

        public override void DoSettingsWindowContents(Rect inRect)
        {
            // Graph is square: height == available listing width
            float graphH = inRect.width - 20f;

            const float lineH  = 28f;
            const float checkH = 30f;

            // Estimate total scrollable content height
            float vaultSectionH = 320f + checkH + 4f; // 超维存储仓右键菜单刷新模式区 + 显示形态区 + 财富排除开关
            float sectionH =
                48f + 4f                  // 2 section header labels + gap
                + checkH * 2 + 4f         // 2 X-composition toggles + gap
                + lineH * 7 + 4f          // 7 coefficient rows + gap
                + 4f + graphH             // inner gap + square graph
                + lineH * 4               // xMin, xMax, yMin, yMax range rows
                + checkH * 2              // logX + logY toggles
                + 12f + 30f;              // gap + reset button

            // 末尾额外加上“跨图工作准入”区：GapLine + 2 行说明 + 2 个单选按钮。
            float entryAuthSectionH = 12f + lineH * 2 + 4f + checkH * 2;
            float contentH = vaultSectionH + checkH + 12f + checkH + 4f + entryAuthSectionH +
                             sectionH + 16f + sectionH;

            Rect viewRect = new Rect(0f, 0f, inRect.width - 20f, contentH);
            Widgets.BeginScrollView(inRect, ref _scrollPos, viewRect);

            Listing_Standard listing = new Listing_Standard();
            listing.Begin(viewRect);

            // ── Pinyin search ────────────────────────────────────────────
            listing.CheckboxLabeled(
                "OmniCrafter_EnablePinyinSearch".Translate(),
                ref Settings.enablePinyinSearch);

            // ── 万能工作站跨图入口授权模式 ────────────────────────────────
            listing.GapLine(12f);
            listing.Label("OmniWorkstation_EntryAuthLabel".Translate());
            listing.Label("OmniWorkstation_EntryAuthDesc".Translate());
            listing.Gap(4f);
            bool entryAuthStrict = Settings.entryAuthStrict;
            if (listing.RadioButton("OmniWorkstation_EntryAuthStrict".Translate(), entryAuthStrict,
                    tooltip: "OmniWorkstation_EntryAuthStrictDesc".Translate()))
            {
                Settings.entryAuthStrict = true;
                OmniWorkProxyEntryAuthorization.InvalidateAll();
            }
            if (listing.RadioButton("OmniWorkstation_EntryAuthWarn".Translate(), !entryAuthStrict,
                    tooltip: "OmniWorkstation_EntryAuthWarnDesc".Translate()))
            {
                Settings.entryAuthStrict = false;
                OmniWorkProxyEntryAuthorization.InvalidateAll();
            }

            // ── 万能工作站非工作型任务拦截（默认开启） ──────────────────
            listing.GapLine(12f);
            listing.CheckboxLabeled(
                "OmniWorkstation_RejectNonWork".Translate(),
                ref Settings.rejectNonWorkProxyJobs,
                "OmniWorkstation_RejectNonWorkDesc".Translate());

            // ── 超维存储仓右键菜单刷新模式（§4） ────────────────────────
            listing.GapLine(12f);
            listing.Label("VaultMenuRefreshModeLabel".Translate());
            listing.Label("VaultMenuRefreshModeDesc".Translate());
            listing.Gap(4f);
            if (listing.RadioButton(
                "VaultMenuRefreshModeLazy".Translate(),
                Settings.vaultMenuRefreshMode == VaultMenuRefreshMode.Lazy,
                tooltip: "VaultMenuRefreshModeLazyDesc".Translate()))
            {
                Settings.vaultMenuRefreshMode = VaultMenuRefreshMode.Lazy;
            }
            if (listing.RadioButton(
                "VaultMenuRefreshModePeriodic".Translate(),
                Settings.vaultMenuRefreshMode == VaultMenuRefreshMode.Periodic,
                tooltip: "VaultMenuRefreshModePeriodicDesc".Translate()))
            {
                Settings.vaultMenuRefreshMode = VaultMenuRefreshMode.Periodic;
            }
            if (Settings.vaultMenuRefreshMode == VaultMenuRefreshMode.Periodic)
            {
                Rect framesRow = listing.GetRect(lineH);
                const float inputW = 80f;
                Widgets.Label(
                    new Rect(framesRow.x, framesRow.y, framesRow.width - inputW - 6f, framesRow.height),
                    "VaultMenuRefreshFramesLabel".Translate());
                if (_vaultFramesBuffer == null)
                {
                    _vaultFramesBuffer = Settings.vaultMenuRefreshFrames.ToString();
                }
                string framesEdited = Widgets.TextField(
                    new Rect(framesRow.x + framesRow.width - inputW, framesRow.y, inputW, framesRow.height),
                    _vaultFramesBuffer);
                if (framesEdited != _vaultFramesBuffer)
                {
                    _vaultFramesBuffer = framesEdited;
                    if (int.TryParse(framesEdited, out int parsed) && parsed > 0)
                    {
                        Settings.vaultMenuRefreshFrames = parsed;
                    }
                }
            }
            if (listing.RadioButton(
                "VaultMenuRefreshModeAdaptive".Translate(),
                Settings.vaultMenuRefreshMode == VaultMenuRefreshMode.Adaptive,
                tooltip: "VaultMenuRefreshModeAdaptiveDesc".Translate()))
            {
                Settings.vaultMenuRefreshMode = VaultMenuRefreshMode.Adaptive;
            }
            if (Settings.vaultMenuRefreshMode == VaultMenuRefreshMode.Adaptive)
            {
                Rect secondsRow = listing.GetRect(lineH);
                const float inputW = 80f;
                Widgets.Label(
                    new Rect(secondsRow.x, secondsRow.y, secondsRow.width - inputW - 6f, secondsRow.height),
                    "VaultMenuRefreshSecondsLabel".Translate());
                if (_vaultSecondsBuffer == null)
                {
                    _vaultSecondsBuffer = (Settings.vaultMenuRefreshHundredths / 100f).ToString("0.##");
                }
                string secondsEdited = Widgets.TextField(
                    new Rect(secondsRow.x + secondsRow.width - inputW, secondsRow.y, inputW, secondsRow.height),
                    _vaultSecondsBuffer);
                if (secondsEdited != _vaultSecondsBuffer)
                {
                    _vaultSecondsBuffer = secondsEdited;
                    if (float.TryParse(secondsEdited, out float sec) && sec >= 0f)
                    {
                        Settings.vaultMenuRefreshHundredths = Mathf.RoundToInt(sec * 100f);
                    }
                }
            }

            // ── 超维存储仓物品是否计入殖民地财富 ──────────────────────
            listing.Gap(4f);
            listing.CheckboxLabeled(
                "OmniCrafter_VaultExcludeFromWealth".Translate(),
                ref Settings.vaultExcludeFromWealth,
                "OmniCrafter_VaultExcludeFromWealthDesc".Translate());

            // ── 右键 vault 菜单显示形态：已迁移为每建筑独立设置（建筑 gizmo 切换，随存档保存），
            // 不再提供全局 Mod 设置项。此处仅保留刷新模式相关设置（见上）。 ──────────

            // ── Omni Resurrector UI options ──────────────────────────────
            listing.CheckboxLabeled(
                "OmniResurrector_ShowPawnIcons".Translate(),
                ref Settings.resurrectorShowPawnIcons,
                "OmniResurrector_ShowPawnIconsDesc".Translate());

            // ── Helper: coefficient row (label + text field + slider) ────
            void CoeffRow(string labelKey, ref float val, float min, float max)
            {
                Rect rowRect = listing.GetRect(lineH);
                const float lw = 110f, fw = 70f, gap = 6f;
                Widgets.Label(new Rect(rowRect.x, rowRect.y, lw, rowRect.height), labelKey.Translate());
                string valStr = val.ToString("G4");
                string edited = Widgets.TextField(new Rect(rowRect.x + lw + gap, rowRect.y, fw, rowRect.height), valStr);
                if (edited != valStr && float.TryParse(edited, out float parsed))
                    val = Mathf.Clamp(parsed, min, max);
                val = Widgets.HorizontalSlider(
                    new Rect(rowRect.x + lw + fw + gap * 2f, rowRect.y, rowRect.width - lw - fw - gap * 2f, rowRect.height),
                    val, min, max, middleAlignment: false, label: null,
                    leftAlignedLabel: min.ToString("G3"), rightAlignedLabel: max.ToString("G3"));
                val = Mathf.Clamp(val, min, max);
            }

            // ── Helper: range slider row (label + text field + slider) ───
            void RangeRow(string labelKey, ref float val, float minBound, float maxBound)
            {
                Rect rowRect = listing.GetRect(lineH);
                const float lw = 120f, fw = 80f, gap = 6f;
                Widgets.Label(new Rect(rowRect.x, rowRect.y, lw, rowRect.height), labelKey.Translate());
                string valStr = val.ToString("G5");
                string edited = Widgets.TextField(new Rect(rowRect.x + lw + gap, rowRect.y, fw, rowRect.height), valStr);
                if (edited != valStr && float.TryParse(edited, out float parsed))
                    val = Mathf.Clamp(parsed, minBound, maxBound);
                val = Widgets.HorizontalSlider(
                    new Rect(rowRect.x + lw + fw + gap * 2f, rowRect.y, rowRect.width - lw - fw - gap * 2f, rowRect.height),
                    val, minBound, maxBound, middleAlignment: false, label: null,
                    leftAlignedLabel: minBound.ToString("G3"), rightAlignedLabel: maxBound.ToString("G3"));
                val = Mathf.Clamp(val, minBound, maxBound);
            }

            // ════════════════════════════════════════════════════════════
            // OmniCrafter power-cost formula section
            // ════════════════════════════════════════════════════════════
            listing.Gap();
            listing.Label("OmniCrafter_PowerCostFormula".Translate());
            listing.Label("OmniCrafter_PowerCostFormulaDesc".Translate());
            listing.Gap(4f);

            listing.CheckboxLabeled("OmniCrafter_XIncludeMass".Translate(),
                ref Settings.xIncludeMass, "OmniCrafter_XIncludeMassDesc".Translate());
            listing.CheckboxLabeled("OmniCrafter_XIncludeHitPoints".Translate(),
                ref Settings.xIncludeHitPoints, "OmniCrafter_XIncludeHitPointsDesc".Translate());
            listing.Gap(4f);

            CoeffRow("OmniCrafter_PowerCostA", ref Settings.powerCostA, -1000000f, 1000000f);
            CoeffRow("OmniCrafter_PowerCostB", ref Settings.powerCostB, -100f,     100f);
            CoeffRow("OmniCrafter_PowerCostC", ref Settings.powerCostC, -100f,     100f);
            CoeffRow("OmniCrafter_PowerCostD", ref Settings.powerCostD, -100f,     100f);
            CoeffRow("OmniCrafter_PowerCostE", ref Settings.powerCostE, -100f,     100f);
            CoeffRow("OmniCrafter_PowerCostG", ref Settings.powerCostG, -1000f,    1000f);
            CoeffRow("OmniCrafter_PowerCostN", ref Settings.powerCostN, -1000f,    1000f);

            // ── Power formula graph (1:1 square) ─────────────────────────
            listing.Gap(4f);
            DrawFormulaGraph(listing.GetRect(graphH),
                Settings.powerCostA, Settings.powerCostB, Settings.powerCostC,
                Settings.powerCostD, Settings.powerCostE, Settings.powerCostG,
                Settings.powerCostN,
                _powerGraphXMin, _powerGraphXMax,
                _powerGraphYMin, _powerGraphYMax,
                _powerLogX, _powerLogY);

            RangeRow("OmniCrafter_GraphXMin", ref _powerGraphXMin, -10000f,  0f);
            RangeRow("OmniCrafter_GraphXMax", ref _powerGraphXMax,  1f,  10000f);
            RangeRow("OmniCrafter_GraphYMin", ref _powerGraphYMin, -1000000f, 0f);
            RangeRow("OmniCrafter_GraphYMax", ref _powerGraphYMax,  1f,  1000000f);

            listing.CheckboxLabeled("OmniCrafter_GraphLogX".Translate(), ref _powerLogX,
                "OmniCrafter_GraphLogXDesc".Translate());
            listing.CheckboxLabeled("OmniCrafter_GraphLogY".Translate(), ref _powerLogY,
                "OmniCrafter_GraphLogYDesc".Translate());

            listing.Gap();
            if (listing.ButtonText("OmniCrafter_PowerCostReset".Translate()))
            {
                Settings.powerCostA = 0f; Settings.powerCostB = 1f;
                Settings.powerCostC = 0f; Settings.powerCostD = 0f;
                Settings.powerCostE = 0f; Settings.powerCostG = 0f;
                Settings.powerCostN = 0f;
                Settings.xIncludeMass = false; Settings.xIncludeHitPoints = false;
            }

            // ════════════════════════════════════════════════════════════
            // MEC energy formula section
            // ════════════════════════════════════════════════════════════
            listing.GapLine(16f);
            listing.Label("OmniCrafter_MecEnergyFormula".Translate());
            listing.Label("OmniCrafter_MecEnergyFormulaDesc".Translate());
            listing.Gap(4f);

            listing.CheckboxLabeled("OmniCrafter_MecXIncludeMass".Translate(),
                ref Settings.mecXIncludeMass, "OmniCrafter_MecXIncludeMassDesc".Translate());
            listing.CheckboxLabeled("OmniCrafter_MecXIncludeHitPoints".Translate(),
                ref Settings.mecXIncludeHitPoints, "OmniCrafter_MecXIncludeHitPointsDesc".Translate());
            listing.Gap(4f);

            CoeffRow("OmniCrafter_MecEnergyA", ref Settings.mecEnergyA, -1000000f, 1000000f);
            CoeffRow("OmniCrafter_MecEnergyB", ref Settings.mecEnergyB, -100f,     100f);
            CoeffRow("OmniCrafter_MecEnergyC", ref Settings.mecEnergyC, -100f,     100f);
            CoeffRow("OmniCrafter_MecEnergyD", ref Settings.mecEnergyD, -100f,     100f);
            CoeffRow("OmniCrafter_MecEnergyE", ref Settings.mecEnergyE, -100f,     100f);
            CoeffRow("OmniCrafter_MecEnergyG", ref Settings.mecEnergyG, -1000f,    1000f);
            CoeffRow("OmniCrafter_MecEnergyN", ref Settings.mecEnergyN, -1000f,    1000f);

            // ── MEC formula graph (1:1 square) ────────────────────────────
            listing.Gap(4f);
            DrawFormulaGraph(listing.GetRect(graphH),
                Settings.mecEnergyA, Settings.mecEnergyB, Settings.mecEnergyC,
                Settings.mecEnergyD, Settings.mecEnergyE, Settings.mecEnergyG,
                Settings.mecEnergyN,
                _mecGraphXMin, _mecGraphXMax,
                _mecGraphYMin, _mecGraphYMax,
                _mecLogX, _mecLogY);

            RangeRow("OmniCrafter_GraphXMin", ref _mecGraphXMin, -10000f,  0f);
            RangeRow("OmniCrafter_GraphXMax", ref _mecGraphXMax,  1f,  10000f);
            RangeRow("OmniCrafter_GraphYMin", ref _mecGraphYMin, -1000000f, 0f);
            RangeRow("OmniCrafter_GraphYMax", ref _mecGraphYMax,  1f,  1000000f);

            listing.CheckboxLabeled("OmniCrafter_GraphLogX".Translate(), ref _mecLogX,
                "OmniCrafter_GraphLogXDesc".Translate());
            listing.CheckboxLabeled("OmniCrafter_GraphLogY".Translate(), ref _mecLogY,
                "OmniCrafter_GraphLogYDesc".Translate());

            listing.Gap();
            if (listing.ButtonText("OmniCrafter_MecEnergyReset".Translate()))
            {
                Settings.mecEnergyA = 0f; Settings.mecEnergyB = 1f;
                Settings.mecEnergyC = 0f; Settings.mecEnergyD = 0f;
                Settings.mecEnergyE = 0f; Settings.mecEnergyG = 0f;
                Settings.mecEnergyN = 0f;
                Settings.mecXIncludeMass = true; Settings.mecXIncludeHitPoints = true;
            }

            listing.End();
            Widgets.EndScrollView();
            Settings.Write();
        }
    }

    /// <summary>
    /// Harmony 补丁的真正安装点。
    ///
    /// 必须放在 [StaticConstructorOnStartup]（由 RimWorld 在 def 加载完成后经
    /// StaticConstructorOnStartupUtility.CallAll() 调用）里，而不是 Mod 构造函数里。
    ///
    /// 原因见 OmniCrafterMod 构造函数中的说明：在 def 加载之前调用 Patch() 时，MonoMod 会经
    /// MonoRuntime.Compile → MethodHandle.GetFunctionPointer() 提前运行"被 patch 方法所属
    /// 类型"的静态构造；若该类型在 cctor 里读取 DefDatabase（典型例子：RJW 的 rjw.xxx，
    /// 其 91 个字段全部由 DefDatabase&lt;T&gt;.GetNamed 初始化），字段会被永久钉成 null，
    /// 该 mod 随即全面失效。
    ///
    /// 本类只做补丁安装、不调用任何被 patch 的方法，因此与其它
    /// [StaticConstructorOnStartup] 类之间不存在执行顺序依赖。
    /// </summary>
    [StaticConstructorOnStartup]
    internal static class OmniCrafterHarmonyBootstrap
    {
        static OmniCrafterHarmonyBootstrap()
        {
            HarmonyLib.Harmony harmony = OmniCrafterMod.HarmonyInstance;
            if (harmony == null)
            {
                Log.Error("[OuterrealmStorage] Harmony 实例尚未创建，补丁安装已放弃。");
                return;
            }

            System.Type[] patchTypes = typeof(OmniCrafterMod).Assembly.GetTypes();

            // 核心保护先完整安装；可选第三方兼容失败不得截断选择、保存和所有权补丁。
            foreach (System.Type type in patchTypes)
                if (System.Attribute.IsDefined(type, typeof(HarmonyLib.HarmonyPatch), false)
                    && !IsOptionalCompatPatch(type)
                    && !IsPerformanceDiagnosticsPatch(type))
                    harmony.CreateClassProcessor(type).Patch();
            Log.Message("[OuterrealmStorage] Core Harmony patches installed.");
            foreach (System.Type type in patchTypes)
            {
                if (!IsOptionalCompatPatch(type)
                    || !System.Attribute.IsDefined(type, typeof(HarmonyLib.HarmonyPatch), false)
                    || IsPerformanceDiagnosticsPatch(type)) continue;
                try { harmony.CreateClassProcessor(type).Patch(); }
                catch (System.Exception error)
                {
                    Log.Error("[OuterrealmStorage] Optional third-party compatibility failed: " + type.FullName + "\n" + error);
                }
            }

            // 补丁安装完成后清一次 MaxHitPoints 的 stat 缓存：
            // 若其它 [StaticConstructorOnStartup] 在本引导之前算过 MaxHitPoints，
            // 旧值可能还留在 StatWorker 的 temporaryStatCache / immutableStatCache 里，
            // 导致 Patch_OmniPhantomWall2_MaxHitPoints 的 1e9 被旧缓存遮蔽。
            // 用 TryClearCache 而不是 DeleteStatCache：前者只清空字典、保留缓存实例，
            // 后者会把字典置 null 并让该 stat 之后完全失去缓存。
            // 用全限定名，避免为这一行给本文件增加 using RimWorld。
            try
            {
                RimWorld.StatDefOf.MaxHitPoints.Worker.TryClearCache();
            }
            catch (System.Exception error)
            {
                Log.Warning("[OuterrealmStorage] Failed to clear MaxHitPoints stat cache: " + error);
            }
            // 缓存幻影墙 ThingDef：ThingDef.AffectsRegions 是全游戏所有 Thing 的
            // SpawnSetup/DeSpawn 都会查询的热路径，启动后走 O(1) 的 HashSet 查找。
            try
            {
                ThingDef_AffectsRegions_Patch.BuildDefCache();
            }
            catch (System.Exception error)
            {
                Log.Warning("[OuterrealmStorage] Failed to build phantom wall def cache: " + error);
            }

            // 本 mod 的所有建筑都不允许出现原版机械故障（BrokenDown）。
            // Def 里已逐个移除 CompProperties_Breakdownable，这里再按本 mod 的
            // ModContentPack 兜底剥离一次，防止以后新增 Def 漏删，导致建筑随机故障并
            // 让工作站等设施因 Operational=false 静默停工。
            try
            {
                StripBreakdownableFromOwnDefs();
            }
            catch (System.Exception error)
            {
                Log.Warning("[OuterrealmStorage] Failed to strip Breakdownable comps: " + error);
            }
        }

        /// <summary>
        /// 从本 mod 的所有 ThingDef 中移除原版机械故障组件（CompProperties_Breakdownable）。
        /// 只在启动时执行一次，直接改写本 mod 自己 def 的 comps 列表：
        /// · 不改动原版或其它 mod 的 def，兼容第三方；
        /// · CompBreakdownable 不存在时 Thing.IsBrokenDown() 恒为 false，
        ///   旧存档中已故障的实例重新载入后会自动恢复，不会卡死；
        /// · 新生成的 Thing 也不会再挂载该组件。
        /// </summary>
        private static void StripBreakdownableFromOwnDefs()
        {
            Verse.ModContentPack pack = OmniCrafterMod.Instance?.Content;
            if (pack == null)
            {
                Log.Warning("[OuterrealmStorage] Mod content pack unavailable, skip stripping Breakdownable comps.");
                return;
            }

            int strippedDefCount = 0;
            System.Collections.Generic.List<Verse.ThingDef> defs =
                Verse.DefDatabase<Verse.ThingDef>.AllDefsListForReading;
            for (int i = 0; i < defs.Count; i++)
            {
                Verse.ThingDef def = defs[i];
                // 只处理本 mod 自己的 def，绝不碰原版与其它 mod
                if (def == null || def.modContentPack != pack || def.comps == null) continue;

                System.Collections.Generic.List<Verse.CompProperties> comps = def.comps;
                bool stripped = false;
                // 倒序遍历边查边删，避免额外分配
                for (int j = comps.Count - 1; j >= 0; j--)
                {
                    if (comps[j] is RimWorld.CompProperties_Breakdownable)
                    {
                        comps.RemoveAt(j);
                        stripped = true;
                    }
                }

                if (!stripped) continue;
                strippedDefCount++;
                Log.Message("[OuterrealmStorage] Removed Breakdownable comp from def: " + def.defName);
            }

            if (strippedDefCount > 0)
                Log.Message("[OuterrealmStorage] Stripped Breakdownable comps from " + strippedDefCount + " def(s).");
        }

        /// <summary>
        /// 性能诊断补丁总开关（PhantomWallPerfDiag.cs）。
        /// 定位完成后置 false：这些补丁完全不安装，避免 [PhantomWallPerf] 日志
        /// 与探针开销；需要复测时改回 true 并重新编译即可。
        /// </summary>
        private const bool EnablePerformanceDiagnostics = false;

        /// <summary>
        /// 判断是否为 PhantomWallPerfDiag.cs 中的性能诊断补丁。
        /// 该文件的补丁类名统一含 PerfDiag 或 PhantomWallPerf，可整体开关。
        /// </summary>
        private static bool IsPerformanceDiagnosticsPatch(System.Type type)
        {
            if (EnablePerformanceDiagnostics)
                return false;

            string name = type.Name;
            return name.IndexOf("PerfDiag", System.StringComparison.Ordinal) >= 0
                || name.IndexOf("PhantomWallPerf", System.StringComparison.Ordinal) >= 0;
        }

        /// <summary>
        /// 可选第三方兼容补丁的命名分组：安装失败只记日志，不得影响核心补丁。
        /// `Patch_VEF_` 为 Vanilla Expanded Framework 兼容，`Patch_Optional_` 为其它第三方可选兼容。
        /// </summary>
        private static bool IsOptionalCompatPatch(System.Type type)
        {
            string name = type.Name;
            return name.StartsWith("Patch_VEF_", System.StringComparison.Ordinal)
                || name.StartsWith("Patch_Optional_", System.StringComparison.Ordinal);
        }
    }

}
