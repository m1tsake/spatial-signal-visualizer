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
        private const int CollapsedBarHeight = 34;
        private const int BarButtonWidth = 32;
        private const int WideButtonWidth = 98;
        private const string PaletteHelp = "切换经典配色，或编辑低值、中值和高值颜色。两张空间图使用同一色标。";
        private const string SettingsHelp = "设置平滑过渡、短脉冲留显、刷新上限、三维显示和回放热键。";
        private readonly PlaybackClock clock;
        private readonly Action<SamplePosition> presentSurfaceFrame;
        private readonly Timer refreshTimer;
        private readonly Timer timingTimer;
        private readonly Timer finalPulseTimer;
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
        private readonly ActionButton speedButton = new ActionButton("1×", Glyph.Chevron);
        private readonly ActionButton loopButton = new ActionButton("循环关", Glyph.Loop);
        private readonly ActionButton surfaceStyleButton = new ActionButton("多面体", Glyph.Chevron);
        private readonly ActionButton resetViewButton = new ActionButton("复位视角", Glyph.ResetView);
        private readonly ActionButton heatFullscreenButton = new ActionButton("全屏", Glyph.Expand);
        private readonly ActionButton surfaceFullscreenButton = new ActionButton("全屏", Glyph.Expand);
        private readonly ActionButton topBarButton = new ActionButton("", Glyph.UpChevron);
        private readonly ActionButton bottomBarButton = new ActionButton("", Glyph.Chevron);
        private readonly ActionButton paletteButton = new ActionButton(ColorPreset.All[0].Name, Glyph.Chevron);
        private readonly ActionButton exampleButton = new ActionButton("内置样例", Glyph.Chevron);
        private readonly ActionButton peakButton = new ActionButton("", Glyph.Peak);
        private readonly ActionButton rangeButton = new ActionButton("自动量程", Glyph.Chevron);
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
        private readonly ContextMenuStrip speeds = new ContextMenuStrip();
        private readonly ContextMenuStrip voltageRanges = new ContextMenuStrip();
        private readonly ContextMenuStrip palettes = new ContextMenuStrip();
        private readonly ContextMenuStrip surfaceStyles = new ContextMenuStrip();
        private readonly ContextMenuStrip examples = new ContextMenuStrip();
        private readonly ToolStripMenuItem customPaletteItem = new ToolStripMenuItem("使用自定义配色");
        private readonly ToolTip tips = new ToolTip();
        private ColorPreset selectedPalette = ColorPreset.All[0];
        private ColorPreset customPalette;
        private VisualizationSettings settings;
        private Recording automaticRecording;
        private ChannelInput[,] customInputs;
        private VoltageScale manualScale;
        private SurfaceStyle selectedSurfaceStyle = SurfaceStyle.Faceted;
        private int activeRefreshLimit;
        private int selectedChannel;
        private SamplePosition lastSpatialPosition;
        private bool topBarCollapsed;
        private bool bottomBarCollapsed;
        private FullscreenView fullscreenView;
        private Rectangle windowedBounds;
        private FormWindowState windowedState;
        private FormBorderStyle windowedBorderStyle;
        private Size windowedMinimumSize;
        private Control windowedFocus;
        private bool resumeAfterScrub;
        private bool importing;
        private bool preferencesReady;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        public Dashboard(Recording example)
        {
            clock = new PlaybackClock(example);
            presentSurfaceFrame = PresentSurfaceFrame;
            highRateWakeup = new HighRateWakeup(this, RefreshHighRatePlayback);
            refreshTimer = new Timer { Interval = 10 };
            refreshTimer.Tick += (sender, args) => RefreshPlayback();
            timingTimer = new Timer { Interval = PlaybackTiming.ReadoutMilliseconds };
            timingTimer.Tick += (sender, args) => UpdateFrameTiming(Stopwatch.GetTimestamp());
            finalPulseTimer = new Timer { Interval = PulsePlayback.HoldMilliseconds };
            finalPulseTimer.Tick += (sender, args) => UpdateViews();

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

            speedButton.AccessibleName = "播放速度";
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
            speedButton.TabIndex = 2;
            loopButton.TabIndex = 3;
            surfaceStyleButton.TabIndex = 0;
            resetViewButton.TabIndex = 1;
            heatFullscreenButton.TabIndex = 0;
            surfaceFullscreenButton.TabIndex = 2;
            channelSelector.TabIndex = 0;
            rangeButton.TabIndex = 1;
            peakButton.TabIndex = 2;

            heat.Controls.AddRange(new Control[] { heatFullscreenButton, heatFrameRate });
            surface.Controls.AddRange(new Control[] { surfaceStyleButton, resetViewButton, surfaceFullscreenButton,
                surfaceFrameRate });
            waveform.Controls.AddRange(new Control[] { channelSelector, rangeButton, peakButton });
            transport.Controls.AddRange(new Control[] { playButton, restartButton, speedButton, loopButton });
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
            resetViewButton.Click += (sender, args) => surface.ResetView();
            heatFullscreenButton.Click += (sender, args) => ToggleFullscreen(FullscreenView.Heat);
            surfaceFullscreenButton.Click += (sender, args) => ToggleFullscreen(FullscreenView.Surface);
            topBarButton.Click += (sender, args) => SetBarCollapsed(top: true, collapsed: !topBarCollapsed);
            bottomBarButton.Click += (sender, args) => SetBarCollapsed(top: false, collapsed: !bottomBarCollapsed);
            peakButton.Click += (sender, args) =>
            {
                clock.Pause();
                clock.SeekFrame(clock.Recording.PeakFrameFor(selectedChannel));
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
            ConfigureSpeedMenu();
            ConfigureRangeMenu();
            ConfigurePaletteMenu(preferred.Palette);
            ConfigureSurfaceStyleMenu();
            ConfigureExampleMenu();
            tips.SetToolTip(openButton, "按表头坐标自动排布通道，或打开两列单通道文件。");
            tips.SetToolTip(customButton, "设置网格行列、每格的数据文件与文件内通道。");
            tips.SetToolTip(paletteButton, PaletteHelp);
            tips.SetToolTip(peakButton, "跳到所选通道绝对值最大的采样点，保留电压的正负号。");
            tips.SetToolTip(waveform, "点击或拖动波形定位，按住 Shift 拖框选量程。回放热键可在设置中修改。");
            tips.SetToolTip(channelSelector, "选择要查看波形与峰值的通道。");
            tips.SetToolTip(resetViewButton, "恢复三维图的默认角度和大小。");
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

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (refreshTimer != null && !Disposing && !IsDisposed)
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
            int topButtonWidth = topBarCollapsed ? WideButtonWidth : BarButtonWidth;
            topBarButton.SetBounds(right - topButtonWidth, topBarCollapsed ? 3 : 11,
                topButtonWidth, topBarCollapsed ? 28 : BarButtonWidth);
            settingsButton.SetBounds(topBarButton.Left - 84, 10, 74, 34);
            openButton.SetBounds(settingsButton.Left - 112, 10, 102, 34);
            customButton.SetBounds(openButton.Left - 121, 10, 111, 34);
            exampleButton.SetBounds(customButton.Left - 102, 10, 92, 34);
            paletteButton.SetBounds(exampleButton.Left - 163, 10, 153, 34);
            metadata.SetBounds(margin, HeaderHeight + 10, width, 50);

            int waveHeight = Math.Max(112, Math.Min(150, height / 7 + 15));
            int bottomY = height - 56;
            int waveY = bottomY - gap - waveHeight;
            int plotY = (topBarCollapsed ? CollapsedBarHeight : metadata.Bottom) + gap;
            int plotBottom = (bottomBarCollapsed ? height - CollapsedBarHeight : waveY) - gap;
            int plotHeight = Math.Max(0, plotBottom - plotY);
            int heatWidth = Math.Max(318, (int)((width - gap) * 0.37));
            heat.SetBounds(margin, plotY, heatWidth, plotHeight);
            int surfaceX = heat.Right + gap;
            surface.SetBounds(surfaceX, plotY, right - surfaceX, plotHeight);
            LayoutChartControls();

            waveform.SetBounds(margin, waveY, width, waveHeight);
            channelSelector.SetBounds(94, (42 - channelSelector.PreferredHeight) / 2, 133, channelSelector.PreferredHeight);
            Size peakText = TextRenderer.MeasureText(peakButton.Text, Theme.Control, Size.Empty, TextFormatFlags.NoPadding);
            int peakWidth = Math.Min(315, Math.Max(195, peakText.Width + 42));
            peakButton.SetBounds(waveform.Width - peakWidth - 12, 7, peakWidth, 28);
            rangeButton.SetBounds(peakButton.Left - 113, 7, 105, 28);

            transport.SetBounds(margin, bottomY, width - BarButtonWidth - gap, 44);
            playButton.SetBounds(7, 6, 80, 32);
            restartButton.SetBounds(playButton.Right + 6, 6, 96, 32);
            loopButton.SetBounds(transport.Width - 88, 6, 81, 32);
            speedButton.SetBounds(loopButton.Left - 78, 6, 72, 32);
            if (bottomBarCollapsed)
                bottomBarButton.SetBounds(right - WideButtonWidth, height - CollapsedBarHeight + 3,
                    WideButtonWidth, 28);
            else
                bottomBarButton.SetBounds(right - BarButtonWidth, bottomY + 6, BarButtonWidth, BarButtonWidth);
        }

        private void LayoutChartControls()
        {
            heatFullscreenButton.SetBounds(heat.Width - 12 - WideButtonWidth, 8, WideButtonWidth, 28);
            surfaceFullscreenButton.SetBounds(surface.Width - 12 - WideButtonWidth, 8, WideButtonWidth, 28);
            resetViewButton.SetBounds(surfaceFullscreenButton.Left - 96, 8, 90, 28);
            surfaceStyleButton.SetBounds(resetViewButton.Left - 118, 8, 112, 28);
            heatFrameRate.SetBounds(14, Math.Max(0, heat.Height - 10 - FrameRateBadge.BadgeHeight),
                FrameRateBadge.BadgeWidth, FrameRateBadge.BadgeHeight);
            surfaceFrameRate.SetBounds(13, Math.Max(0, surface.Height - 12 - FrameRateBadge.BadgeHeight),
                FrameRateBadge.BadgeWidth, FrameRateBadge.BadgeHeight);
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
                int topHeight = topBarCollapsed ? CollapsedBarHeight : HeaderHeight;
                g.FillRectangle(header, 0, 0, ClientSize.Width, topHeight);
                g.DrawLine(separator, 0, topHeight - 1, ClientSize.Width, topHeight - 1);
                if (bottomBarCollapsed)
                {
                    int bottomTop = ClientSize.Height - CollapsedBarHeight;
                    g.FillRectangle(header, 0, bottomTop, ClientSize.Width, CollapsedBarHeight);
                    g.DrawLine(separator, 0, bottomTop, ClientSize.Width, bottomTop);
                }
                if (!topBarCollapsed && captionWidth >= 93)
                    g.DrawLine(separator, left + 185, 18, left + 185, 36);
            }
            if (topBarCollapsed)
                return;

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

        private void ConfigureSpeedMenu()
        {
            StyleMenu(speeds);
            foreach (double rate in DashboardPreferences.Speeds)
            {
                string label = rate.ToString("0.##", CultureInfo.InvariantCulture) + "×";
                var item = new ToolStripMenuItem(label) { Tag = rate, ForeColor = Theme.Text };
                item.Click += (sender, args) =>
                {
                    SetSpeed((double)item.Tag);
                    SavePreferences();
                    UpdateViews();
                };
                speeds.Items.Add(item);
            }
            speedButton.Click += (sender, args) =>
            {
                foreach (ToolStripMenuItem item in speeds.Items)
                    item.Checked = (double)item.Tag == clock.Speed;
                speeds.Show(speedButton, new Point(0, -4), ToolStripDropDownDirection.AboveRight);
            };
        }

        private void SetSpeed(double value)
        {
            clock.SetSpeed(value);
            speedButton.Text = value.ToString("0.##", CultureInfo.InvariantCulture) + "×";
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
                Palette = selectedPalette.Name, Style = selectedSurfaceStyle,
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
            using (var dialog = new SettingsDialog(settings))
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
            if (!settings.PulseHold)
                pulsePlayback.Reset();
            surface.SetDisplayOptions(value.ShowGrid, value.ShowVertices, value.MarkMissingVertices, value.ShowContours);
            refreshCadence.SetLimit(settings.RefreshLimit);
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

        private void ConfigurePaletteMenu(string preferredName)
        {
            StyleMenu(palettes);
            palettes.ShowCheckMargin = true;
            var edit = new ToolStripMenuItem("编辑自定义配色…") { ForeColor = Theme.Text };
            edit.Click += (sender, args) => EditCustomPalette();
            customPaletteItem.ForeColor = Theme.Text;
            customPaletteItem.ImageScaling = ToolStripItemImageScaling.None;
            customPaletteItem.Click += (sender, args) =>
            {
                if (customPalette != null)
                    ApplyPalette(customPalette);
            };
            palettes.Items.AddRange(new ToolStripItem[] { edit, customPaletteItem, new ToolStripSeparator() });
            SetCustomPalette(CustomPaletteStore.Load(Application.StartupPath));
            if (customPalette != null && customPalette.Name == preferredName)
                selectedPalette = customPalette;
            foreach (ColorPreset preset in ColorPreset.All)
            {
                if (preset.Name == preferredName)
                    selectedPalette = preset;
                var item = new ToolStripMenuItem(preset.Name, PaletteSwatch(preset))
                {
                    ImageScaling = ToolStripItemImageScaling.None,
                    Tag = preset,
                    ForeColor = Theme.Text
                };
                item.Click += (sender, args) => ApplyPalette(preset);
                palettes.Items.Add(item);
            }
            palettes.Opening += (sender, args) =>
            {
                foreach (ToolStripItem item in palettes.Items)
                {
                    var option = item as ToolStripMenuItem;
                    if (option != null)
                        option.Checked = ReferenceEquals(option.Tag, selectedPalette);
                }
            };
            paletteButton.Click += (sender, args) =>
                palettes.Show(paletteButton, new Point(0, paletteButton.Height + 3));
            ApplyPalette(selectedPalette);
        }

        private void EditCustomPalette()
        {
            ColorPreset seed = customPalette ?? selectedPalette;
            using (var dialog = new CustomPaletteDialog(seed.At(0), seed.At(0.5), seed.At(1)))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
                SetCustomPalette(dialog.Preset);
                ApplyPalette(customPalette);
                bool saved = CustomPaletteStore.Save(Application.StartupPath, customPalette);
                tips.SetToolTip(paletteButton, saved ? PaletteHelp : "自定义配色可在本次运行中使用。");
            }
        }

        private void SetCustomPalette(ColorPreset preset)
        {
            customPalette = preset;
            Image previous = customPaletteItem.Image;
            customPaletteItem.Image = preset == null ? null : PaletteSwatch(preset);
            if (previous != null)
                previous.Dispose();
            customPaletteItem.Tag = preset;
            customPaletteItem.Available = preset != null;
        }

        private static Bitmap PaletteSwatch(ColorPreset preset)
        {
            var swatch = new Bitmap(28, 11);
            using (Graphics graphics = Graphics.FromImage(swatch))
                preset.DrawGradient(graphics, new Rectangle(Point.Empty, swatch.Size));
            return swatch;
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
            var singleExample = new ToolStripMenuItem("单通道静态加载样例") { ForeColor = Theme.Text };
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

        private static void StyleMenu(ContextMenuStrip menu)
        {
            menu.BackColor = Theme.Card;
            menu.ForeColor = Theme.Text;
            menu.Renderer = new ToolStripProfessionalRenderer(new MenuPalette());
        }

        private void ApplyPalette(ColorPreset preset)
        {
            selectedPalette = preset;
            paletteButton.Text = preset.Name;
            paletteButton.Preview = preset;
            paletteButton.AccessibleName = "可视化配色，" + preset.Name;
            heat.SetPalette(preset);
            surface.SetPalette(preset);
            waveform.SetPalette(preset);
            SavePreferences();
        }

        private void SetBarCollapsed(bool top, bool collapsed)
        {
            if ((top ? topBarCollapsed : bottomBarCollapsed) == collapsed)
                return;
            if (top)
                topBarCollapsed = collapsed;
            else
                bottomBarCollapsed = collapsed;
            ApplyPresentationLayout();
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

            SuspendLayout();
            try
            {
                bool entering = fullscreenView == FullscreenView.None;
                bool timingSourceChanged = (fullscreenView == FullscreenView.Heat) != (view == FullscreenView.Heat);
                fullscreenView = view;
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
                ApplyPresentationLayout();
            }
            finally
            {
                ResumeLayout(true);
            }

            if (view != FullscreenView.None)
                ActiveControl = view == FullscreenView.Heat ? (Control)heat : surface;
            else
            {
                if (windowedFocus != null && windowedFocus.CanSelect)
                    ActiveControl = windowedFocus;
                windowedFocus = null;
            }
        }

        private void ApplyPresentationLayout()
        {
            bool windowed = fullscreenView == FullscreenView.None;
            bool heatOnly = fullscreenView == FullscreenView.Heat;
            bool showTop = windowed && !topBarCollapsed;
            bool showBottom = windowed && !bottomBarCollapsed;

            SuspendLayout();
            try
            {
                topBarButton.Visible = bottomBarButton.Visible = windowed;
                settingsButton.Visible = openButton.Visible = customButton.Visible =
                    exampleButton.Visible = paletteButton.Visible = metadata.Visible = showTop;
                waveform.Visible = transport.Visible = showBottom;
                if (!showBottom)
                    waveform.SetRangeSelection(false);

                heat.Visible = windowed || heatOnly;
                surface.Visible = !heatOnly;
                heatFrameRate.Visible = heatOnly;
                surfaceFrameRate.Visible = !heatOnly;
                heat.SetBottomInset(heatOnly ? FrameRateBadge.BadgeHeight + 4 : 0);
                surface.SetExpanded(fullscreenView == FullscreenView.Surface);
                UpdateFullscreenButton(heatFullscreenButton, fullscreenView == FullscreenView.Heat, "二维热力图");
                UpdateFullscreenButton(surfaceFullscreenButton, fullscreenView == FullscreenView.Surface, "三维曲面图");

                topBarButton.Text = topBarCollapsed ? "展开上栏" : "";
                topBarButton.Symbol = topBarCollapsed ? Glyph.Chevron : Glyph.UpChevron;
                topBarButton.AccessibleName = topBarCollapsed ? "展开上栏" : "收起上栏";
                bottomBarButton.Text = bottomBarCollapsed ? "展开下栏" : "";
                bottomBarButton.Symbol = bottomBarCollapsed ? Glyph.UpChevron : Glyph.Chevron;
                bottomBarButton.AccessibleName = bottomBarCollapsed ? "展开下栏" : "收起下栏";
                tips.SetToolTip(topBarButton, topBarButton.AccessibleName);
                tips.SetToolTip(bottomBarButton, bottomBarButton.AccessibleName);
            }
            finally
            {
                ResumeLayout(true);
            }
            Invalidate();
        }

        private void UpdateFullscreenButton(ActionButton button, bool fullscreen, string name)
        {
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
            int peak = recording.PeakFrameFor(selectedChannel);
            peakButton.Text = "峰值  " + SignalFormat.Voltage(recording.VoltageAt(peak, selectedChannel)) +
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
            bool advanced = due && clock.Advance();
            if (!clock.IsPlaying)
            {
                SamplePosition? endingPosition = settings.PulseHold
                    ? (SamplePosition?)SpatialPlaybackPosition(DisplayPosition(), now) : null;
                UpdateViews(endingPosition);
                return;
            }

            UpdateFrameTiming(now);
            if (!due || (!advanced && !settings.SmoothPlayback && !settings.PulseHold))
                return;

            SamplePosition position = DisplayPosition();
            SamplePosition spatialPosition = SpatialPlaybackPosition(position, now);
            if (!advanced && !settings.SmoothPlayback && spatialPosition.Equals(lastSpatialPosition))
                return;

            // A slow 3D render must not delay or rewind the playback timeline.
            PresentTimeline(position, spatialPosition);
            if (!surface.TryQueuePlaybackFrame(spatialPosition, selectedChannel, presentSurfaceFrame))
            {
                surface.CancelPlaybackRendering();
                surface.ShowFrame(clock.Recording, spatialPosition, selectedChannel);
            }
            // Continuous high-rate callbacks can defer a pending WM_PAINT.
            if ((settings.SmoothPlayback || settings.PulseHold) && activeRefreshLimit > 60)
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
            if (activeRefreshLimit > 60 && readout.Visible)
                readout.Update();
            if (frameRate == 0)
                timingTimer.Stop();
        }

        private void PresentSurfaceFrame(SamplePosition position)
        {
            if (!IsDisposed && !Disposing && clock.IsPlaying && activeRefreshLimit != 0)
                surface.ShowFrame(clock.Recording, position, selectedChannel);
        }

        private void PresentTimeline(SamplePosition position, SamplePosition spatialPosition)
        {
            Recording recording = clock.Recording;
            lastSpatialPosition = spatialPosition;
            heat.ShowFrame(recording, spatialPosition, selectedChannel);
            waveform.ShowFrame(recording, position, selectedChannel);
            transport.ShowState(importing ? "读取中" : clock.IsPlaying ? "播放中" : clock.AtEnd ? "已播完" : "已暂停",
                clock.IsPlaying, recording.TimeAt(position), recording.Times[recording.Count - 1]);
        }

        private void UpdateViews(SamplePosition? endingPosition = null)
        {
            finalPulseTimer.Stop();
            surface.ResetPlaybackRendering(clock.IsPlaying);
            SamplePosition position = DisplayPosition();
            SamplePosition spatialPosition = endingPosition ?? position;
            if (clock.IsPlaying)
                spatialPosition = SpatialPlaybackPosition(position, Stopwatch.GetTimestamp());
            else
                pulsePlayback.Reset();
            PresentTimeline(position, spatialPosition);
            surface.ShowFrame(clock.Recording, spatialPosition, selectedChannel);
            string action = clock.IsPlaying ? "暂停" : "播放";
            if (playButton.Text != action)
            {
                playButton.Text = action;
                playButton.Symbol = clock.IsPlaying ? Glyph.Pause : Glyph.Play;
            }
            playButton.Enabled = !importing && clock.Recording.Count > 1;
            restartButton.Enabled = playButton.Enabled;
            speedButton.Enabled = playButton.Enabled;
            loopButton.Enabled = playButton.Enabled;
            openButton.Enabled = !importing;
            customButton.Enabled = !importing;
            settingsButton.Enabled = !importing;
            exampleButton.Enabled = !importing;
            waveform.Enabled = !importing;
            peakButton.Enabled = !importing;
            UpdateRefreshSchedule();
            if (endingPosition.HasValue && !spatialPosition.Equals(position))
                finalPulseTimer.Start();
        }

        private void UpdateRefreshSchedule()
        {
            bool active = clock.IsPlaying && WindowState != FormWindowState.Minimized;
            int requested = active ? refreshCadence.Limit : 0;
            if (requested == activeRefreshLimit)
                return;
            activeRefreshLimit = requested;
            refreshCadence.Reset();
            surface.CancelPlaybackRendering();
            highRateWakeup.Stop();
            refreshTimer.Stop();
            if (active && (requested <= 60 || !highRateWakeup.Start(requested)))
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
            using (var dialog = new CustomGridDialog(automaticRecording, customInputs, clock.Recording.IsCustom))
            {
                DialogResult result = dialog.ShowDialog(this);
                if (result == DialogResult.OK)
                {
                    customInputs = dialog.Inputs;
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
            bool resume = clock.IsPlaying;
            clock.Pause();
            UpdateViews();
            string path;
            using (OpenFileDialog dialog = CreateSignalFileDialog("打开电压数据"))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    if (resume && !clock.AtEnd)
                        clock.Play();
                    UpdateViews();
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
                recording = await Task.Run(() => Recording.LoadFile(path));
            }
            catch (Exception ex)
            {
                if (IsDisposed || Disposing)
                    return;
                MessageBox.Show(this, ex.Message, "无法读取数据", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                importing = false;
                if (resume && !clock.AtEnd)
                    clock.Play();
                UpdateViews();
                return;
            }
            if (IsDisposed || Disposing)
                return;
            importing = false;
            ApplyRecording(recording);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                refreshTimer.Dispose();
                timingTimer.Dispose();
                finalPulseTimer.Dispose();
                highRateWakeup.Dispose();
                speeds.Dispose();
                voltageRanges.Dispose();
                examples.Dispose();
                surfaceStyles.Dispose();
                foreach (ToolStripItem item in palettes.Items)
                {
                    if (item.Image != null)
                        item.Image.Dispose();
                }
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
            Theme.Label(g, "速度", Theme.Caption, Theme.Muted, new Rectangle(Width - 217, 0, 39, Height),
                TextFormatFlags.Right);
        }
    }
}
