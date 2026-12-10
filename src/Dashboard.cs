using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SpaceSignal
{
    internal sealed class Dashboard : Form
    {
        private enum FullscreenView { None, Heat, Surface }

        private const int HeaderHeight = 54;
        private const int BarButtonWidth = 32;
        private const int WideButtonWidth = 98;
        private const int FullscreenRevealHeight = 6;
        private const int StandardRefreshLimit = 60;
        private static readonly long PlaybackControlsInterval = Stopwatch.Frequency / StandardRefreshLimit;
        private const string PaletteHelp = "切换配色，或编辑色标的低值、中值和高值颜色。";
        private const string SettingsHelp = "设置平滑过渡、短脉冲留显、刷新上限、三维显示和回放热键。";
        private readonly PlaybackClock clock;
        private readonly Action<SamplePosition> presentSurfaceFrame;
        private readonly Timer refreshTimer;
        private readonly Timer timingTimer;
        private readonly Timer finalPulseTimer;
        private readonly Timer fullscreenHeaderTimer;
        private readonly HighRateWakeup highRateWakeup;
        private readonly RefreshCadence refreshCadence = new RefreshCadence(30);
        private readonly PlaybackTiming playbackTiming = new PlaybackTiming();
        private readonly PulsePlayback pulsePlayback = new PulsePlayback();
        private readonly HeatView heat = new HeatView();
        private readonly SurfaceView surface = new SurfaceView();
        private readonly FrameRateBadge heatFrameRate = new FrameRateBadge(dark: false);
        private readonly FrameRateBadge surfaceFrameRate = new FrameRateBadge(dark: true);
        private readonly WaveformView waveform = new WaveformView();
        private readonly RecordingStrip metadata = new RecordingStrip();
        private readonly ReplayStrip transport = new ReplayStrip();
        private readonly ActionButton openButton = new ActionButton("打开文件", Glyph.Folder);
        private readonly ActionButton customButton = new ActionButton("自定义模式", Glyph.None);
        private readonly ActionButton settingsButton = new ActionButton("设置…", Glyph.None);
        private readonly ActionButton playButton = new ActionButton("播放", Glyph.Play, true);
        private readonly ActionButton restartButton = new ActionButton("从头播放", Glyph.Restart);
        private readonly ComboBox speedField = new ComboBox
        {
            AccessibleName = "播放速度（倍）",
            DropDownStyle = ComboBoxStyle.DropDown,
            FlatStyle = FlatStyle.Flat,
            Font = Theme.Control,
            BackColor = Theme.Card,
            ForeColor = Theme.Text
        };
        private readonly ActionButton loopButton = new ActionButton("循环关", Glyph.Loop);
        private readonly ActionButton surfaceStyleButton = new ActionButton("多面体", Glyph.Chevron);
        private readonly ActionButton surfaceTopButton = new ActionButton("", Glyph.ViewTop);
        private readonly ActionButton surfaceFrontButton = new ActionButton("", Glyph.ViewFront);
        private readonly ActionButton surfaceSideButton = new ActionButton("", Glyph.ViewSide);
        private readonly ActionButton surfaceRotateButton = new ActionButton("", Glyph.RotateRight);
        private readonly ActionButton surfaceFitButton = new ActionButton("", Glyph.FitView);
        private readonly ActionButton resetViewButton = new ActionButton("", Glyph.ResetView);
        private readonly ActionButton heatRotateButton = new ActionButton("", Glyph.RotateRight);
        private readonly ActionButton heatFlipHorizontalButton = new ActionButton("", Glyph.FlipHorizontal);
        private readonly ActionButton heatFlipVerticalButton = new ActionButton("", Glyph.FlipVertical);
        private readonly ActionButton heatResetDirectionButton = new ActionButton("", Glyph.ResetView);
        private readonly ActionButton heatFullscreenButton = new ActionButton("全屏", Glyph.Expand);
        private readonly ActionButton surfaceFullscreenButton = new ActionButton("", Glyph.Expand);
        private readonly ActionButton[] surfaceCameraButtons;
        private readonly ActionButton topBarButton = new ActionButton("", Glyph.UpChevron);
        private readonly ActionButton bottomBarButton = new ActionButton("", Glyph.Chevron);
        private readonly ActionButton paletteButton = new ActionButton(ColorPreset.All[0].Name, Glyph.Chevron);
        private readonly ActionButton exampleButton = new ActionButton("内置样例", Glyph.Chevron);
        private readonly ActionButton peakButton = new ActionButton("", Glyph.Peak);
        private readonly ActionButton rangeButton = new ActionButton("自动量程", Glyph.Chevron);
        private readonly ActionButton waveformBaselineButton = new ActionButton("基线", Glyph.Chevron);
        private readonly ComboBox channelSelector = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            Font = Theme.Control,
            BackColor = Theme.Card,
            ForeColor = Theme.Text,
            DropDownWidth = 154,
            MaxDropDownItems = 12,
            AccessibleName = "波形通道"
        };
        private readonly ContextMenuStrip voltageRanges = new ContextMenuStrip();
        private readonly ContextMenuStrip waveformBaselines = new ContextMenuStrip();
        private readonly ContextMenuStrip palettes = new ContextMenuStrip();
        private readonly ContextMenuStrip surfaceStyles = new ContextMenuStrip();
        private readonly ContextMenuStrip examples = new ContextMenuStrip();
        private readonly ToolTip tips = new ToolTip();
        private readonly string[] paletteNames = new string[3];
        private readonly ColorPreset[] customPalettes = new ColorPreset[3];
        private VisualizationSettings settings;
        private Recording automaticRecording;
        private ChannelInput[,] customInputs;
        private ChannelInput customBaseline;
        private string customConfigurationName;
        private VoltageScale manualScale;
        private SurfaceStyle selectedSurfaceStyle = SurfaceStyle.Faceted;
        private int activeRefreshLimit;
        private long lastPlaybackControlsRefresh;
        private int selectedChannel;
        private SamplePosition lastSpatialPosition;
        private bool topBarCollapsed;
        private bool bottomBarCollapsed;
        private FullscreenView fullscreenView;
        private bool fullscreenHeaderVisible;
        private Rectangle windowedBounds;
        private FormWindowState windowedState;
        private FormBorderStyle windowedBorderStyle;
        private Size windowedMinimumSize;
        private Control windowedFocus;
        private bool resumeAfterScrub;
        private bool importing;
        private bool preferencesReady;
        private bool movingOrSizing;
        private bool changingPresentation;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        public Dashboard(Recording example)
        {
            surfaceCameraButtons = new[] { surfaceTopButton, surfaceFrontButton, surfaceSideButton,
                surfaceRotateButton, surfaceFitButton, resetViewButton, surfaceFullscreenButton };
            clock = new PlaybackClock(example);
            presentSurfaceFrame = PresentSurfaceFrame;
            highRateWakeup = new HighRateWakeup(this, RefreshHighRatePlayback);
            refreshTimer = new Timer { Interval = 10 };
            refreshTimer.Tick += (sender, args) => RefreshPlayback();
            timingTimer = new Timer { Interval = PlaybackTiming.ReadoutMilliseconds };
            timingTimer.Tick += (sender, args) => UpdateFrameTiming(Stopwatch.GetTimestamp());
            finalPulseTimer = new Timer { Interval = 1000 / StandardRefreshLimit };
            finalPulseTimer.Tick += (sender, args) => RefreshFinalPulse();
            fullscreenHeaderTimer = new Timer { Interval = 30 };
            fullscreenHeaderTimer.Tick += (sender, args) => UpdateFullscreenHeader();

            SuspendLayout();
            Text = "空间信号可视化";
            Icon = Icon.ExtractAssociatedIcon(typeof(Dashboard).Assembly.Location);
            BackColor = Theme.Background;
            Font = Theme.Caption;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            Rectangle available = Screen.PrimaryScreen.WorkingArea;
            ClientSize = new Size(Math.Min(1680, available.Width - 38), Math.Min(944, available.Height - 62));
            MinimumSize = new Size(880, 669);
            DoubleBuffered = true;
            ResizeRedraw = true;

            peakButton.AccessibleName = "定位峰值";
            paletteButton.TabIndex = 0;
            exampleButton.TabIndex = 1;
            customButton.TabIndex = 2;
            openButton.TabIndex = 3;
            settingsButton.TabIndex = 4;
            topBarButton.TabIndex = 5;
            heat.TabIndex = 6;
            surface.TabIndex = 7;
            waveform.TabIndex = 8;
            transport.TabIndex = 9;
            bottomBarButton.TabIndex = 10;
            playButton.TabIndex = 0;
            restartButton.TabIndex = 1;
            speedField.TabIndex = 2;
            loopButton.TabIndex = 3;
            surfaceStyleButton.TabIndex = 0;
            for (int index = 0; index < surfaceCameraButtons.Length; index++)
                surfaceCameraButtons[index].TabIndex = index + 1;
            heatRotateButton.TabIndex = 0;
            heatFlipHorizontalButton.TabIndex = 1;
            heatFlipVerticalButton.TabIndex = 2;
            heatResetDirectionButton.TabIndex = 3;
            heatFullscreenButton.TabIndex = 4;
            channelSelector.TabIndex = 0;
            waveformBaselineButton.TabIndex = 1;
            rangeButton.TabIndex = 2;
            peakButton.TabIndex = 3;

            heat.Controls.AddRange(new Control[] { heatRotateButton, heatFlipHorizontalButton, heatFlipVerticalButton,
                heatResetDirectionButton, heatFullscreenButton, heatFrameRate });
            surface.Controls.AddRange(new Control[] { surfaceStyleButton, surfaceFrameRate });
            surface.Controls.AddRange(surfaceCameraButtons);
            waveform.Controls.AddRange(new Control[] { channelSelector, waveformBaselineButton, rangeButton, peakButton });
            transport.Controls.AddRange(new Control[] { playButton, restartButton, speedField, loopButton });
            Controls.AddRange(new Control[] { topBarButton, bottomBarButton, settingsButton, openButton,
                customButton, exampleButton, paletteButton, transport, waveform, surface, metadata, heat });

            openButton.Click += OpenFile;
            customButton.Click += (sender, args) => OpenCustomGrid();
            settingsButton.Click += (sender, args) => OpenSettings();
            playButton.Click += (sender, args) => TogglePlay();
            restartButton.Click += (sender, args) =>
            {
                clock.SeekFrame(0);
                clock.Play();
                UpdateViews();
            };
            loopButton.Click += (sender, args) =>
            {
                SetLoop(!clock.Loop);
                SavePreferences();
            };
            BindSurfaceCamera(surfaceTopButton, "顶部俯视", () => surface.SetViewAngles(0, 90));
            BindSurfaceCamera(surfaceFrontButton, "正面主视", () => surface.SetViewAngles(0, 0));
            BindSurfaceCamera(surfaceSideButton, "右侧视图", () => surface.SetViewAngles(90, 0));
            BindSurfaceCamera(surfaceRotateButton, "绕 V 轴顺时针旋转 90°", surface.RotateClockwise);
            BindSurfaceCamera(surfaceFitButton, "居中放大至绘图区约 90%", () => surface.FitView(surfaceFrameRate.Top));
            BindSurfaceCamera(resetViewButton, "复位视角", surface.ResetView);
            heatFullscreenButton.Click += (sender, args) => ToggleFullscreen(FullscreenView.Heat);
            surfaceFullscreenButton.Click += (sender, args) => ToggleFullscreen(FullscreenView.Surface);
            topBarButton.Click += (sender, args) => SetBarCollapsed(top: true, collapsed: !topBarCollapsed);
            bottomBarButton.Click += (sender, args) => SetBarCollapsed(top: false, collapsed: !bottomBarCollapsed);
            peakButton.Click += (sender, args) =>
            {
                clock.Pause();
                clock.SeekFrame(waveform.PeakFrame(clock.Recording, selectedChannel));
                UpdateViews();
            };

            heat.ChannelSelected += SelectChannel;
            heat.FrameDrawn += () => TrackDrawnFrame(fromHeat: true);
            surface.FrameDrawn += () => TrackDrawnFrame(fromHeat: false);
            channelSelector.SelectedIndexChanged += (sender, args) =>
            {
                if (channelSelector.SelectedIndex >= 0)
                    SelectChannel(channelSelector.SelectedIndex);
            };
            waveform.ScrubStarted += () =>
            {
                resumeAfterScrub = clock.IsPlaying;
                clock.Pause();
                UpdateViews();
            };
            waveform.TimeSelected += offset =>
            {
                clock.SeekOffset(offset);
                UpdateViews();
            };
            waveform.ScrubEnded += () =>
            {
                if (resumeAfterScrub && !clock.AtEnd)
                    clock.Play();
                resumeAfterScrub = false;
                UpdateViews();
            };
            waveform.RangeSelectionChanged += armed => UpdateRangeButton();
            waveform.RangeSelected += (lower, upper) => SetSignalRange(new VoltageScale(lower, upper));

            DashboardPreferences preferred = DashboardPreferences.Load(Application.StartupPath);
            SetSpeed(preferred.Speed);
            SetLoop(preferred.Loop);
            manualScale = preferred.Range;
            selectedSurfaceStyle = preferred.Style;
            topBarCollapsed = preferred.TopBarCollapsed;
            bottomBarCollapsed = preferred.BottomBarCollapsed;
            ConfigureSpeedField();
            ConfigureRangeMenu();
            ConfigureWaveformBaselineMenu();
            ConfigurePaletteMenu(preferred);
            BindHeatDirection(heatRotateButton, "顺时针旋转 90°", direction => direction.Rotate(1));
            BindHeatDirection(heatFlipHorizontalButton, "水平翻转", direction => direction.FlipHorizontal());
            BindHeatDirection(heatFlipVerticalButton, "纵向翻转", direction => direction.FlipVertical());
            BindHeatDirection(heatResetDirectionButton, "重置方向", direction => default(HeatOrientation));
            ApplyHeatOrientation(preferred.HeatOrientation);
            ConfigureSurfaceStyleMenu();
            ConfigureExampleMenu();
            tips.SetToolTip(openButton, "按表头坐标自动排布通道，或打开两列单通道文件。");
            tips.SetToolTip(paletteButton, PaletteHelp);
            tips.SetToolTip(peakButton, "跳到所选通道绝对值最大的采样点，保留电压的正负号。");
            tips.SetToolTip(waveform, "点击或拖动波形定位。开启平滑过渡后，单击吸附到原始样点。按住 Shift 拖框选量程。");
            tips.SetToolTip(channelSelector, "选择要查看波形与峰值的通道。");
            tips.SetToolTip(surfaceStyleButton, "切换三维绘制样式。");
            tips.SetToolTip(settingsButton, SettingsHelp);
            ApplySettings(VisualizationSettingsStore.Load(Application.StartupPath));

            ApplyRecording(example);
            ApplyPresentationLayout();
            preferencesReady = true;
            ResumeLayout(true);
            ActiveControl = bottomBarCollapsed ? (Control)surface : waveform;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dark = 0;
            if (DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)) != 0)
                DwmSetWindowAttribute(Handle, 19, ref dark, sizeof(int));
        }

        protected override void WndProc(ref Message m)
        {
            bool movedOrResized = WindowRepaint.GeometryChanged(ref m);
            base.WndProc(ref m);
            if (movedOrResized && Visible && WindowState != FormWindowState.Minimized)
                Invalidate(true);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateRefreshSchedule();
        }

        protected override void OnResizeBegin(EventArgs e)
        {
            base.OnResizeBegin(e);
            movingOrSizing = true;
            UpdateRefreshSchedule();
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            WindowRepaint.RefreshTree(this);
            movingOrSizing = false;
            UpdateRefreshSchedule();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (metadata == null)
                return;
            if (fullscreenView != FullscreenView.None)
            {
                Control chart = fullscreenView == FullscreenView.Heat ? (Control)heat : surface;
                chart.Bounds = ClientRectangle;
                LayoutChartControls();
                return;
            }

            int margin = ClientSize.Width > 1060 ? 24 : 14;
            int width = ClientSize.Width - 2 * margin;
            int height = ClientSize.Height;
            int gap = 10;
            int right = margin + width;
            topBarButton.SetBounds(right - BarButtonWidth, 11, BarButtonWidth, BarButtonWidth);
            settingsButton.SetBounds(topBarButton.Left - 84, 10, 74, 34);
            openButton.SetBounds(settingsButton.Left - 112, 10, 102, 34);
            customButton.SetBounds(openButton.Left - 121, 10, 111, 34);
            exampleButton.SetBounds(customButton.Left - 102, 10, 92, 34);
            paletteButton.SetBounds(exampleButton.Left - 163, 10, 153, 34);
            metadata.SetBounds(margin, HeaderHeight + 10, width, 50);

            int waveHeight = Math.Max(112, Math.Min(150, height / 7 + 15));
            int bottomY = height - 56;
            int waveY = bottomY - gap - waveHeight;
            int plotY = (topBarCollapsed ? HeaderHeight : metadata.Bottom) + gap;
            int plotBottom = (bottomBarCollapsed ? bottomY : waveY) - gap;
            int plotHeight = Math.Max(0, plotBottom - plotY);
            int heatWidth = Math.Max(318, (int)((width - gap) * 0.37));
            heat.SetBounds(margin, plotY, heatWidth, plotHeight);
            int surfaceX = heat.Right + gap;
            surface.SetBounds(surfaceX, plotY, right - surfaceX, plotHeight);
            LayoutChartControls();

            waveform.SetBounds(margin, waveY, width, waveHeight);
            LayoutWaveformControls();

            transport.SetBounds(margin, bottomY, width - BarButtonWidth - gap, 44);
            playButton.SetBounds(7, 6, 80, 32);
            restartButton.SetBounds(playButton.Right + 6, 6, 96, 32);
            loopButton.SetBounds(transport.Width - 88, 6, 81, 32);
            speedField.SetBounds(loopButton.Left - 78, (transport.Height - speedField.PreferredHeight) / 2,
                72, speedField.PreferredHeight);
            bottomBarButton.SetBounds(right - BarButtonWidth, bottomY + 6, BarButtonWidth, BarButtonWidth);
        }

        private void LayoutWaveformControls()
        {
            const int baselineWidth = 68;
            channelSelector.SetBounds(94, (42 - channelSelector.PreferredHeight) / 2, 133, channelSelector.PreferredHeight);
            Size peakText = TextRenderer.MeasureText(peakButton.Text, Theme.Control, Size.Empty, TextFormatFlags.NoPadding);
            int peakWidth = Math.Min(315, Math.Max(195, peakText.Width + 42));
            if (clock.Recording.HasBaseline)
                peakWidth = Math.Min(peakWidth, Math.Max(120, waveform.Width - 369 - baselineWidth - 8 - 113 - 12));
            peakButton.SetBounds(waveform.Width - peakWidth - 12, 7, peakWidth, 28);
            rangeButton.SetBounds(peakButton.Left - 113, 7, 105, 28);
            waveformBaselineButton.SetBounds(rangeButton.Left - baselineWidth - 8, 7, baselineWidth, 28);
        }

        private void LayoutChartControls()
        {
            const int directionWidth = 24;
            const int directionStep = directionWidth + 3;
            bool heatOnly = fullscreenView == FullscreenView.Heat;
            bool compactFullscreenButton = !heatOnly && heat.Width < 376;
            int heatFullscreenWidth = heatOnly ? WideButtonWidth : compactFullscreenButton ? 28 : 64;
            heatFullscreenButton.Text = heatOnly ? "退出全屏" : compactFullscreenButton ? "" : "全屏";
            heatFullscreenButton.SetBounds(heat.Width - 12 - heatFullscreenWidth, 8, heatFullscreenWidth, 28);
            int directionLeft = heatFullscreenButton.Left - 6 - directionWidth - 3 * directionStep;
            heatRotateButton.SetBounds(directionLeft, 8, directionWidth, 28);
            heatFlipHorizontalButton.SetBounds(directionLeft + directionStep, 8, directionWidth, 28);
            heatFlipVerticalButton.SetBounds(directionLeft + 2 * directionStep, 8, directionWidth, 28);
            heatResetDirectionButton.SetBounds(directionLeft + 3 * directionStep, 8, directionWidth, 28);
            heat.SetHeaderButtonInset(heat.Width - directionLeft + 6);
            int cameraRight = surface.Width - 12;
            for (int index = surfaceCameraButtons.Length - 1; index >= 0; index--)
            {
                surfaceCameraButtons[index].SetBounds(cameraRight - directionWidth, 8, directionWidth, 28);
                cameraRight -= directionStep;
            }
            surfaceStyleButton.SetBounds(cameraRight - 115, 8, 112, 28);
            int heatBadgeHeight = heatFrameRate.DisplayHeight;
            int surfaceBadgeHeight = surfaceFrameRate.DisplayHeight;
            heatFrameRate.SetBounds(14, Math.Max(0, heat.Height - 10 - heatBadgeHeight),
                FrameRateBadge.BadgeWidth, heatBadgeHeight);
            surfaceFrameRate.SetBounds(13, Math.Max(0, surface.Height - 12 - surfaceBadgeHeight),
                FrameRateBadge.BadgeWidth, surfaceBadgeHeight);
            heat.SetBottomInset(heatOnly ? heatBadgeHeight + 4 : 0);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (fullscreenView != FullscreenView.None)
                return;

            Graphics g = e.Graphics;
            Theme.Prepare(g);
            int left = metadata.Left;
            int captionX = left + 198;
            int paletteLabelX = paletteButton.Left - 75;
            bool showPaletteLabel = paletteLabelX >= captionX;
            int captionWidth = Math.Min(140, (showPaletteLabel ? paletteLabelX : paletteButton.Left) - captionX - 12);
            using (var header = new SolidBrush(Theme.Card))
            using (var separator = new Pen(Theme.Line))
            {
                g.FillRectangle(header, 0, 0, ClientSize.Width, HeaderHeight);
                g.DrawLine(separator, 0, HeaderHeight - 1, ClientSize.Width, HeaderHeight - 1);
                if (captionWidth >= 93)
                    g.DrawLine(separator, left + 185, 18, left + 185, 36);
            }

            Theme.Box(g, new Rectangle(left, 13, 28, 28), 4, Theme.Selected, Theme.Hex(0xD8BFB1));
            using (var bright = new SolidBrush(Theme.Accent))
            using (var dim = new SolidBrush(Theme.Hex(0xB47764)))
            {
                g.FillRectangle(dim, left + 6, 19, 6, 6);
                g.FillRectangle(bright, left + 15, 19, 6, 6);
                g.FillRectangle(bright, left + 6, 28, 6, 6);
                g.FillRectangle(dim, left + 15, 28, 6, 6);
            }
            Theme.Label(g, "空间信号可视化", Theme.Title, Theme.Text, new Rectangle(left + 38, 0, 143, HeaderHeight));
            if (captionWidth >= 93)
            {
                string caption = clock.Recording.IsCustom ? "自定义电压回放" :
                    clock.Recording.Channels.Length > 1 ? "多通道电压回放" : "单通道电压回放";
                Theme.Label(g, caption, Theme.Caption, Theme.Muted, new Rectangle(captionX, 0, captionWidth, HeaderHeight));
            }
            if (showPaletteLabel)
                Theme.Label(g, "可视化配色", Theme.Caption, Theme.Muted,
                    new Rectangle(paletteLabelX, 0, 65, HeaderHeight), TextFormatFlags.Right);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (channelSelector.DroppedDown)
                return base.ProcessCmdKey(ref msg, keyData);
            if (speedField.ContainsFocus)
            {
                if (speedField.DroppedDown)
                    return base.ProcessCmdKey(ref msg, keyData);
                if (keyData == Keys.Enter || keyData == Keys.Escape)
                {
                    if (keyData == Keys.Escape)
                    {
                        speedField.Text = FormatSpeed(clock.Speed);
                        playButton.Focus();
                    }
                    else if (CommitSpeed(speedField.Text))
                        playButton.Focus();
                    else
                        speedField.SelectAll();
                    return true;
                }
                return base.ProcessCmdKey(ref msg, keyData);
            }
            if (keyData == Keys.Escape && waveform.RangeSelectionArmed)
            {
                waveform.SetRangeSelection(false);
                return true;
            }
            if (keyData == Keys.Escape && fullscreenView != FullscreenView.None)
            {
                SetFullscreen(FullscreenView.None);
                return true;
            }
            ShortcutAction action;
            if (!importing && settings != null && settings.TryGetAction(keyData, out action))
            {
                bool repeated = (msg.LParam.ToInt64() & (1L << 30)) != 0;
                HandleShortcut(action, repeated);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void HandleShortcut(ShortcutAction action, bool repeated)
        {
            switch (action)
            {
                case ShortcutAction.SeekBack: StepTime(-0.1); return;
                case ShortcutAction.SeekForward: StepTime(0.1); return;
                case ShortcutAction.SeekBackLarge: StepTime(-1); return;
                case ShortcutAction.SeekForwardLarge: StepTime(1); return;
            }
            if (repeated)
                return;

            switch (action)
            {
                case ShortcutAction.PlayPause:
                    TogglePlay();
                    break;
                case ShortcutAction.SeekStart:
                    clock.SeekFrame(0);
                    UpdateViews();
                    break;
                case ShortcutAction.SeekEnd:
                    clock.Pause();
                    clock.SeekFrame(clock.Recording.Count - 1);
                    UpdateViews();
                    break;
                case ShortcutAction.ResetCamera:
                    surface.ResetView();
                    break;
                case ShortcutAction.ToggleExpanded:
                    SetFullscreen(fullscreenView == FullscreenView.None
                        ? (heat.ContainsFocus ? FullscreenView.Heat : FullscreenView.Surface)
                        : FullscreenView.None);
                    break;
                case ShortcutAction.PickRange:
                    SetFullscreen(FullscreenView.None);
                    SetBarCollapsed(top: false, collapsed: false);
                    waveform.SetRangeSelection(!waveform.RangeSelectionArmed);
                    waveform.Focus();
                    break;
                case ShortcutAction.OpenFile:
                    OpenFile(this, EventArgs.Empty);
                    break;
            }
        }

        private void StepTime(double seconds)
        {
            if (clock.IsPlaying)
                clock.Advance();
            double offset = clock.Offset + seconds;
            if (offset >= clock.Recording.Duration)
                clock.Pause();
            clock.SeekOffset(offset);
            UpdateViews();
        }

        private void ConfigureSpeedField()
        {
            foreach (double rate in DashboardPreferences.Speeds)
                speedField.Items.Add(FormatSpeed(rate));
            speedField.SelectionChangeCommitted += (sender, args) => CommitSpeed((string)speedField.SelectedItem);
            speedField.Leave += (sender, args) => CommitSpeed(speedField.Text);
            tips.SetToolTip(speedField, "输入播放倍速后按 Enter，或从下拉列表选择常用速度。");
        }

        private bool CommitSpeed(string text)
        {
            if (Disposing || IsDisposed)
                return false;
            double value;
            if (!DashboardPreferences.TryReadSpeed(text, CultureInfo.CurrentCulture, out value) &&
                !DashboardPreferences.TryReadSpeed(text, CultureInfo.InvariantCulture, out value))
            {
                speedField.Text = FormatSpeed(clock.Speed);
                if (speedField.Visible)
                    tips.Show("请输入大于 0 的播放倍速。", speedField, 2400);
                return false;
            }
            if (value == clock.Speed)
            {
                speedField.Text = FormatSpeed(value);
                return true;
            }

            SetSpeed(value);
            SavePreferences();
            UpdateViews();
            return true;
        }

        private void SetSpeed(double value)
        {
            clock.SetSpeed(value);
            speedField.Text = FormatSpeed(value);
        }

        private static string FormatSpeed(double rate)
        {
            return rate.ToString("R", CultureInfo.CurrentCulture);
        }

        private void SetLoop(bool value)
        {
            clock.Loop = value;
            loopButton.Text = value ? "循环开" : "循环关";
            loopButton.Selected = value;
        }

        private void SavePreferences()
        {
            if (!preferencesReady)
                return;
            var preferences = new DashboardPreferences {
                Palette = PaletteFor(PaletteScope.Shared).Name, HeatPalette = paletteNames[(int)PaletteScope.Heat],
                SurfacePalette = paletteNames[(int)PaletteScope.Surface], HeatOrientation = heat.Orientation,
                Style = selectedSurfaceStyle,
                Speed = clock.Speed, Loop = clock.Loop, Range = manualScale,
                TopBarCollapsed = topBarCollapsed, BottomBarCollapsed = bottomBarCollapsed
            };
            if (!preferences.Save(Application.StartupPath))
                tips.Show("无法写入设置文件，当前选择仅在本次运行中生效。", settingsButton, 3600);
        }

        private void OpenSettings()
        {
            bool resume = clock.IsPlaying;
            clock.Pause();
            UpdateViews();
            using (var dialog = new SettingsDialog(settings, GpuAdapters.Discover()))
            {
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    ApplySettings(dialog.Settings);
                    bool saved = VisualizationSettingsStore.Save(Application.StartupPath, settings);
                    tips.SetToolTip(settingsButton, saved ? SettingsHelp : "这些设置在本次运行中生效。");
                    if (!saved)
                        tips.Show("设置在本次运行中生效。", settingsButton, settingsButton.Width / 2, settingsButton.Height, 3600);
                }
            }
            if (resume && !clock.AtEnd)
                clock.Play();
            UpdateViews();
        }

        private void ApplySettings(VisualizationSettings value)
        {
            settings = value;
            ApplyViewPalettes();
            waveform.SnapClicksToSamples = settings.SmoothPlayback;
            if (!settings.PulseHold)
                pulsePlayback.Reset();
            bool pulseNoticeChanged = heatFrameRate.SetPulseMode(settings.PulseHold);
            pulseNoticeChanged |= surfaceFrameRate.SetPulseMode(settings.PulseHold);
            if (pulseNoticeChanged)
                PerformLayout();
            heat.SetSkipEmptyChannels(value.SkipEmptyChannels);
            surface.SetDisplayOptions(value.ShowGrid, value.ShowVertices, value.MarkMissingVertices, value.ShowContours,
                value.SkipEmptyChannels);
            surface.SetPlaybackQuality(value.ReducePlaybackQuality, value.PlaybackQualityThreshold);
            surface.SetGpuOptions(value.GpuEnabled, value.GpuAdapterId);
            surface.SetInteractionRefreshLimit(settings.RefreshLimit);
            UpdateRefreshSchedule();
        }

        private void ConfigureRangeMenu()
        {
            StyleMenu(voltageRanges);
            voltageRanges.ShowImageMargin = false;
            var readout = new ToolStripMenuItem { Enabled = false };
            var select = new ToolStripMenuItem("拖框选上下界") { ForeColor = Theme.Text };
            var enter = new ToolStripMenuItem("输入上下界…") { ForeColor = Theme.Text };
            var auto = new ToolStripMenuItem("恢复自动量程") { ForeColor = Theme.Text };
            select.Click += (sender, args) => waveform.SetRangeSelection(true);
            enter.Click += (sender, args) => EditSignalRange();
            auto.Click += (sender, args) => SetSignalRange(null);
            voltageRanges.Items.AddRange(new ToolStripItem[] { readout, new ToolStripSeparator(), select, enter, auto });
            voltageRanges.Opening += (sender, args) =>
            {
                readout.Text = RangeText(manualScale ?? clock.Recording.Scale);
                auto.Enabled = manualScale != null;
            };
            rangeButton.Click += (sender, args) =>
            {
                if (waveform.RangeSelectionArmed)
                    waveform.SetRangeSelection(false);
                else
                    voltageRanges.Show(rangeButton, new Point(0, -4), ToolStripDropDownDirection.AboveRight);
            };
        }

        private void EditSignalRange()
        {
            VoltageScale current = manualScale ?? clock.Recording.Scale;
            using (var dialog = new VoltageRangeDialog(current.Minimum, current.Maximum))
            {
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    SetSignalRange(new VoltageScale(dialog.Lower, dialog.Upper));
            }
        }

        private void ConfigureWaveformBaselineMenu()
        {
            StyleMenu(waveformBaselines);
            waveformBaselines.ShowImageMargin = false;
            waveformBaselines.ShowCheckMargin = true;
            var rawZero = new ToolStripMenuItem("显示原始 0 V") { ForeColor = WaveformView.RawZeroInk };
            var baseline = new ToolStripMenuItem("显示基线信号") { ForeColor = WaveformView.BaselineInk };
            var rawOrigin = new ToolStripMenuItem("纵轴零点用原始 0 V") { ForeColor = Theme.Text };
            var baselineOrigin = new ToolStripMenuItem("纵轴零点用基线信号") { ForeColor = Theme.Text };
            rawZero.Click += (sender, args) =>
                SetWaveformBaseline(!waveform.ShowRawZero, waveform.ShowBaselineSignal, waveform.UseBaselineOrigin);
            baseline.Click += (sender, args) =>
                SetWaveformBaseline(waveform.ShowRawZero, !waveform.ShowBaselineSignal, waveform.UseBaselineOrigin);
            rawOrigin.Click += (sender, args) =>
                SetWaveformBaseline(waveform.ShowRawZero, waveform.ShowBaselineSignal, false);
            baselineOrigin.Click += (sender, args) =>
                SetWaveformBaseline(waveform.ShowRawZero, waveform.ShowBaselineSignal, true);
            waveformBaselines.Items.AddRange(new ToolStripItem[]
                { rawZero, baseline, new ToolStripSeparator(), rawOrigin, baselineOrigin });
            waveformBaselines.Opening += (sender, args) =>
            {
                rawZero.Checked = waveform.ShowRawZero;
                baseline.Checked = waveform.ShowBaselineSignal;
                rawOrigin.Checked = !waveform.UseBaselineOrigin;
                baselineOrigin.Checked = waveform.UseBaselineOrigin;
            };
            waveformBaselineButton.Click += (sender, args) =>
                waveformBaselines.Show(waveformBaselineButton, new Point(0, -4), ToolStripDropDownDirection.AboveRight);
            UpdateWaveformBaselineButton();
        }

        private void SetWaveformBaseline(bool showRawZero, bool showBaseline, bool useBaselineOrigin)
        {
            waveform.SetBaselineDisplay(showRawZero, showBaseline, useBaselineOrigin);
            UpdateWaveformBaselineButton();
            UpdatePeakButton();
        }

        private void UpdateWaveformBaselineButton()
        {
            waveformBaselineButton.Visible = clock.Recording.HasBaseline;
            string origin = waveform.UseBaselineOrigin ? "基线信号" : "原始 0 V";
            waveformBaselineButton.AccessibleName = "波形基线选项，当前纵轴零点为" + origin;
            waveformBaselineButton.AccessibleDescription = clock.Recording.BaselineName;
            tips.SetToolTip(waveformBaselineButton, "当前纵轴零点为" + origin + "。" + Environment.NewLine +
                (clock.Recording.BaselineName ?? ""));
        }

        private void SetSignalRange(VoltageScale scale)
        {
            bool changed = manualScale != scale;
            manualScale = scale;
            waveform.SetRangeSelection(false);
            heat.SetDisplayScale(scale);
            surface.SetDisplayScale(scale);
            waveform.SetDisplayScale(scale);
            UpdateRangeButton();
            if (changed)
                SavePreferences();
        }

        private void UpdateRangeButton()
        {
            bool armed = waveform.RangeSelectionArmed;
            rangeButton.Text = armed ? "取消框选" : manualScale == null ? "自动量程" : "手动量程";
            rangeButton.Selected = armed || manualScale != null;
            rangeButton.Symbol = armed ? Glyph.None : Glyph.Chevron;
            rangeButton.AccessibleName = rangeButton.Text;
            tips.SetToolTip(rangeButton, armed ? "在波形图内拖框，用纵向高度设置上下界。Esc 取消。"
                : RangeText(manualScale ?? clock.Recording.Scale) + "。可拖框或输入上下界。");
        }

        private static string RangeText(VoltageScale scale)
        {
            return scale.Minimum.ToString("R", CultureInfo.InvariantCulture) + " 至 " +
                scale.Maximum.ToString("R", CultureInfo.InvariantCulture) + " V";
        }

        private void ConfigurePaletteMenu(DashboardPreferences preferred)
        {
            StyleMenu(palettes);
            palettes.ShowCheckMargin = true;
            paletteNames[(int)PaletteScope.Shared] = preferred.Palette;
            paletteNames[(int)PaletteScope.Heat] = preferred.HeatPalette;
            paletteNames[(int)PaletteScope.Surface] = preferred.SurfacePalette;
            for (int index = 0; index < customPalettes.Length; index++)
                customPalettes[index] = CustomPaletteStore.Load(Application.StartupPath, (PaletteScope)index);

            paletteButton.Click += (sender, args) =>
            {
                RebuildPaletteMenu();
                palettes.Show(paletteButton, new Point(0, paletteButton.Height + 3));
            };
        }

        private void RebuildPaletteMenu()
        {
            DisposePaletteItems(palettes.Items);
            if (!settings.SeparatePalettes)
            {
                AddPaletteOptions(palettes.Items, PaletteScope.Shared);
                return;
            }

            AddPaletteGroup("二维热力图", PaletteScope.Heat);
            AddPaletteGroup("三维曲面图", PaletteScope.Surface);
        }

        private void AddPaletteGroup(string name, PaletteScope scope)
        {
            ColorPreset current = PaletteFor(scope);
            var group = PaletteMenuItem(name + " · " + current.Name, current);
            var menu = (ToolStripDropDownMenu)group.DropDown;
            StyleMenu(menu);
            menu.ShowCheckMargin = true;
            AddPaletteOptions(group.DropDownItems, scope);
            palettes.Items.Add(group);
        }

        private void AddPaletteOptions(ToolStripItemCollection items, PaletteScope scope)
        {
            ColorPreset selected = PaletteFor(scope);
            var edit = new ToolStripMenuItem("编辑自定义配色…") { ForeColor = Theme.Text };
            edit.Click += (sender, args) => EditCustomPalette(scope);
            items.Add(edit);
            ColorPreset custom = CustomPaletteFor(scope);
            if (custom != null)
                AddPaletteOption(items, "使用自定义配色", custom, selected, scope);
            items.Add(new ToolStripSeparator());
            foreach (ColorPreset preset in ColorPreset.All)
                AddPaletteOption(items, preset.Name, preset, selected, scope);
        }

        private void AddPaletteOption(ToolStripItemCollection items, string name, ColorPreset preset, ColorPreset selected, PaletteScope scope)
        {
            var item = PaletteMenuItem(name, preset);
            item.Checked = ReferenceEquals(preset, selected);
            item.Click += (sender, args) => ApplyPalette(preset, scope);
            items.Add(item);
        }

        private static ToolStripMenuItem PaletteMenuItem(string label, ColorPreset preset)
        {
            return new ToolStripMenuItem(label, PaletteSwatch(preset))
            {
                ImageScaling = ToolStripItemImageScaling.None,
                ForeColor = Theme.Text
            };
        }

        private ColorPreset PaletteFor(PaletteScope scope)
        {
            string name = paletteNames[(int)scope];
            if (string.IsNullOrEmpty(name))
                name = paletteNames[(int)PaletteScope.Shared];
            ColorPreset custom = CustomPaletteFor(scope);
            if (custom != null && custom.Name == name)
                return custom;
            foreach (ColorPreset preset in ColorPreset.All)
            {
                if (preset.Name == name)
                    return preset;
            }
            return ColorPreset.All[0];
        }

        private ColorPreset CustomPaletteFor(PaletteScope scope)
        {
            return customPalettes[(int)scope] ?? customPalettes[(int)PaletteScope.Shared];
        }

        private void EditCustomPalette(PaletteScope scope)
        {
            ColorPreset seed = CustomPaletteFor(scope) ?? PaletteFor(scope);
            using (var dialog = new CustomPaletteDialog(seed.At(0), seed.At(0.5), seed.At(1)))
            {
                if (scope != PaletteScope.Shared)
                    dialog.Text = (scope == PaletteScope.Heat ? "二维热力图" : "三维曲面图") + "自定义配色";
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
                customPalettes[(int)scope] = dialog.Preset;
                bool saved = CustomPaletteStore.Save(Application.StartupPath, dialog.Preset, scope);
                ApplyPalette(dialog.Preset, scope);
                tips.SetToolTip(paletteButton, saved ? PaletteHelp : "自定义配色可在本次运行中使用。");
            }
        }

        private static void DisposePaletteItems(ToolStripItemCollection items)
        {
            while (items.Count > 0)
            {
                ToolStripItem item = items[items.Count - 1];
                var group = item as ToolStripDropDownItem;
                if (group != null && group.HasDropDownItems)
                    DisposePaletteItems(group.DropDownItems);
                Image image = item.Image;
                item.Image = null;
                items.RemoveAt(items.Count - 1);
                item.Dispose();
                if (image != null)
                    image.Dispose();
            }
        }

        private static Bitmap PaletteSwatch(ColorPreset preset)
        {
            var swatch = new Bitmap(28, 11);
            using (Graphics graphics = Graphics.FromImage(swatch))
                preset.DrawGradient(graphics, new Rectangle(Point.Empty, swatch.Size));
            return swatch;
        }

        private void BindHeatDirection(ActionButton button, string name, Func<HeatOrientation, HeatOrientation> transform)
        {
            button.AccessibleName = "二维热力图：" + name;
            tips.SetToolTip(button, name);
            button.Click += (sender, args) => ApplyHeatOrientation(transform(heat.Orientation));
        }

        private void BindSurfaceCamera(ActionButton button, string name, Action change)
        {
            button.AccessibleName = "三维曲面图：" + name;
            tips.SetToolTip(button, name);
            button.Click += (sender, args) => change();
        }

        private void ApplyHeatOrientation(HeatOrientation orientation)
        {
            heat.SetOrientation(orientation);
            heatResetDirectionButton.Enabled = !orientation.IsIdentity;
            SavePreferences();
        }

        private void ConfigureSurfaceStyleMenu()
        {
            StyleMenu(surfaceStyles);
            surfaceStyles.ShowCheckMargin = true;
            surfaceStyles.ShowImageMargin = false;
            AddSurfaceStyle(SurfaceStyle.Faceted, "多面体");
            AddSurfaceStyle(SurfaceStyle.Mountain, "平滑山峰");
            AddSurfaceStyle(SurfaceStyle.Wireframe, "线框");
            AddSurfaceStyle(SurfaceStyle.Columns, "柱状");
            AddSurfaceStyle(SurfaceStyle.Points, "测点");
            surfaceStyles.Opening += (sender, args) =>
            {
                foreach (ToolStripMenuItem item in surfaceStyles.Items)
                    item.Checked = (SurfaceStyle)item.Tag == selectedSurfaceStyle;
            };
            surfaceStyleButton.Click += (sender, args) =>
                surfaceStyles.Show(surfaceStyleButton, new Point(0, surfaceStyleButton.Height + 3));
        }

        private void AddSurfaceStyle(SurfaceStyle style, string title)
        {
            var item = new ToolStripMenuItem(title) { Tag = style, ForeColor = Theme.Text };
            item.Click += (sender, args) => ApplySurfaceStyle(style, title);
            surfaceStyles.Items.Add(item);
            if (style == selectedSurfaceStyle)
                ApplySurfaceStyle(style, title);
        }

        private void ApplySurfaceStyle(SurfaceStyle style, string title)
        {
            selectedSurfaceStyle = style;
            surfaceStyleButton.Text = title;
            surfaceStyleButton.AccessibleName = "三维样式，" + title;
            surface.SetRenderStyle(style);
            SavePreferences();
        }

        private void ConfigureExampleMenu()
        {
            StyleMenu(examples);
            var gridExample = new ToolStripMenuItem("4 × 4 多通道模拟样例") { ForeColor = Theme.Text };
            var singleExample = new ToolStripMenuItem("单通道模拟样例") { ForeColor = Theme.Text };
            gridExample.Click += (sender, args) => ApplyRecording(Recording.LoadGridExample());
            singleExample.Click += (sender, args) => ApplyRecording(Recording.LoadExample());
            examples.Items.AddRange(new ToolStripItem[] { gridExample, singleExample });
            exampleButton.Click += (sender, args) =>
            {
                Recording recording = clock.Recording;
                gridExample.Checked = recording.IsExample && recording.Channels.Length > 1;
                singleExample.Checked = recording.IsExample && recording.Channels.Length == 1;
                examples.Show(exampleButton, new Point(0, exampleButton.Height + 3));
            };
        }

        private static void StyleMenu(ToolStripDropDown menu)
        {
            menu.BackColor = Theme.Card;
            menu.ForeColor = Theme.Text;
            menu.Renderer = new ToolStripProfessionalRenderer(new MenuPalette());
        }

        private void ApplyPalette(ColorPreset preset, PaletteScope scope)
        {
            paletteNames[(int)scope] = preset.Name;
            ApplyViewPalettes();
            SavePreferences();
        }

        private void ApplyViewPalettes()
        {
            bool separate = settings.SeparatePalettes;
            ColorPreset heatPalette = PaletteFor(separate ? PaletteScope.Heat : PaletteScope.Shared);
            ColorPreset surfacePalette = separate ? PaletteFor(PaletteScope.Surface) : heatPalette;
            paletteButton.Text = separate ? "分别配色" : heatPalette.Name;
            paletteButton.Preview = separate ? null : heatPalette;
            paletteButton.AccessibleName = separate ? "可视化配色，二维 " + heatPalette.Name + "，三维 " + surfacePalette.Name :
                "可视化配色，" + heatPalette.Name;
            heat.SetPalette(heatPalette);
            surface.SetPalette(surfacePalette);
            waveform.SetPalette(heatPalette);
        }

        private void SetBarCollapsed(bool top, bool collapsed)
        {
            if ((top ? topBarCollapsed : bottomBarCollapsed) == collapsed)
                return;
            ChangePresentation(() =>
            {
                if (top)
                    topBarCollapsed = collapsed;
                else
                    bottomBarCollapsed = collapsed;
            });
            SavePreferences();
        }

        private void ToggleFullscreen(FullscreenView view)
        {
            SetFullscreen(fullscreenView == view ? FullscreenView.None : view);
        }

        private void SetFullscreen(FullscreenView view)
        {
            if (fullscreenView == view)
                return;

            ChangePresentation(() =>
            {
                bool entering = fullscreenView == FullscreenView.None;
                bool timingSourceChanged = (fullscreenView == FullscreenView.Heat) != (view == FullscreenView.Heat);
                fullscreenView = view;
                fullscreenHeaderVisible = false;
                if (timingSourceChanged)
                {
                    timingTimer.Stop();
                    ActiveFrameRate.ShowTiming(0, double.NaN);
                }
                if (entering)
                {
                    Rectangle screenBounds = Screen.FromControl(this).Bounds;
                    windowedState = WindowState;
                    windowedBounds = windowedState == FormWindowState.Normal ? Bounds : RestoreBounds;
                    windowedBorderStyle = FormBorderStyle;
                    windowedMinimumSize = MinimumSize;
                    windowedFocus = ActiveControl;
                    WindowState = FormWindowState.Normal;
                    MinimumSize = Size.Empty;
                    FormBorderStyle = FormBorderStyle.None;
                    Bounds = screenBounds;
                }
                else if (view == FullscreenView.None)
                {
                    FormBorderStyle = windowedBorderStyle;
                    MinimumSize = windowedMinimumSize;
                    Bounds = windowedBounds;
                    WindowState = windowedState;
                }
            });

            fullscreenHeaderTimer.Enabled = view != FullscreenView.None;
            if (view != FullscreenView.None)
                ActiveControl = view == FullscreenView.Heat ? (Control)heat : surface;
            else
            {
                if (windowedFocus != null && windowedFocus.CanSelect)
                    ActiveControl = windowedFocus;
                windowedFocus = null;
            }
        }

        private void UpdateFullscreenHeader()
        {
            if (fullscreenView == FullscreenView.None || surfaceStyles.Visible)
                return;
            Point pointer = PointToClient(Cursor.Position);
            int height = fullscreenHeaderVisible ? SignalCanvas.ChartHeaderHeight : FullscreenRevealHeight;
            bool visible = ActiveForm == this && ClientRectangle.Contains(pointer) && pointer.Y < height &&
                (fullscreenHeaderVisible || MouseButtons == MouseButtons.None);
            if (fullscreenHeaderVisible == visible)
                return;
            fullscreenHeaderVisible = visible;
            ApplyChartHeaderVisibility();
        }

        private void ApplyChartHeaderVisibility()
        {
            bool windowed = fullscreenView == FullscreenView.None;
            bool showHeatHeader = fullscreenHeaderVisible && fullscreenView == FullscreenView.Heat;
            bool showSurfaceHeader = fullscreenHeaderVisible && fullscreenView == FullscreenView.Surface;
            heat.SetFullscreenHeaderVisible(showHeatHeader);
            surface.SetFullscreenHeaderVisible(showSurfaceHeader);
            heatRotateButton.Visible = heatFlipHorizontalButton.Visible = heatFlipVerticalButton.Visible =
                heatResetDirectionButton.Visible = heatFullscreenButton.Visible = windowed || showHeatHeader;
            surfaceStyleButton.Visible = windowed || showSurfaceHeader;
            foreach (ActionButton button in surfaceCameraButtons)
                button.Visible = windowed || showSurfaceHeader;
        }

        private void ChangePresentation(Action change)
        {
            changingPresentation = true;
            try
            {
                // Suspend frame delivery without pausing the playback clock.
                UpdateRefreshSchedule();
                SuspendLayout();
                try
                {
                    change();
                    ApplyPresentationLayout();
                }
                finally
                {
                    ResumeLayout(true);
                    WindowRepaint.RefreshTree(this);
                }
            }
            finally
            {
                changingPresentation = false;
                UpdateRefreshSchedule();
            }
        }

        private void ApplyPresentationLayout()
        {
            bool windowed = fullscreenView == FullscreenView.None;
            bool heatOnly = fullscreenView == FullscreenView.Heat;
            bool showWaveform = windowed && !bottomBarCollapsed;

            topBarButton.Visible = bottomBarButton.Visible = windowed;
            settingsButton.Visible = openButton.Visible = customButton.Visible =
                exampleButton.Visible = paletteButton.Visible = transport.Visible = windowed;
            metadata.Visible = windowed && !topBarCollapsed;
            waveform.Visible = showWaveform;
            if (!showWaveform)
                waveform.SetRangeSelection(false);

            heat.Visible = windowed || heatOnly;
            surface.Visible = !heatOnly;
            heatFrameRate.Visible = heatOnly;
            surfaceFrameRate.Visible = !heatOnly;
            heat.SetChartFullscreen(heatOnly);
            surface.SetChartFullscreen(fullscreenView == FullscreenView.Surface);
            ApplyChartHeaderVisibility();
            UpdateFullscreenButton(heatFullscreenButton, fullscreenView == FullscreenView.Heat, "二维热力图");
            UpdateFullscreenButton(surfaceFullscreenButton, fullscreenView == FullscreenView.Surface, "三维曲面图", iconOnly: true);

            topBarButton.Symbol = topBarCollapsed ? Glyph.Chevron : Glyph.UpChevron;
            topBarButton.AccessibleName = topBarCollapsed ? "展开数据概况" : "收起数据概况";
            bottomBarButton.Symbol = bottomBarCollapsed ? Glyph.UpChevron : Glyph.Chevron;
            bottomBarButton.AccessibleName = bottomBarCollapsed ? "展开电压波形" : "收起电压波形";
            tips.SetToolTip(topBarButton, topBarButton.AccessibleName);
            tips.SetToolTip(bottomBarButton, bottomBarButton.AccessibleName);
        }

        private void UpdateFullscreenButton(ActionButton button, bool fullscreen, string name, bool iconOnly = false)
        {
            if (!iconOnly)
                button.Text = fullscreen ? "退出全屏" : "全屏";
            button.Symbol = fullscreen ? Glyph.Restore : Glyph.Expand;
            button.Selected = fullscreen;
            button.AccessibleName = fullscreen ? "退出" + name + "全屏" : "全屏显示" + name;
            tips.SetToolTip(button, fullscreen ? "退出全屏并恢复并排布局（Esc）" : button.AccessibleName);
        }

        private void ApplyRecording(Recording recording)
        {
            if (!recording.IsCustom)
                automaticRecording = recording;
            customButton.Text = recording.IsCustom ? "自定义已开启" : "自定义模式";
            customButton.Selected = recording.IsCustom;
            tips.SetToolTip(customButton, recording.IsCustom && !string.IsNullOrEmpty(customConfigurationName) ?
                "当前配置：" + customConfigurationName : "编辑网格和通道分配，保存或载入配置预设。");
            clock.SetRecording(recording);
            SetSignalRange(manualScale);
            metadata.Recording = recording;
            selectedChannel = recording.IsExample ? recording.PeakChannel : 0;
            channelSelector.BeginUpdate();
            try
            {
                channelSelector.Items.Clear();
                foreach (SensorPosition channel in recording.Channels)
                    channelSelector.Items.Add(ChannelInput.Coordinates(channel.Row, channel.Column) + " · " + channel.Name);
                channelSelector.SelectedIndex = selectedChannel;
                channelSelector.Visible = recording.Channels.Length > 1 || recording.IsCustom;
            }
            finally
            {
                channelSelector.EndUpdate();
            }
            UpdateWaveformBaselineButton();
            UpdatePeakButton();
            Invalidate(new Rectangle(0, 0, ClientSize.Width, HeaderHeight));
            UpdateViews();
        }

        private void SelectChannel(int channel)
        {
            if (selectedChannel == channel || importing)
                return;
            selectedChannel = channel;
            channelSelector.SelectedIndex = channel;
            UpdatePeakButton();
            UpdateViews();
        }

        private void UpdatePeakButton()
        {
            Recording recording = clock.Recording;
            string source = recording.Channels[selectedChannel].SourceDescription;
            channelSelector.AccessibleDescription = source;
            tips.SetToolTip(channelSelector, source ?? "选择要查看波形与峰值的通道。");
            int peak = waveform.PeakFrame(recording, selectedChannel);
            peakButton.Text = "峰值  " + SignalFormat.Voltage(waveform.VoltageAt(recording, peak, selectedChannel)) +
                " V  /  " + SignalFormat.Time(recording.Times[peak]) + " s";
            PerformLayout();
        }

        private void RefreshHighRatePlayback()
        {
            RefreshPlayback();
            surface.PaintPendingCamera();
        }

        private void RefreshPlayback()
        {
            if (activeRefreshLimit == 0 || !clock.IsPlaying)
                return;
            long now = Stopwatch.GetTimestamp();
            bool due = refreshCadence.AllowsFrame(now);
            long previousLoop = clock.LoopCount;
            bool advanced = due && clock.Advance();
            bool wrapped = clock.LoopCount != previousLoop;
            if (!clock.IsPlaying)
            {
                SamplePosition? endingPosition = settings.PulseHold
                    ? (SamplePosition?)SpatialPlaybackPosition(DisplayPosition(), now) : null;
                UpdateViews(endingPosition);
                return;
            }

            UpdateFrameTiming(now);
            if (!due || (!advanced && !wrapped && !settings.SmoothPlayback && !settings.PulseHold))
                return;

            SamplePosition position = DisplayPosition();
            SamplePosition spatialPosition = SpatialPlaybackPosition(position, now);
            if (!advanced && !wrapped && !settings.SmoothPlayback && spatialPosition.Equals(lastSpatialPosition))
                return;

            // A slow 3D render must not delay or rewind the playback timeline.
            if (wrapped)
                surface.CancelPlaybackRendering();
            PresentTimeline(position, spatialPosition, now);
            PresentPlaybackSurface(spatialPosition);
            // Continuous high-rate callbacks can defer a pending WM_PAINT.
            if (activeRefreshLimit > StandardRefreshLimit)
                heat.PaintOverdueFrame(now);
        }

        private SamplePosition DisplayPosition()
        {
            return settings.SmoothPlayback
                ? clock.Recording.InterpolatedPosition(clock.Frame, clock.Offset)
                : new SamplePosition(clock.Frame);
        }

        private SamplePosition SpatialPlaybackPosition(SamplePosition position, long now)
        {
            return settings.PulseHold
                ? pulsePlayback.Apply(clock.Recording, position, now, clock.PositionVersion, clock.LoopCount)
                : position;
        }

        private FrameRateBadge ActiveFrameRate
        {
            get { return fullscreenView == FullscreenView.Heat ? heatFrameRate : surfaceFrameRate; }
        }

        private void TrackDrawnFrame(bool fromHeat)
        {
            if (fromHeat != (fullscreenView == FullscreenView.Heat))
                return;
            long now = Stopwatch.GetTimestamp();
            if (!timingTimer.Enabled)
            {
                playbackTiming.Reset(now);
                timingTimer.Start();
            }
            playbackTiming.RecordFrame(now);
        }

        private void UpdateFrameTiming(long now)
        {
            double frameRate;
            double frameMilliseconds;
            if (!timingTimer.Enabled || !playbackTiming.TryMeasure(now, out frameRate, out frameMilliseconds))
                return;
            FrameRateBadge readout = ActiveFrameRate;
            readout.ShowTiming(frameRate, frameMilliseconds);
            if (activeRefreshLimit > StandardRefreshLimit && readout.Visible)
                readout.Update();
            if (frameRate == 0)
                timingTimer.Stop();
        }

        private void PresentSurfaceFrame(SamplePosition position)
        {
            if (!IsDisposed && !Disposing &&
                ((clock.IsPlaying && activeRefreshLimit != 0) || finalPulseTimer.Enabled))
                surface.ShowFrame(clock.Recording, position, selectedChannel);
        }

        private void PresentPlaybackSurface(SamplePosition position)
        {
            if (!surface.TryQueuePlaybackFrame(position, selectedChannel, presentSurfaceFrame))
            {
                surface.CancelPlaybackRendering();
                surface.ShowFrame(clock.Recording, position, selectedChannel);
            }
        }

        private void RefreshFinalPulse()
        {
            SamplePosition position = DisplayPosition();
            SamplePosition decayed = SpatialPlaybackPosition(position, Stopwatch.GetTimestamp());
            if (decayed.Equals(position))
            {
                UpdateViews();
                return;
            }
            PresentTimeline(position, decayed);
            PresentPlaybackSurface(decayed);
        }

        private void PresentTimeline(SamplePosition position, SamplePosition spatialPosition, long now = 0)
        {
            Recording recording = clock.Recording;
            lastSpatialPosition = spatialPosition;
            heat.ShowFrame(recording, spatialPosition, selectedChannel);
            // Leave time for chart paints when the playback timer is configured above 60 FPS.
            if (now != 0 && activeRefreshLimit > StandardRefreshLimit &&
                now - lastPlaybackControlsRefresh < PlaybackControlsInterval)
                return;
            lastPlaybackControlsRefresh = now;
            waveform.ShowFrame(recording, position, selectedChannel);
            transport.ShowState(importing ? "读取中" : clock.IsPlaying ? "播放中" : clock.AtEnd ? "已播完" : "已暂停",
                clock.IsPlaying, recording.TimeAt(position), recording.Times[recording.Count - 1]);
        }

        private void UpdateViews(SamplePosition? endingPosition = null)
        {
            finalPulseTimer.Stop();
            SamplePosition position = DisplayPosition();
            SamplePosition spatialPosition = endingPosition ?? position;
            bool fading = !clock.IsPlaying && endingPosition.HasValue && !spatialPosition.Equals(position);
            if (clock.IsPlaying)
                spatialPosition = SpatialPlaybackPosition(position, Stopwatch.GetTimestamp());
            else if (!fading)
                pulsePlayback.Reset();
            surface.ResetPlaybackRendering(clock.IsPlaying || fading);
            PresentTimeline(position, spatialPosition);
            if (!fading)
                surface.ShowFrame(clock.Recording, spatialPosition, selectedChannel);
            string action = clock.IsPlaying ? "暂停" : "播放";
            if (playButton.Text != action)
            {
                playButton.Text = action;
                playButton.Symbol = clock.IsPlaying ? Glyph.Pause : Glyph.Play;
            }
            playButton.Enabled = !importing && clock.Recording.Count > 1;
            restartButton.Enabled = playButton.Enabled;
            speedField.Enabled = playButton.Enabled;
            loopButton.Enabled = playButton.Enabled;
            openButton.Enabled = !importing;
            customButton.Enabled = !importing;
            settingsButton.Enabled = !importing;
            exampleButton.Enabled = !importing;
            waveform.Enabled = !importing;
            peakButton.Enabled = !importing;
            UpdateRefreshSchedule();
            if (fading)
            {
                finalPulseTimer.Start();
                PresentPlaybackSurface(spatialPosition);
            }
        }

        private void UpdateRefreshSchedule()
        {
            if (settings == null || Disposing || IsDisposed)
                return;

            bool active = clock.IsPlaying && !changingPresentation && WindowState != FormWindowState.Minimized;
            int requested = active ? settings.RefreshLimit : 0;
            if (movingOrSizing)
                requested = Math.Min(requested, StandardRefreshLimit);
            if (requested == activeRefreshLimit)
                return;
            activeRefreshLimit = requested;
            if (active && refreshCadence.Limit != requested)
                refreshCadence.SetLimit(requested);
            else
                refreshCadence.Reset();
            surface.CancelPlaybackRendering();
            highRateWakeup.Stop();
            refreshTimer.Stop();
            if (active && (requested <= StandardRefreshLimit || !highRateWakeup.Start(requested)))
                refreshTimer.Start();
        }

        private void TogglePlay()
        {
            if (clock.IsPlaying)
                clock.Pause();
            else
                clock.Play();
            UpdateViews();
        }

        private void OpenCustomGrid()
        {
            bool resume = clock.IsPlaying;
            clock.Pause();
            UpdateViews();
            using (var dialog = new CustomGridDialog(automaticRecording, customInputs, clock.Recording.IsCustom,
                customConfigurationName, customBaseline))
            {
                DialogResult result = dialog.ShowDialog(this);
                if (result == DialogResult.OK)
                {
                    customInputs = dialog.Inputs;
                    customBaseline = dialog.Baseline;
                    customConfigurationName = dialog.ConfigurationName;
                    ApplyRecording(dialog.Result);
                    return;
                }
                if (result == DialogResult.Ignore)
                {
                    ApplyRecording(automaticRecording);
                    return;
                }
            }
            if (resume && !clock.AtEnd)
                clock.Play();
            UpdateViews();
        }

        private async void OpenFile(object sender, EventArgs e)
        {
            if (importing)
                return;
            bool resume = clock.IsPlaying;
            clock.Pause();
            UpdateViews();
            string path;
            using (OpenFileDialog dialog = CreateSignalFileDialog("打开电压数据"))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    CancelImport(resume);
                    return;
                }

                path = dialog.FileName;
            }
            await ImportFile(path, resume);
        }

        internal static OpenFileDialog CreateSignalFileDialog(string title, bool multiple = false)
        {
            return new OpenFileDialog
            {
                Title = title,
                Filter = "电压数据 (*.txt;*.csv;*.tsv)|*.txt;*.csv;*.tsv|所有文件 (*.*)|*.*",
                CheckFileExists = true,
                RestoreDirectory = true,
                InitialDirectory = Application.StartupPath,
                Multiselect = multiple
            };
        }

        private async Task ImportFile(string path, bool resume)
        {
            importing = true;
            UpdateViews();
            Recording recording;
            try
            {
                int? detected = await Task.Run(() => Recording.DetectHeaderlessChannelCount(path));
                if (IsDisposed || Disposing)
                    return;
                int? channelCount = null;
                if (detected.GetValueOrDefault() > 1)
                {
                    using (var dialog = new ImportChannelCountDialog(detected.Value))
                    {
                        if (dialog.ShowDialog(this) != DialogResult.OK)
                        {
                            CancelImport(resume);
                            return;
                        }
                        channelCount = dialog.ChannelCount;
                    }
                }
                recording = await Task.Run(() => Recording.LoadFile(path, channelCount));
            }
            catch (Exception ex)
            {
                if (IsDisposed || Disposing)
                    return;
                MessageBox.Show(this, ex.Message, "无法读取数据", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                CancelImport(resume);
                return;
            }
            if (IsDisposed || Disposing)
                return;
            importing = false;
            ApplyRecording(recording);
        }

        private void CancelImport(bool resume)
        {
            importing = false;
            if (resume && !clock.AtEnd)
                clock.Play();
            UpdateViews();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                refreshTimer.Dispose();
                timingTimer.Dispose();
                finalPulseTimer.Dispose();
                fullscreenHeaderTimer.Dispose();
                highRateWakeup.Dispose();
                voltageRanges.Dispose();
                waveformBaselines.Dispose();
                examples.Dispose();
                surfaceStyles.Dispose();
                DisposePaletteItems(palettes.Items);
                palettes.Dispose();
                tips.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class MenuPalette : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Theme.Card; } }
            public override Color ImageMarginGradientBegin { get { return Theme.Card; } }
            public override Color ImageMarginGradientMiddle { get { return Theme.Card; } }
            public override Color ImageMarginGradientEnd { get { return Theme.Card; } }
            public override Color MenuBorder { get { return Theme.Line; } }
            public override Color MenuItemSelected { get { return Theme.Selected; } }
            public override Color MenuItemBorder { get { return Theme.ControlLine; } }
            public override Color CheckBackground { get { return Theme.Selected; } }
            public override Color CheckSelectedBackground { get { return Theme.Selected; } }
        }
    }

    internal sealed class RecordingStrip : BufferedCanvas
    {
        private Recording recording;

        public Recording Recording
        {
            set
            {
                recording = value;
                AccessibleName = value.InputChannelCount == 0 ? value.Name :
                    value.Name + "，" + value.Count + " 个采样点，" + SignalFormat.SampleRate(value);
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Prepare(g);
            Theme.Box(g, ClientRectangle, 4, Theme.Card, Theme.Line);
            if (recording == null)
                return;

            string[] captions =
            {
                recording.IsCustom ? "自定义输入" :
                    recording.IsExample ? (recording.Channels.Length > 1 ? "数据文件 · 模拟样例" : "数据文件 · 内置样例") : "数据文件",
                "网格 · 接入 " + recording.InputChannelCount + " 路", "采样率", "采样点", "记录时长"
            };
            string[] values =
            {
                recording.Name,
                recording.Columns + " × " + recording.Rows,
                SignalFormat.SampleRate(recording),
                recording.InputChannelCount == 0 ? "—" : recording.Count.ToString("N0", CultureInfo.InvariantCulture),
                recording.InputChannelCount == 0 ? "—" : SignalFormat.Time(recording.Duration) + " s"
            };
            int[] stops = { 0, 31, 47, 64, 81, 100 };
            using (var separator = new Pen(Theme.Line))
            {
                for (int index = 0; index < captions.Length; index++)
                {
                    int left = Width * stops[index] / 100;
                    int right = Width * stops[index + 1] / 100;
                    if (index > 0)
                        g.DrawLine(separator, left, 9, left, Height - 10);
                    Theme.Label(g, captions[index], Theme.Caption, Theme.Muted,
                        new Rectangle(left + 15, 5, right - left - 24, 16));
                    Theme.Label(g, values[index], index == 0 ? Theme.Metric : Theme.Number,
                        Theme.Text, new Rectangle(left + 15, 22, right - left - 24, 21));
                }
            }
        }
    }

    internal sealed class ReplayStrip : BufferedCanvas
    {
        private string status;
        private string timestamp;
        private int timestampWidth;
        private bool playing;

        public void ShowState(string state, bool active, double current, double end)
        {
            string time = SignalFormat.Time(current) + " / " + SignalFormat.Time(end) + " s";
            if (status == state && timestamp == time && playing == active)
                return;
            status = state;
            if (timestamp == null || timestamp.Length != time.Length)
                timestampWidth = TextRenderer.MeasureText(time, Theme.NumberSmall, Size.Empty, TextFormatFlags.NoPadding).Width;
            timestamp = time;
            playing = active;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Prepare(g);
            Theme.Box(g, ClientRectangle, 4, Theme.Card, Theme.Line);
            int statusRight = Width - 242;
            int statusWidth = Math.Max(225, 82 + timestampWidth);
            int left = Math.Max(208, (208 + statusRight - statusWidth) / 2);
            using (var dot = new SolidBrush(playing ? Theme.Active : Theme.Axis))
                g.FillEllipse(dot, left, Height / 2 - 3, 6, 6);
            Theme.Label(g, status ?? "", Theme.Caption, playing ? Theme.Active : Theme.Muted,
                new Rectangle(left + 12, 0, 58, Height));
            using (var separator = new Pen(Theme.Line))
                g.DrawLine(separator, left + 69, 15, left + 69, Height - 15);
            int timeWidth = Math.Max(0, statusRight - left - 82);
            Theme.Label(g, timestamp ?? "", timestampWidth <= timeWidth ? Theme.NumberSmall : Theme.Tick, Theme.Text,
                new Rectangle(left + 82, 0, timeWidth, Height));
            Theme.Label(g, "倍速", Theme.Caption, Theme.Muted, new Rectangle(Width - 217, 0, 39, Height),
                TextFormatFlags.Right);
        }
    }
}
