using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace FullyAutomaticOmniCrafter
{
    /// <summary>
    /// 工作诊断面板：列出当前地图上所有“原版 WorkGiver 认为可做”的工作，不管工作代理的
    /// 工作范围、筛选或可达性是否允许。点击任意行会把镜头跳到目标格，并用原版箭头持续标注该格；
    /// 覆盖层开关控制地图上逐格的高亮。
    ///
    /// 扫描由 OmniWorkDiagnostics 在 tick 阶段分帧推进，本窗口只负责展示与交互。
    /// </summary>
    public sealed class Window_OmniWorkDiagnostics : Window
    {
        private const float MinWidth = 460f;
        private const float MinHeight = 300f;
        private const float DefaultWidth = 820f;
        private const float DefaultHeight = 500f;
        private const float RowHeight = 26f;

        private readonly Building_OmniWorkstation station;
        private readonly OmniWorkDiagnostics diagnostics;

        private Vector2 scrollPosition;
        private Rect lastSavedRect;
        private bool rectDirty;

        public override Vector2 InitialSize
        {
            get
            {
                OmniCrafterSettings settings = OmniCrafterMod.Settings;
                float width = settings != null && settings.omniWorkDiagnosticsWidth > 0f
                    ? settings.omniWorkDiagnosticsWidth
                    : DefaultWidth;
                float height = settings != null && settings.omniWorkDiagnosticsHeight > 0f
                    ? settings.omniWorkDiagnosticsHeight
                    : DefaultHeight;
                return new Vector2(width, height);
            }
        }

        public Window_OmniWorkDiagnostics(Building_OmniWorkstation station)
        {
            this.station = station;

            layer = WindowLayer.GameUI;
            forcePause = false;
            absorbInputAroundWindow = false;
            closeOnAccept = false;
            closeOnCancel = true;
            closeOnClickedOutside = false;
            preventCameraMotion = false;
            doCloseButton = true;
            doCloseX = true;
            draggable = true;
            resizeable = true;
            onlyOneOfTypeAllowed = true;

            MapComponent_OmniWorkstation component = station != null && station.Map != null
                ? station.Map.GetComponent<MapComponent_OmniWorkstation>()
                : null;
            diagnostics = component != null ? component.GetOrCreateDiagnostics(station) : null;
            if (diagnostics != null)
            {
                diagnostics.OverlayEnabled = true;
                OmniCrafterSettings settings = OmniCrafterMod.Settings;
                int interval = settings != null ? settings.omniWorkDiagnosticsScanInterval : 600;
                if (System.Array.IndexOf(OmniWorkDiagnostics.RescanIntervalOptions, interval) < 0)
                    interval = 600;
                diagnostics.SetRescanInterval(interval);
                diagnostics.BeginScan();
            }
        }

        protected override void SetInitialSizeAndPosition()
        {
            OmniCrafterSettings settings = OmniCrafterMod.Settings;
            float width = settings != null && settings.omniWorkDiagnosticsWidth > 0f
                ? settings.omniWorkDiagnosticsWidth
                : DefaultWidth;
            float height = settings != null && settings.omniWorkDiagnosticsHeight > 0f
                ? settings.omniWorkDiagnosticsHeight
                : DefaultHeight;
            float x = settings != null && settings.omniWorkDiagnosticsX >= 0f
                ? settings.omniWorkDiagnosticsX
                : (UI.screenWidth - width) * 0.5f;
            float y = settings != null && settings.omniWorkDiagnosticsY >= 0f
                ? settings.omniWorkDiagnosticsY
                : UI.screenHeight * 0.18f;

            windowRect = ClampRect(new Rect(x, y, width, height));
            lastSavedRect = windowRect;
        }

        public override void WindowOnGUI()
        {
            base.WindowOnGUI();

            Rect clamped = ClampRect(windowRect);
            if (clamped != windowRect)
                windowRect = clamped;

            if (windowRect != lastSavedRect)
                rectDirty = true;

            if (rectDirty && !Input.GetMouseButton(0))
                PersistRect();
        }

        public override void PostClose()
        {
            if (rectDirty)
                PersistRect();
            diagnostics?.Stop();
            base.PostClose();
        }

        public override void DoWindowContents(Rect inRect)
        {
            if (diagnostics == null)
            {
                Widgets.Label(inRect, "OmniWorkstation_DiagnosticsNoStation".Translate());
                return;
            }

            Text.Font = GameFont.Small;

            float y = 0f;
            Widgets.Label(new Rect(0f, y, inRect.width, 24f),
                "OmniWorkstation_DiagnosticsTitle".Translate());
            y += 30f;

            // 工具栏：刷新、覆盖层开关、状态摘要。
            Rect refreshRect = new Rect(0f, y, 96f, 26f);
            if (Widgets.ButtonText(refreshRect, "OmniWorkstation_DiagnosticsRefresh".Translate()))
                diagnostics.BeginScan();

            Rect overlayRect = new Rect(102f, y, 130f, 26f);
            string overlayLabel = "OmniWorkstation_DiagnosticsOverlay".Translate(
                diagnostics.OverlayEnabled
                    ? "OmniWorkstation_DiagnosticsOverlayOn".Translate()
                    : "OmniWorkstation_DiagnosticsOverlayOff".Translate());
            if (Widgets.ButtonText(overlayRect, overlayLabel))
                diagnostics.OverlayEnabled = !diagnostics.OverlayEnabled;

            List<OmniWorkDiagnosticsRow> rows = diagnostics.Rows;
            string status;
            if (diagnostics.Scanning)
            {
                status = "OmniWorkstation_DiagnosticsScanning".Translate(rows.Count);
            }
            else if (!diagnostics.Ready)
            {
                status = "OmniWorkstation_DiagnosticsScanning".Translate(0);
            }
            else
            {
                int seconds = Mathf.CeilToInt(diagnostics.RemainingTicks / 60f);
                status = "OmniWorkstation_DiagnosticsSummary".Translate(
                    rows.Count, diagnostics.LastScanMilliseconds, seconds);
            }
            Widgets.Label(new Rect(230f, y + 3f, inRect.width - 230f, 24f), status);

            y += 32f;

            // 第二行：自动重扫间隔切换（1s / 3s / 5s / 10s）。
            Widgets.Label(new Rect(0f, y, 96f, 26f), "OmniWorkstation_DiagnosticsInterval".Translate());
            float intervalX = 100f;
            int[] intervalOptions = OmniWorkDiagnostics.RescanIntervalOptions;
            for (int i = 0; i < intervalOptions.Length; i++)
            {
                int ticks = intervalOptions[i];
                Rect intervalRect = new Rect(intervalX, y, 52f, 26f);
                if (diagnostics.RescanIntervalTicks == ticks)
                    Widgets.DrawHighlightSelected(intervalRect);
                string intervalLabel = "OmniWorkstation_DiagnosticsSeconds".Translate(ticks / 60);
                if (Widgets.ButtonText(intervalRect, intervalLabel))
                    SelectInterval(ticks);
                intervalX += 56f;
            }

            y += 32f;

            if (rows.Count == 0)
            {
                Widgets.Label(new Rect(0f, y, inRect.width, 24f),
                    diagnostics.Scanning
                        ? "OmniWorkstation_DiagnosticsScanning".Translate(0)
                        : "OmniWorkstation_DiagnosticsNoWork".Translate());
                if (diagnostics.RowsTruncated)
                {
                    Widgets.Label(new Rect(0f, y + 26f, inRect.width, 24f),
                        "OmniWorkstation_DiagnosticsTruncated".Translate());
                }
                return;
            }

            Rect outRect = new Rect(0f, y, inRect.width, inRect.height - y);
            Rect viewRect = new Rect(0f, 0f, outRect.width - 16f, rows.Count * RowHeight);
            Widgets.BeginScrollView(outRect, ref scrollPosition, viewRect);

            float viewTop = scrollPosition.y - RowHeight * 2f;
            float viewBottom = scrollPosition.y + outRect.height + RowHeight * 2f;

            for (int i = 0; i < rows.Count; i++)
            {
                float rowY = i * RowHeight;
                if (rowY < viewTop) continue;
                if (rowY > viewBottom) break;

                OmniWorkDiagnosticsRow row = rows[i];
                Rect rowRect = new Rect(0f, rowY, viewRect.width, RowHeight);
                if ((i & 1) == 1) Widgets.DrawLightHighlight(rowRect);
                if (row.Cell == diagnostics.SelectedCell) Widgets.DrawHighlightSelected(rowRect);

                Widgets.LabelEllipses(rowRect.ContractedBy(2f, 0f),
                    row.DisplayLabel ?? "…");

                if (Widgets.ButtonInvisible(rowRect))
                    diagnostics.SelectRow(row);
            }

            Widgets.EndScrollView();

            if (diagnostics.RowsTruncated)
            {
                Widgets.Label(new Rect(0f, inRect.height - 22f, inRect.width, 22f),
                    "OmniWorkstation_DiagnosticsTruncated".Translate());
            }
        }

        private void PersistRect()
        {
            OmniCrafterSettings settings = OmniCrafterMod.Settings;
            if (settings == null) return;

            Rect clamped = ClampRect(windowRect);
            windowRect = clamped;
            settings.omniWorkDiagnosticsX = clamped.x;
            settings.omniWorkDiagnosticsY = clamped.y;
            settings.omniWorkDiagnosticsWidth = clamped.width;
            settings.omniWorkDiagnosticsHeight = clamped.height;
            lastSavedRect = clamped;
            rectDirty = false;

            if (OmniCrafterMod.Instance != null)
                OmniCrafterMod.Instance.WriteSettings();
        }

        /// <summary>切换重扫间隔并持久化，下次打开面板沿用。</summary>
        private void SelectInterval(int ticks)
        {
            if (diagnostics == null) return;
            diagnostics.SetRescanInterval(ticks);

            OmniCrafterSettings settings = OmniCrafterMod.Settings;
            if (settings == null) return;
            settings.omniWorkDiagnosticsScanInterval = ticks;
            if (OmniCrafterMod.Instance != null)
                OmniCrafterMod.Instance.WriteSettings();
        }

        private static Rect ClampRect(Rect rect)
        {
            rect.width = Mathf.Clamp(rect.width, MinWidth,
                Mathf.Max(MinWidth, UI.screenWidth - 4f));
            rect.height = Mathf.Clamp(rect.height, MinHeight,
                Mathf.Max(MinHeight, UI.screenHeight - 4f));
            rect.x = Mathf.Clamp(rect.x, 2f, Mathf.Max(2f, UI.screenWidth - rect.width - 2f));
            rect.y = Mathf.Clamp(rect.y, 2f, Mathf.Max(2f, UI.screenHeight - rect.height - 2f));
            return rect;
        }
    }
}
