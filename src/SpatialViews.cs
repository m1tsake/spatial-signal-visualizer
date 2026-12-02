using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SpaceSignal
{
    internal abstract class SignalCanvas : BufferedCanvas
    {
        private VoltageScale manualScale;
        private int visualVersion;
        private int drawnVisualVersion = -1;
        private SamplePosition drawnPosition;

        public event Action FrameDrawn;

        protected Recording Recording { get; private set; }
        protected SamplePosition Position { get; private set; }
        protected int SelectedChannel { get; private set; }
        protected ColorPreset Palette { get; private set; }
        protected bool HasMultipleCells
        {
            get { return Recording != null && (Recording.Columns > 1 || Recording.Rows > 1); }
        }
        protected VoltageScale DisplayScale
        {
            get { return manualScale ?? (Recording == null ? null : Recording.Scale); }
        }

        protected SignalCanvas()
        {
            Palette = ColorPreset.All[0];
        }

        public void ShowFrame(Recording recording, int frame, int channel)
        {
            ShowFrame(recording, new SamplePosition(frame), channel);
        }

        public void ShowFrame(Recording recording, SamplePosition position, int channel)
        {
            bool changedRecording = Recording != recording;
            bool changedChannel = SelectedChannel != channel;
            if (!changedRecording && !changedChannel && Position.Equals(position))
                return;
            Recording = recording;
            Position = position;
            SelectedChannel = channel;
            if (changedRecording || changedChannel)
                MarkVisualChange();
            if (changedRecording)
                OnRecordingChanged();
            else if (changedChannel)
                OnChannelChanged();
            Invalidate();
        }

        public void SetPalette(ColorPreset palette)
        {
            if (Palette == palette)
                return;
            Palette = palette;
            MarkVisualChange();
            OnPaletteChanged();
            Invalidate();
        }

        public void SetDisplayScale(VoltageScale scale)
        {
            if (manualScale == scale)
                return;
            manualScale = scale;
            MarkVisualChange();
            OnScaleChanged();
            Invalidate();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            MarkVisualChange();
            base.OnSizeChanged(e);
        }

        protected void MarkVisualChange()
        {
            visualVersion++;
        }

        protected void ReportDrawnFrame()
        {
            if (drawnVisualVersion == visualVersion && drawnPosition.Equals(Position))
                return;
            drawnVisualVersion = visualVersion;
            drawnPosition = Position;
            if (FrameDrawn != null)
                FrameDrawn();
        }

        protected static void CachedLabel(Graphics g, string text, Font font, Color ink, Rectangle bounds,
            StringAlignment alignment = StringAlignment.Near)
        {
            using (var brush = new SolidBrush(ink))
            using (var format = new StringFormat(StringFormatFlags.NoWrap))
            {
                format.Alignment = alignment;
                format.LineAlignment = StringAlignment.Center;
                format.Trimming = StringTrimming.EllipsisCharacter;
                g.DrawString(text, font, brush, bounds, format);
            }
        }

        protected static int GridLabelCell(int label, int labelCount, int cellCount)
        {
            // Spread thinned labels across the full axis so the endpoints show the grid extent.
            return labelCount == 1 ? 0 : (int)Math.Round(label * (cellCount - 1) / (double)(labelCount - 1));
        }

        protected virtual void OnRecordingChanged() { }
        protected virtual void OnChannelChanged() { }
        protected virtual void OnPaletteChanged() { }
        protected virtual void OnScaleChanged() { }
    }

    internal sealed class HeatView : SignalCanvas
    {
        private const int RasterTileThreshold = 64;
        private const int HeaderReadingLeft = 108;
        private const int HeaderButtonInset = 118;
        private static readonly long MaximumPaintDelay = Stopwatch.Frequency / 50;
        private static readonly Color EmptyReadingInk = Theme.EmptyChannelText(Theme.Card);
        private Rectangle grid;
        private Rectangle[] tiles = new Rectangle[0];
        private Bitmap backdrop;
        private Bitmap gridImage;
        private int[] gridPixels;
        private double[] gridValues;
        private Color[] gridColors;
        private SamplePosition? rasterPosition;
        private bool hasTileLabels;
        private Font readingFont;
        private int readingFontSize;
        private bool compactGrid;
        private Color emptyTileInk;
        private int hoveredChannel = -1;
        private int bottomInset;
        private long lastGridPaint;

        public event Action<int> ChannelSelected;

        public HeatView()
        {
            AccessibleName = "二维热力图";
            AccessibleDescription = "点击网格中的测点查看该通道的波形。";
            AccessibleRole = AccessibleRole.Graphic;
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
        }

        public void PaintOverdueFrame(long now)
        {
            if (Visible && IsHandleCreated && now - lastGridPaint >= MaximumPaintDelay)
                Update();
        }

        public void SetBottomInset(int pixels)
        {
            if (bottomInset == pixels)
                return;
            bottomInset = pixels;
            ClearGridLayout();
            MarkVisualChange();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Prepare(g);
            if (Width < 1 || Height < 1)
                return;
            if (backdrop == null)
            {
                backdrop = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
                using (Graphics background = Graphics.FromImage(backdrop))
                    DrawBackdrop(background);
            }
            g.DrawImageUnscaled(backdrop, Point.Empty);
            if (grid.IsEmpty)
            {
                lastGridPaint = Stopwatch.GetTimestamp();
                return;
            }

            bool multipleCells = HasMultipleCells;
            bool gridInClip = e.ClipRectangle.IntersectsWith(grid);
            if (gridInClip)
            {
                lastGridPaint = Stopwatch.GetTimestamp();
                if (tiles.Length >= RasterTileThreshold)
                {
                    DrawGridImage(g);
                }
                else
                {
                    VoltageScale scale = DisplayScale;
                    using (var brush = new SolidBrush(Theme.Plot))
                    {
                        for (int index = 0; index < tiles.Length; index++)
                        {
                            double value = Recording.VoltageAt(Position, index);
                            brush.Color = Palette.At(scale.Unit(value));
                            g.FillRectangle(brush, TileFill(tiles[index]));
                            if (hasTileLabels)
                            {
                                gridValues[index] = value;
                                gridColors[index] = brush.Color;
                            }
                        }
                    }
                }
                if (hasTileLabels)
                {
                    // TextRenderer normally acquires and releases a GDI context for each label.
                    using (var text = new TileTextContext(g))
                    {
                        for (int index = 0; index < tiles.Length; index++)
                        {
                            if (e.ClipRectangle.IntersectsWith(tiles[index]))
                                DrawTileReading(text, index, gridValues[index], gridColors[index], multipleCells);
                        }
                    }
                }
            }
            if (multipleCells && SelectedChannel >= 0 && SelectedChannel < tiles.Length &&
                e.ClipRectangle.IntersectsWith(Rectangle.Inflate(tiles[SelectedChannel], 3, 3)))
            {
                Color heat = Palette.At(DisplayScale.Unit(Recording.VoltageAt(Position, SelectedChannel)));
                DrawTileSelection(g, tiles[SelectedChannel], heat);
            }
            if (compactGrid && e.ClipRectangle.IntersectsWith(CompactReadingBounds))
                DrawCompactReading(g);
            if (gridInClip)
                ReportDrawnFrame();
        }

        private void DrawGridImage(Graphics graphics)
        {
            var bounds = new Rectangle(Point.Empty, grid.Size);
            if (gridImage == null)
            {
                gridImage = new Bitmap(grid.Width, grid.Height, PixelFormat.Format32bppPArgb);
                gridPixels = new int[grid.Width * grid.Height];
            }
            if (!rasterPosition.HasValue || !rasterPosition.Value.Equals(Position))
            {
                VoltageScale scale = DisplayScale;
                int inputChannels = Recording.InputChannelCount;
                Color zeroColor = Palette.At(scale.Unit(0));
                for (int index = 0; index < tiles.Length; index++)
                {
                    bool hasInput = index < inputChannels;
                    double value = hasInput ? Recording.VoltageAt(Position, index) : 0;
                    Color color = hasInput ? Palette.At(scale.Unit(value)) : zeroColor;
                    if (hasTileLabels)
                    {
                        gridValues[index] = value;
                        gridColors[index] = color;
                    }
                    // Tile geometry stays fixed for this bitmap; untouched separators remain transparent.
                    int argb = color.ToArgb();
                    Rectangle fill = TileFill(tiles[index]);
                    int start = (fill.Top - grid.Top) * grid.Width + fill.Left - grid.Left;
                    for (int row = 0; row < fill.Height; row++, start += grid.Width)
                    {
                        int end = start + fill.Width;
                        for (int pixel = start; pixel < end; pixel++)
                            gridPixels[pixel] = argb;
                    }
                }
                BitmapData bitmap = gridImage.LockBits(bounds, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    if (bitmap.Stride == grid.Width * sizeof(int))
                        Marshal.Copy(gridPixels, 0, bitmap.Scan0, gridPixels.Length);
                    else
                    {
                        for (int row = 0; row < grid.Height; row++)
                            Marshal.Copy(gridPixels, row * grid.Width, IntPtr.Add(bitmap.Scan0, row * bitmap.Stride), grid.Width);
                    }
                }
                finally
                {
                    gridImage.UnlockBits(bitmap);
                }
                rasterPosition = Position;
            }
            graphics.DrawImageUnscaled(gridImage, grid.Location);
        }

        private void DrawBackdrop(Graphics g)
        {
            g.Clear(BackColor);
            Theme.Prepare(g);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            Theme.Box(g, ClientRectangle, 4, Theme.Card, Theme.Line);
            CachedLabel(g, "二维热力图", Theme.Heading, Theme.Text, new Rectangle(16, 6, 88, 32));
            grid = Rectangle.Empty;
            compactGrid = false;
            Rectangle plot = new Rectangle(10, 43, Width - 20, Height - 53 - bottomInset);
            if (Recording == null || plot.Width < 140 || plot.Height < 94)
                return;

            Theme.Box(g, plot, 3, Theme.Plot, Theme.Line);
            int legendWidth = plot.Width < 350 ? 84 : 105;
            int gridWidth = plot.Width - legendWidth;
            double pitch = Math.Min((gridWidth - 46) / (double)Recording.Columns,
                (plot.Height - 58) / (double)Recording.Rows);
            if (pitch < 1)
            {
                CachedLabel(g, "放大窗口查看网格", Theme.Caption, Theme.Muted, plot, StringAlignment.Center);
                return;
            }

            // Keep whole-pixel tiles in roomy layouts. Dense layouts distribute the leftover pixels across the grid.
            if (pitch >= 16)
                pitch = Math.Floor(pitch);
            int pixelWidth = (int)Math.Round(pitch * Recording.Columns);
            int pixelHeight = (int)Math.Round(pitch * Recording.Rows);
            compactGrid = HasMultipleCells && pitch < 62;
            hasTileLabels = HasMultipleCells
                ? pitch >= 34 || (pitch >= 20 && Recording.InputChannelCount < Recording.Channels.Length)
                : pitch >= 55;
            if (hasTileLabels)
            {
                gridValues = new double[Recording.Channels.Length];
                gridColors = new Color[Recording.Channels.Length];
            }
            if (Recording.InputChannelCount < Recording.Channels.Length)
                emptyTileInk = Theme.EmptyChannelText(Palette.At(DisplayScale.Unit(0)));
            grid = new Rectangle(
                plot.Left + (gridWidth - pixelWidth) / 2 + 8,
                plot.Top + (plot.Height - pixelHeight) / 2 - 3, pixelWidth, pixelHeight);

            tiles = new Rectangle[Recording.Channels.Length];
            for (int index = 0; index < tiles.Length; index++)
            {
                SensorPosition channel = Recording.Channels[index];
                tiles[index] = Rectangle.FromLTRB(ColumnEdge(channel.Column), RowEdge(channel.Row),
                    ColumnEdge(channel.Column + 1), RowEdge(channel.Row + 1));
            }
            using (var background = new SolidBrush(Theme.Background))
            using (var border = new Pen(Theme.Axis))
            {
                g.FillRectangle(background, grid);
                g.DrawRectangle(border, grid.X - 1, grid.Y - 1, grid.Width + 1, grid.Height + 1);
            }

            int columnInterval = (int)Math.Ceiling(34 / pitch);
            int columnLabels = (Recording.Columns - 1) / columnInterval + 1;
            for (int label = 0; label < columnLabels; label++)
            {
                int col = GridLabelCell(label, columnLabels, Recording.Columns);
                int x = (ColumnEdge(col) + ColumnEdge(col + 1)) / 2;
                CachedLabel(g, "X" + (col + 1), Theme.Tick, Theme.Muted,
                    new Rectangle(x - 18, grid.Bottom + 8, 36, 16), StringAlignment.Center);
            }
            int rowInterval = (int)Math.Ceiling(16 / pitch);
            int rowLabels = (Recording.Rows - 1) / rowInterval + 1;
            for (int label = 0; label < rowLabels; label++)
            {
                int row = GridLabelCell(label, rowLabels, Recording.Rows);
                int y = (RowEdge(row) + RowEdge(row + 1)) / 2;
                CachedLabel(g, "Y" + (row + 1), Theme.Tick, Theme.Muted,
                    new Rectangle(grid.X - 41, y - 8, 31, 16), StringAlignment.Far);
            }

            int legendMinimum = Math.Min(150, plot.Height - 54);
            int legendHeight = Math.Max(legendMinimum, grid.Height - 24);
            int legendTop = grid.Height - 24 >= legendMinimum
                ? grid.Top + 20 : plot.Top + (plot.Height - legendHeight) / 2 + 4;
            int legendLeft = Math.Min(plot.Right - legendWidth + 6, grid.Right + 28);
            DrawLegend(g, new Rectangle(legendLeft, legendTop, 13, legendHeight));
        }

        private int ColumnEdge(int column)
        {
            // Round the boundary up to match ChannelUnder's division at every pixel.
            return grid.Left + (column * grid.Width + Recording.Columns - 1) / Recording.Columns;
        }

        private int RowEdge(int row)
        {
            return grid.Top + (row * grid.Height + Recording.Rows - 1) / Recording.Rows;
        }

        private static Rectangle TileFill(Rectangle tile)
        {
            return Math.Min(tile.Width, tile.Height) >= 5 ? Rectangle.Inflate(tile, -1, -1) : tile;
        }

        private void DrawTileReading(IDeviceContext text, int channel, double value, Color heat, bool multipleCells)
        {
            Rectangle tile = tiles[channel];
            int size = Math.Min(tile.Width, tile.Height);
            Color? textColor = channel >= Recording.InputChannelCount ? emptyTileInk : (Color?)null;

            if (multipleCells)
            {
                if (size < 34)
                {
                    if (size >= 20 && textColor.HasValue)
                        Theme.Label(text, "0", Theme.Tick, textColor.Value, TileFill(tile), TextFormatFlags.HorizontalCenter);
                    return;
                }
                Color ink = textColor ?? Theme.OverHeat(heat);
                if (tile.Width >= 62)
                {
                    Theme.Label(text, Recording.Channels[channel].Name, Theme.Tick, ink,
                        new Rectangle(tile.Left + 8, tile.Top + 5, tile.Width - 16, 16));
                }
                double absolute = Math.Abs(value);
                string label = value.ToString(absolute < 100000 && (absolute >= 0.005 || absolute == 0)
                    ? "0.00" : "0.0E+0", CultureInfo.InvariantCulture);
                Font font = tile.Width >= 96 ? Theme.Number : tile.Width >= 64 ? Theme.NumberSmall : Theme.Tick;
                Theme.Label(text, label, font, ink,
                    new Rectangle(tile.X + 2, tile.Y + (tile.Width >= 62 ? 10 : 0), tile.Width - 4, tile.Height - 10),
                    TextFormatFlags.HorizontalCenter);
                return;
            }

            if (tile.Width < 45 || tile.Height < 55)
                return;
            Color readingInk = textColor ?? Theme.OverHeat(heat);
            int left = tile.Width > 130 ? 15 : 6;
            Theme.Label(text, Recording.Channels[channel].Name, Theme.Tick, readingInk,
                new Rectangle(tile.Left + left, tile.Top + 8, tile.Width - left * 2, 20));
            string reading = SignalFormat.Voltage(value);
            int fontSize = Math.Max(13, Math.Min(50, (tile.Width - 12) * 7 / Math.Max(24, reading.Length * 5)));
            if (readingFont == null || readingFontSize != fontSize)
            {
                if (readingFont != null)
                    readingFont.Dispose();
                readingFont = new Font("Consolas", fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
                readingFontSize = fontSize;
            }
            Theme.Label(text, reading, readingFont, readingInk,
                new Rectangle(tile.X + 3, tile.Y + tile.Height / 2 - fontSize / 2 - 6, tile.Width - 6, fontSize + 5),
                TextFormatFlags.HorizontalCenter);
            Theme.Label(text, "V", Theme.NumberSmall, readingInk,
                new Rectangle(tile.X, tile.Y + tile.Height / 2 + fontSize / 2 - 1, tile.Width, 22),
                TextFormatFlags.HorizontalCenter);
        }

        private static void DrawTileSelection(Graphics g, Rectangle tile, Color heat)
        {
            int size = Math.Min(tile.Width, tile.Height);
            if (size >= 12)
            {
                using (var outer = new Pen(Theme.Card, 1.5f))
                using (var inner = new Pen(Theme.AccentDark, 1.5f))
                {
                    g.DrawRectangle(outer, Rectangle.Inflate(tile, -2, -2));
                    g.DrawRectangle(inner, Rectangle.Inflate(tile, -4, -4));
                }
            }
            else if (size >= 5)
            {
                using (var outline = new Pen(Theme.OverHeat(heat)))
                    g.DrawRectangle(outline, Rectangle.Inflate(tile, -1, -1));
            }
            else
            {
                using (var outer = new Pen(Theme.Card))
                using (var inner = new Pen(Theme.AccentDark))
                {
                    g.DrawRectangle(outer, Rectangle.Inflate(tile, 2, 2));
                    g.DrawRectangle(inner, Rectangle.Inflate(tile, 1, 1));
                }
            }
        }

        private Rectangle CompactReadingBounds
        {
            get
            {
                int readingWidth = Math.Max(0, Width - HeaderReadingLeft - HeaderButtonInset);
                return new Rectangle(HeaderReadingLeft, 6, readingWidth, 32);
            }
        }

        private void DrawCompactReading(Graphics g)
        {
            int index = hoveredChannel >= 0 ? hoveredChannel : SelectedChannel;
            if (index < 0 || index >= Recording.Channels.Length)
                return;
            SensorPosition sensor = Recording.Channels[index];
            string coordinates = string.Format(CultureInfo.InvariantCulture, "X{0}Y{1}",
                sensor.Column + 1, sensor.Row + 1);
            double voltage = Recording.VoltageAt(Position, index);
            string reading = SignalFormat.Voltage(voltage) + " V";
            Color ink = index >= Recording.InputChannelCount ? EmptyReadingInk : Theme.Muted;
            Rectangle bounds = CompactReadingBounds;
            if (bounds.Width >= 156)
            {
                Theme.Label(g, coordinates + "  " + reading, Theme.Tick, ink, bounds, TextFormatFlags.Right);
                return;
            }

            if (reading.Length > 12 && bounds.Width < 106)
                reading = voltage.ToString("G4", CultureInfo.InvariantCulture) + " V";
            bounds.Height /= 2;
            Theme.Label(g, coordinates, Theme.Tick, ink, bounds, TextFormatFlags.Right);
            bounds.Offset(0, bounds.Height);
            Theme.Label(g, reading, Theme.Tick, ink, bounds, TextFormatFlags.Right);
        }

        protected override void OnRecordingChanged() { ClearGridLayout(); }
        protected override void OnPaletteChanged() { ClearBackdrop(); }
        protected override void OnScaleChanged() { ClearBackdrop(); }

        protected override void OnSizeChanged(EventArgs e)
        {
            ClearGridLayout();
            base.OnSizeChanged(e);
        }

        private void ClearGridLayout()
        {
            grid = Rectangle.Empty;
            hoveredChannel = -1;
            ClearBackdrop();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ClearBackdrop();
                if (readingFont != null)
                {
                    readingFont.Dispose();
                    readingFont = null;
                }
            }
            base.Dispose(disposing);
        }

        private void ClearBackdrop()
        {
            if (gridImage != null)
            {
                gridImage.Dispose();
                gridImage = null;
                gridPixels = null;
                rasterPosition = null;
            }
            gridValues = null;
            gridColors = null;
            if (backdrop == null)
                return;
            backdrop.Dispose();
            backdrop = null;
        }

        private int ChannelUnder(Point location)
        {
            if (!HasMultipleCells || !grid.Contains(location))
                return -1;
            int column = (location.X - grid.X) * Recording.Columns / grid.Width;
            int row = (location.Y - grid.Y) * Recording.Rows / grid.Height;
            return Recording.ChannelAt(column, row);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            SetHoveredChannel(ChannelUnder(e.Location));
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            SetHoveredChannel(-1);
        }

        private void SetHoveredChannel(int channel)
        {
            Cursor = channel >= 0 ? Cursors.Hand : Cursors.Default;
            if (hoveredChannel == channel)
                return;
            hoveredChannel = channel;
            if (compactGrid)
                Invalidate(CompactReadingBounds);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !grid.Contains(e.Location))
                return;
            Focus();
            int channel = ChannelUnder(e.Location);
            if (channel >= 0 && ChannelSelected != null)
                ChannelSelected(channel);
        }

        private void DrawLegend(Graphics g, Rectangle bar)
        {
            VoltageScale scale = DisplayScale;
            CachedLabel(g, "电压 / V", Theme.Caption, Theme.Muted,
                new Rectangle(bar.X - 1, bar.Y - 24, 83, 18));
            Palette.DrawGradient(g, bar, true);

            using (var pen = new Pen(Theme.Axis))
            {
                g.DrawRectangle(pen, bar);
                int intervals = bar.Height >= 88 ? 4 : 2;
                for (int row = 0; row <= intervals; row++)
                {
                    double fraction = 1 - row / (double)intervals;
                    int y = bar.Top + bar.Height * row / intervals;
                    g.DrawLine(pen, bar.Right + 1, y, bar.Right + 5, y);
                    CachedLabel(g, SignalFormat.VoltageTick(scale.Value(fraction), scale),
                        Theme.Tick, Theme.Text, new Rectangle(bar.Right + 8, y - 9, 62, 18));
                }
            }
        }

        private sealed class TileTextContext : IDeviceContext
        {
            private readonly Graphics graphics;
            private readonly IntPtr handle;

            public TileTextContext(Graphics graphics)
            {
                this.graphics = graphics;
                handle = graphics.GetHdc();
            }

            public IntPtr GetHdc() { return handle; }
            public void ReleaseHdc() { }
            public void Dispose() { graphics.ReleaseHdc(handle); }
        }
    }

    internal sealed class SurfaceView : SignalCanvas
    {
        private const int PlaybackPerformanceThreshold = 400;
        private const double DefaultAzimuth = 35;
        private const double DefaultTilt = 29;
        private readonly Timer cameraTimer;
        private readonly BackgroundSurfaceRenderer backgroundRenderer;
        private readonly List<SurfaceFace> columnFaces = new List<SurfaceFace>();
        private readonly PointF[] columnPoints = new PointF[4];
        private static readonly Comparison<SurfaceFace> FaceOrder = (left, right) => left.Depth.CompareTo(right.Depth);
        private double azimuth;
        private double tilt;
        private double zoom;
        private double panX;
        private double panY;
        private Point dragOrigin;
        private MouseButtons dragButton;
        private long cameraInterval = Stopwatch.Frequency / 30;
        private long lastCameraRefresh;
        private bool cameraPaintPending;
        private bool expanded;
        private bool playbackActive;
        private bool sceneDirty = true;
        private double[] voltageLevels = new double[0];
        private Rectangle plot;
        private Rectangle meshBounds;
        private Projection projection;
        private Bitmap sceneBackdrop;
        private Bitmap sceneOverlay;
        private SurfaceMesh mesh;
        private SurfaceDisplayOptions displayOptions = new SurfaceDisplayOptions(true, true, false);
        private SurfaceStyle renderStyle = SurfaceStyle.Faceted;

        public SurfaceView()
        {
            cameraTimer = new Timer();
            cameraTimer.Tick += (sender, args) => RefreshCameraWhenDue();
            backgroundRenderer = new BackgroundSurfaceRenderer(this);
            AccessibleName = "三维曲面图";
            AccessibleDescription = "左键拖动旋转，右键或中键拖动平移，滚轮以指针为锚点缩放。";
            AccessibleRole = AccessibleRole.Graphic;
            SetStyle(ControlStyles.Selectable, true);
            ResetView();
        }

        public void ResetView()
        {
            CancelPlaybackRendering();
            azimuth = StartingAzimuth(Recording);
            tilt = DefaultTilt;
            zoom = 1;
            panX = 0;
            panY = 0;
            cameraTimer.Stop();
            lastCameraRefresh = 0;
            cameraPaintPending = true;
            MarkSceneDirty();
            Invalidate();
        }

        private static double StartingAzimuth(Recording recording)
        {
            if (recording == null)
                return DefaultAzimuth;
            double shift = 20 * Math.Log(recording.Rows / (double)recording.Columns, 4);
            return DefaultAzimuth + Math.Max(-20, Math.Min(20, shift));
        }

        public void SetInteractionRefreshLimit(int framesPerSecond)
        {
            cameraInterval = framesPerSecond > 0
                ? (Stopwatch.Frequency + framesPerSecond - 1L) / framesPerSecond : 0;
            if (cameraTimer.Enabled)
                RefreshCameraWhenDue();
        }

        public void SetExpanded(bool value)
        {
            if (expanded == value)
                return;
            CancelPlaybackRendering();
            expanded = value;
            MarkSceneDirty();
            Invalidate();
        }

        public void SetDisplayOptions(bool showGrid, bool showVertices, bool markMissingVertices, bool showContours = false)
        {
            if (displayOptions.ShowGrid == showGrid && displayOptions.ShowVertices == showVertices &&
                displayOptions.MarkMissingVertices == markMissingVertices && displayOptions.ShowContours == showContours)
                return;
            CancelPlaybackRendering();
            MarkSceneDirty();
            displayOptions = new SurfaceDisplayOptions(showGrid, showVertices, markMissingVertices, showContours);
            Invalidate();
        }

        public void SetRenderStyle(SurfaceStyle style)
        {
            if (renderStyle == style)
                return;
            CancelPlaybackRendering();
            renderStyle = style;
            MarkVisualChange();
            Invalidate();
        }

        public bool TryQueuePlaybackFrame(SamplePosition position, int channel, Action<SamplePosition> present)
        {
            if (!Visible || Recording == null || projection == null || sceneDirty || cameraTimer.Enabled ||
                dragButton != MouseButtons.None || channel != SelectedChannel || renderStyle == SurfaceStyle.Columns)
                return false;

            int channels = Recording.Channels.Length;
            if (channels < 64 && (renderStyle != SurfaceStyle.Mountain || channels < 2))
                return false;

            return backgroundRenderer.TryQueue(Recording, position, channel, Palette, projection, renderStyle,
                meshBounds, RenderOptions, present);
        }

        private bool UsePlaybackPerformance
        {
            get
            {
                return playbackActive && renderStyle == SurfaceStyle.Mountain && Recording != null &&
                    Recording.Columns * Recording.Rows > PlaybackPerformanceThreshold;
            }
        }

        private SurfaceDisplayOptions RenderOptions
        {
            get
            {
                return UsePlaybackPerformance
                    ? new SurfaceDisplayOptions(displayOptions.ShowGrid, displayOptions.ShowVertices,
                        displayOptions.MarkMissingVertices, displayOptions.ShowContours, playbackPerformance: true)
                    : displayOptions;
            }
        }

        public void ResetPlaybackRendering(bool playing)
        {
            CancelPlaybackRendering();
            bool usedPerformance = UsePlaybackPerformance;
            playbackActive = playing;
            if (usedPerformance != UsePlaybackPerformance)
            {
                MarkVisualChange();
                Invalidate();
            }
        }

        public void CancelPlaybackRendering()
        {
            if (backgroundRenderer != null)
                backgroundRenderer.Cancel();
        }

        protected override void OnRecordingChanged()
        {
            voltageLevels = AxisLevels(DisplayScale);
            if (mesh != null)
                mesh.Dispose();
            mesh = new SurfaceMesh(Recording);
            ResetView();
        }

        protected override void OnScaleChanged()
        {
            CancelPlaybackRendering();
            voltageLevels = DisplayScale == null ? new double[0] : AxisLevels(DisplayScale);
            sceneDirty = true;
        }

        protected override void OnChannelChanged()
        {
            CancelPlaybackRendering();
        }

        protected override void OnPaletteChanged()
        {
            CancelPlaybackRendering();
            if (expanded)
                sceneDirty = true;
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            CancelPlaybackRendering();
            sceneDirty = true;
            plot = GetPlot();
            base.OnSizeChanged(e);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            if (!Visible)
                CancelPlaybackRendering();
            base.OnVisibleChanged(e);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            CancelPlaybackRendering();
            base.OnHandleDestroyed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (cameraTimer != null)
                    cameraTimer.Dispose();
                if (backgroundRenderer != null)
                    backgroundRenderer.Dispose();
                if (mesh != null)
                {
                    mesh.Dispose();
                    mesh = null;
                }
                ReleaseScene();
            }
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 1 || Height < 1)
                return;
            if (sceneDirty)
                RefreshScene();
            Graphics g = e.Graphics;
            g.DrawImageUnscaled(sceneBackdrop, Point.Empty);
            if (projection == null)
            {
                cameraPaintPending = false;
                return;
            }

            if (!backgroundRenderer.TryDraw(g, Position, SelectedChannel))
            {
                Theme.Prepare(g);
                GraphicsState state = g.Save();
                g.SetClip(Rectangle.Inflate(plot, -2, -2));
                if (renderStyle == SurfaceStyle.Columns ||
                    (renderStyle == SurfaceStyle.Faceted && !HasMultipleCells))
                    DrawCells(g, projection);
                else if (meshBounds.Width > 0 && meshBounds.Height > 0)
                    mesh.Draw(g, Position, SelectedChannel, Palette, projection, renderStyle, meshBounds, RenderOptions);
                g.Restore(state);
            }
            g.DrawImageUnscaled(sceneOverlay, Point.Empty);
            if (!e.ClipRectangle.IntersectsWith(plot))
                return;
            cameraPaintPending = false;
            ReportDrawnFrame();
        }

        private void MarkSceneDirty()
        {
            sceneDirty = true;
            MarkVisualChange();
        }

        private Rectangle GetPlot()
        {
            return new Rectangle(1, 42, Math.Max(0, Width - 2), Math.Max(0, Height - 43));
        }

        private Rectangle GetScene()
        {
            int horizontalPadding = Math.Min(75, Math.Max(48, plot.Width / 13));
            int verticalPadding = Math.Max(24, plot.Height / 12);
            return new Rectangle(plot.X + horizontalPadding, plot.Y + verticalPadding,
                plot.Width - 2 * horizontalPadding, plot.Height - 2 * verticalPadding - 8);
        }

        private void RefreshScene()
        {
            if (sceneBackdrop == null || sceneBackdrop.Size != ClientSize)
            {
                ReleaseScene();
                sceneBackdrop = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
                sceneOverlay = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
            }

            plot = GetPlot();
            bool hasPlot = plot.Width >= 110 && plot.Height >= 100;
            projection = hasPlot && Recording != null
                ? new Projection(GetScene(), Recording, DisplayScale, azimuth, tilt, zoom, panX, panY)
                : null;
            meshBounds = projection == null ? Rectangle.Empty : projection.MeshBounds(Rectangle.Inflate(plot, -2, -2));
            using (Graphics back = Graphics.FromImage(sceneBackdrop))
            {
                back.Clear(BackColor);
                Theme.Prepare(back);
                back.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                Theme.Box(back, ClientRectangle, 4, Theme.Card, Theme.Line);
                CachedLabel(back, "三维曲面图", Theme.Heading, Theme.Text, new Rectangle(16, 6, 192, 32));
                if (hasPlot)
                {
                    using (var fill = new LinearGradientBrush(plot, Theme.Scene, Theme.Hex(0x2C312F), LinearGradientMode.Vertical))
                        back.FillRectangle(fill, plot);
                }
                if (projection != null)
                {
                    back.SetClip(Rectangle.Inflate(plot, -2, -2));
                    DrawAxes(back, projection);
                }
            }

            using (Graphics overlay = Graphics.FromImage(sceneOverlay))
            {
                overlay.Clear(Color.Transparent);
                if (projection != null)
                {
                    Theme.Prepare(overlay);
                    overlay.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    overlay.SetClip(Rectangle.Inflate(plot, -2, -2));
                    DrawAxisLabels(overlay, projection);
                    if (expanded)
                        DrawExpandedLegend(overlay);
                    var guide = new Rectangle(plot.Right - 246, plot.Bottom - 34, 234, 23);
                    Theme.Box(overlay, guide, 3, Theme.Scene, Theme.SceneGrid);
                    CachedLabel(overlay, "左拖旋转  ·  右拖平移  ·  滚轮缩放", Theme.Caption, Theme.SceneText,
                        guide, StringAlignment.Center);
                }
            }
            sceneDirty = false;
        }

        private void ReleaseScene()
        {
            if (sceneBackdrop != null)
            {
                sceneBackdrop.Dispose();
                sceneBackdrop = null;
            }
            if (sceneOverlay != null)
            {
                sceneOverlay.Dispose();
                sceneOverlay = null;
            }
        }

        private void DrawAxes(Graphics g, Projection camera)
        {
            double x = camera.HalfX;
            double y = camera.HalfY;
            double outerX = camera.FloorHalfX;
            double outerY = camera.FloorHalfY;
            PointF[] floor = FloorCorners(camera, outerX, outerY);
            using (var fill = new SolidBrush(Theme.SceneFloor))
            using (var reference = new Pen(Theme.SceneGrid))
            using (var axis = new Pen(Theme.SceneAxis))
            using (var back = new Pen(Theme.Hex(0x6F7A72)) { DashStyle = DashStyle.Dash })
            {
                g.FillPolygon(fill, floor);
                if (!displayOptions.ShowGrid)
                    return;
                for (double column = Math.Ceiling(-outerX * 2) / 2; column < outerX; column += 0.5)
                    g.DrawLine(reference, camera.Point(column, -outerY, 0), camera.Point(column, outerY, 0));
                for (double row = Math.Ceiling(-outerY * 2) / 2; row < outerY; row += 0.5)
                    g.DrawLine(reference, camera.Point(-outerX, row, 0), camera.Point(outerX, row, 0));
                g.DrawPolygon(reference, floor);
                g.DrawPolygon(axis, FloorCorners(camera, x, y));

                for (int index = 1; index < Recording.Columns; index++)
                {
                    double column = index - x;
                    g.DrawLine(axis, camera.Point(column, -y, 0), camera.Point(column, y, 0));
                }
                for (int index = 1; index < Recording.Rows; index++)
                {
                    double row = index - y;
                    g.DrawLine(axis, camera.Point(-x, row, 0), camera.Point(x, row, 0));
                }

                foreach (double voltage in voltageLevels)
                {
                    double z = camera.Height(voltage);
                    if (z == 0)
                        continue;
                    PointF far = camera.Point(-camera.FrontX, -camera.FrontY, z);
                    g.DrawLine(back, camera.Point(camera.FrontX, -camera.FrontY, z), far);
                    g.DrawLine(back, far, camera.Point(-camera.FrontX, camera.FrontY, z));
                }
            }
        }

        private static PointF[] FloorCorners(Projection camera, double halfX, double halfY)
        {
            return new[]
            {
                camera.Point(-halfX, -halfY, 0), camera.Point(halfX, -halfY, 0),
                camera.Point(halfX, halfY, 0), camera.Point(-halfX, halfY, 0)
            };
        }

        private void DrawExpandedLegend(Graphics g)
        {
            VoltageScale scale = DisplayScale;
            var key = new Rectangle(plot.Left + 14, plot.Top + 14, 171, 65);
            var bar = new Rectangle(key.Left + 11, key.Top + 26, key.Width - 22, 11);
            Theme.Box(g, key, 3, Theme.Scene, Theme.SceneGrid);
            CachedLabel(g, "电压 / V", Theme.Caption, Theme.SceneText,
                new Rectangle(bar.X, key.Top + 4, bar.Width, 18));
            Palette.DrawGradient(g, bar);
            CachedLabel(g, SignalFormat.VoltageTick(scale.Minimum, scale),
                Theme.Tick, Theme.SceneMuted, new Rectangle(bar.X, bar.Bottom + 3, bar.Width / 2, 18));
            CachedLabel(g, SignalFormat.VoltageTick(scale.Maximum, scale),
                Theme.Tick, Theme.SceneMuted, new Rectangle(bar.X + bar.Width / 2, bar.Bottom + 3, bar.Width / 2, 18),
                StringAlignment.Far);
        }

        private void DrawAxisLabels(Graphics g, Projection camera)
        {
            VoltageScale scale = DisplayScale;
            double axisX = camera.LeftX;
            double axisY = camera.LeftY;
            PointF top = camera.Point(axisX, axisY, camera.Height(scale.Maximum));
            PointF bottom = camera.Point(axisX, axisY, camera.Height(scale.Minimum));
            using (var axis = new Pen(Theme.SceneAxis))
            {
                g.DrawLine(axis, top, bottom);
                foreach (double voltage in voltageLevels)
                {
                    PointF point = camera.Point(axisX, axisY, camera.Height(voltage));
                    g.DrawLine(axis, point.X - 4, point.Y, point.X, point.Y);
                    CachedLabel(g, SignalFormat.VoltageTick(voltage, scale), Theme.Tick, Theme.SceneText,
                        new Rectangle((int)point.X - 83, (int)point.Y - 8, 74, 16), StringAlignment.Far);
                }
            }
            CachedLabel(g, "V", Theme.Tick, Theme.SceneText, new Rectangle((int)top.X - 14, (int)top.Y - 20, 24, 16));

            var gridLabels = new List<Rectangle>(16);
            DrawGridLabels(g, camera, true, gridLabels);
            DrawGridLabels(g, camera, false, gridLabels);
        }

        private void DrawGridLabels(Graphics g, Projection camera, bool columns, List<Rectangle> placed)
        {
            int count = columns ? Recording.Columns : Recording.Rows;
            double sideX = camera.FrontX + Math.Sign(camera.FrontX) * Math.Min(0.5, camera.HalfX * 0.13);
            double sideY = camera.FrontY + Math.Sign(camera.FrontY) * Math.Min(0.5, camera.HalfY * 0.13);
            double startX = columns ? 0.5 - camera.HalfX : sideX;
            double startY = columns ? sideY : 0.5 - camera.HalfY;
            PointF first = camera.Point(startX, startY, 0);
            PointF next = camera.Point(startX + (columns ? 1 : 0), startY + (columns ? 0 : 1), 0);
            int labelWidth = count >= 100 ? 36 : count >= 10 ? 29 : 24;
            const int labelHeight = 18;
            double step = Math.Max(Math.Abs(next.X - first.X) / labelWidth,
                Math.Abs(next.Y - first.Y) / labelHeight);
            int stride = Math.Max((count + 7) / 8, (int)Math.Min(count, Math.Ceiling(1 / step)));
            int labelCount = (count - 1) / stride + 1;
            Rectangle clip = Rectangle.Inflate(plot, -2, -2);
            string prefix = columns ? "X" : "Y";

            for (int label = 0; label < labelCount; label++)
            {
                int index = GridLabelCell(label, labelCount, count);
                PointF point = camera.Point(startX + (columns ? index : 0), startY + (columns ? 0 : index), 0);
                var bounds = new Rectangle((int)point.X - labelWidth / 2, (int)point.Y + 3,
                    labelWidth, labelHeight);
                if (!clip.Contains(bounds) || placed.Exists(previous => previous.IntersectsWith(bounds)))
                    continue;
                CachedLabel(g, prefix + (index + 1), Theme.Tick, Theme.SceneText, bounds, StringAlignment.Center);
                placed.Add(bounds);
            }
        }

        private void DrawCells(Graphics g, Projection camera)
        {
            const double gap = 0.075;
            columnFaces.Clear();
            using (var dash = new Pen(Theme.Scene) { DashStyle = DashStyle.Dot })
            {
                for (int channel = 0; channel < Recording.Channels.Length; channel++)
                {
                    SensorPosition position = Recording.Channels[channel];
                    double value = Recording.VoltageAt(Position, channel);
                    double unit = camera.Unit(value);
                    double z = camera.HeightAt(unit);
                    Color heat = Palette.At(unit);
                    double x0 = position.Column - camera.HalfX + gap;
                    double x1 = x0 + 1 - 2 * gap;
                    double y0 = position.Row - camera.HalfY + gap;
                    double y1 = y0 + 1 - 2 * gap;
                    PointF p00 = camera.Point(x0, y0, z);
                    PointF p10 = camera.Point(x1, y0, z);
                    PointF p11 = camera.Point(x1, y1, z);
                    PointF p01 = camera.Point(x0, y1, z);

                    double topDepth = camera.Depth((x0 + x1) / 2, (y0 + y1) / 2, z);
                    columnFaces.Add(new SurfaceFace(p00, p10, p11, p01, heat, topDepth, true));
                    if (z > 0 || (z < 0 && displayOptions.ShowContours))
                    {
                        double xFace = camera.FrontX > 0 ? x1 : x0;
                        double yFace = camera.FrontY > 0 ? y1 : y0;
                        AddSide(columnFaces, camera, heat, xFace, y0, xFace, y1, unit, 0.45);
                        AddSide(columnFaces, camera, heat, x0, yFace, x1, yFace, unit, 0.28);
                    }
                    if (z < 0 && displayOptions.ShowGrid)
                    {
                        dash.Color = Color.FromArgb(165, Theme.Mix(heat, Theme.SceneText, 0.38));
                        g.DrawLine(dash, camera.Point(x0, y0, 0), p00);
                        g.DrawLine(dash, camera.Point(x1, y0, 0), p10);
                        g.DrawLine(dash, camera.Point(x1, y1, 0), p11);
                        g.DrawLine(dash, camera.Point(x0, y1, 0), p01);
                    }
                }
            }

            columnFaces.Sort(FaceOrder);
            using (var brush = new SolidBrush(Theme.Scene))
            using (var edge = new Pen(Theme.Scene))
            using (var contour = displayOptions.ShowContours ? new Pen(Theme.SceneText, 1.4f) : null)
            {
                double baseUnit = camera.Unit(0);
                foreach (SurfaceFace face in columnFaces)
                {
                    brush.Color = face.Color;
                    edge.Color = Theme.Mix(face.Color, face.IsTop ? Theme.SceneText : Theme.Scene, 0.40);
                    columnPoints[0] = face.A;
                    columnPoints[1] = face.B;
                    columnPoints[2] = face.C;
                    columnPoints[3] = face.D;
                    if (face.IsTop || face.TopUnit > baseUnit)
                    {
                        g.FillPolygon(brush, columnPoints);
                        if (displayOptions.ShowGrid)
                            g.DrawPolygon(edge, columnPoints);
                    }
                    if (!face.IsTop && contour != null)
                    {
                        contour.Color = face.TopUnit < baseUnit ? Theme.SceneText : ContourLines.Ink(face.Color);
                        for (int i = 1; i < ContourLines.Divisions; i++)
                        {
                            double level = i / (double)ContourLines.Divisions;
                            double t = (level - baseUnit) / (face.TopUnit - baseUnit);
                            if (t >= 0 && t <= 1)
                                g.DrawLine(contour, ContourLines.Between(face.A, face.D, t), ContourLines.Between(face.B, face.C, t));
                        }
                    }
                }
            }
            mesh.DrawVertices(g, Position, SelectedChannel, Palette, camera, renderStyle, displayOptions);
        }

        private static void AddSide(List<SurfaceFace> faces, Projection camera, Color heat,
            double x0, double y0, double x1, double y1, double unit, double shade)
        {
            double z = camera.HeightAt(unit);
            faces.Add(new SurfaceFace(camera.Point(x0, y0, 0), camera.Point(x1, y1, 0),
                camera.Point(x1, y1, z), camera.Point(x0, y0, z), Theme.Mix(heat, Theme.Scene, shade),
                camera.Depth((x0 + x1) / 2, (y0 + y1) / 2, z / 2), false, unit));
        }

        private static double[] AxisLevels(VoltageScale scale)
        {
            double rough = scale.Maximum / 5 - scale.Minimum / 5;
            double power = Math.Pow(10, Math.Floor(Math.Log10(rough)));
            double remainder = rough / power;
            double step = power * (remainder <= 1 ? 1 : remainder <= 2 ? 2 : remainder <= 2.5 ? 2.5 : remainder <= 5 ? 5 : 10);
            if (!(step > 0) || double.IsInfinity(step))
                return new[] { scale.Minimum, scale.Maximum };
            double first = Math.Ceiling(scale.Minimum / step);
            var ticks = new List<double>(7);
            for (int offset = 0; offset < 7; offset++)
            {
                double tick = (first + offset) * step;
                if (!(tick <= scale.Maximum))
                    break;
                if (tick >= scale.Minimum && (ticks.Count == 0 || ticks[ticks.Count - 1] < tick))
                    ticks.Add(tick);
            }
            return ticks.Count < 2 ? new[] { scale.Minimum, scale.Maximum } : ticks.ToArray();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (dragButton != MouseButtons.None || !plot.Contains(e.Location) ||
                (e.Button != MouseButtons.Left && e.Button != MouseButtons.Right && e.Button != MouseButtons.Middle))
                return;
            Focus();
            dragButton = e.Button;
            dragOrigin = e.Location;
            Cursor = Cursors.SizeAll;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragButton == MouseButtons.None)
            {
                Cursor = plot.Contains(e.Location) ? Cursors.Hand : Cursors.Default;
                return;
            }
            MoveCamera(e.Location);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != dragButton)
                return;
            MoveCamera(e.Location);
            Capture = false;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture)
            {
                dragButton = MouseButtons.None;
                Cursor = plot.Contains(PointToClient(MousePosition)) ? Cursors.Hand : Cursors.Default;
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!plot.Contains(e.Location))
                return;
            Rectangle scene = GetScene();
            if (scene.Width <= 0 || scene.Height <= 0)
                return;
            double nextZoom = Math.Max(0.55, Math.Min(4, zoom * Math.Pow(1.12, e.Delta / 120.0)));
            if (nextZoom == zoom)
                return;
            double ratio = nextZoom / zoom;
            double cursorX = (e.X - scene.Left) / (double)scene.Width - 0.5;
            double cursorY = (e.Y - scene.Top) / (double)scene.Height - 0.5;
            panX = LimitPan(cursorX - (cursorX - panX) * ratio);
            panY = LimitPan(cursorY - (cursorY - panY) * ratio);
            zoom = nextZoom;
            RequestCameraRefresh();
        }

        private void MoveCamera(Point location)
        {
            int dx = location.X - dragOrigin.X;
            int dy = location.Y - dragOrigin.Y;
            if (dx == 0 && dy == 0)
                return;
            dragOrigin = location;
            if (dragButton == MouseButtons.Left)
            {
                azimuth = Math.IEEERemainder(azimuth + dx * 0.45, 360);
                tilt = Math.Max(10, Math.Min(80, tilt - dy * 0.35));
            }
            else
            {
                Rectangle scene = GetScene();
                if (scene.Width <= 0 || scene.Height <= 0)
                    return;
                panX = LimitPan(panX + dx / (double)scene.Width);
                panY = LimitPan(panY + dy / (double)scene.Height);
            }
            RequestCameraRefresh();
        }

        private static double LimitPan(double offset)
        {
            return Math.Max(-0.48, Math.Min(0.48, offset));
        }

        private void RequestCameraRefresh()
        {
            CancelPlaybackRendering();
            if (!cameraTimer.Enabled)
                RefreshCameraWhenDue();
        }

        public void PaintPendingCamera()
        {
            if (!Visible || !IsHandleCreated)
                return;
            // At high playback rates queued callbacks can delay the camera timer and WM_PAINT.
            if (cameraTimer.Enabled && Stopwatch.GetTimestamp() - lastCameraRefresh >= cameraInterval)
                RefreshCameraWhenDue();
            if (cameraPaintPending)
                Update();
        }

        private void RefreshCameraWhenDue()
        {
            long now = Stopwatch.GetTimestamp();
            long remaining = cameraInterval - (now - lastCameraRefresh);
            if (lastCameraRefresh != 0 && remaining > 0)
            {
                cameraTimer.Interval = Math.Max(1, (int)Math.Ceiling(1000.0 * remaining / Stopwatch.Frequency));
                cameraTimer.Start();
                return;
            }
            cameraTimer.Stop();
            lastCameraRefresh = now;
            cameraPaintPending = true;
            MarkSceneDirty();
            Invalidate(plot);
        }

        private struct SurfaceFace
        {
            public readonly PointF A;
            public readonly PointF B;
            public readonly PointF C;
            public readonly PointF D;
            public readonly Color Color;
            public readonly double Depth;
            public readonly bool IsTop;
            public readonly double TopUnit;

            public SurfaceFace(PointF a, PointF b, PointF c, PointF d, Color color, double depth, bool isTop, double topUnit = 0)
            {
                A = a;
                B = b;
                C = c;
                D = d;
                Color = color;
                Depth = depth;
                IsTop = isTop;
                TopUnit = topUnit;
            }
        }

        internal sealed class Projection
        {
            private readonly double sinAz;
            private readonly double cosAz;
            private readonly double sinTilt;
            private readonly double cosTilt;
            private readonly double centerX;
            private readonly double centerY;
            private readonly double scale;
            private readonly VoltageScale voltage;
            private readonly double floor;
            private readonly double height;
            private readonly double pivotHeight;

            public readonly double HalfX;
            public readonly double HalfY;
            public double GridSpacing { get { return scale; } }
            public double FloorHalfX { get { return HalfX + 0.9; } }
            public double FloorHalfY { get { return HalfY + 0.9; } }
            public double FrontX { get { return sinAz >= 0 ? HalfX : -HalfX; } }
            public double FrontY { get { return cosAz >= 0 ? HalfY : -HalfY; } }
            public double LeftX { get { return cosAz >= 0 ? -HalfX : HalfX; } }
            public double LeftY { get { return sinAz >= 0 ? HalfY : -HalfY; } }

            public Projection(Rectangle scene, Recording recording, VoltageScale voltage,
                double azimuth, double tilt, double zoom, double panX, double panY)
            {
                double az = azimuth * Math.PI / 180;
                double slope = tilt * Math.PI / 180;
                sinAz = Math.Sin(az);
                cosAz = Math.Cos(az);
                sinTilt = Math.Sin(slope);
                cosTilt = Math.Cos(slope);
                HalfX = recording.Columns / 2.0;
                HalfY = recording.Rows / 2.0;
                this.voltage = voltage;
                floor = voltage.Unit(0);
                height = Math.Max(recording.Columns, recording.Rows) * 0.88;
                pivotHeight = HeightAt(0.5);

                // Keep the measured volume fitted for every orientation at the reset zoom.
                double dataRadius = Math.Sqrt(HalfX * HalfX + HalfY * HalfY);
                double heightRadius = Math.Sqrt(dataRadius * dataRadius + height * height / 4);
                double resetAzimuth = StartingAzimuth(recording) * Math.PI / 180;
                double floorWidth = FloorHalfX * Math.Cos(resetAzimuth) + FloorHalfY * Math.Sin(resetAzimuth);
                double fit = Math.Min(scene.Width / (2 * Math.Max(dataRadius, floorWidth)),
                    scene.Height / (2 * heightRadius));
                scale = fit * zoom;
                centerX = scene.Left + scene.Width * (0.5 + panX);
                centerY = scene.Top + scene.Height * (0.5 + panY);
            }

            public PointF Point(double x, double y, double h)
            {
                double horizontal = x * cosAz - y * sinAz;
                double vertical = (x * sinAz + y * cosAz) * sinTilt - (h - pivotHeight) * cosTilt;
                return new PointF((float)(centerX + horizontal * scale), (float)(centerY + vertical * scale));
            }

            public Rectangle MeshBounds(Rectangle clip)
            {
                // Sample positions are centered in their cells. Include the full voltage range,
                // with room for antialiasing and the selected-point outline.
                const int margin = 10;
                double halfSampleX = HalfX - 0.5;
                double halfSampleY = HalfY - 0.5;
                double radiusX = Math.Abs(halfSampleX * cosAz) + Math.Abs(halfSampleY * sinAz);
                double radiusY = (Math.Abs(halfSampleX * sinAz) + Math.Abs(halfSampleY * cosAz)) * Math.Abs(sinTilt)
                    + height * 0.5 * Math.Abs(cosTilt);
                Rectangle bounds = Rectangle.FromLTRB(
                    (int)Math.Floor(centerX - radiusX * scale) - margin,
                    (int)Math.Floor(centerY - radiusY * scale) - margin,
                    (int)Math.Ceiling(centerX + radiusX * scale) + margin,
                    (int)Math.Ceiling(centerY + radiusY * scale) + margin);
                return Rectangle.Intersect(bounds, clip);
            }

            public double Unit(double v) { return voltage.Unit(v); }
            public double Height(double v) { return HeightAt(Unit(v)); }
            public double HeightAt(double unit) { return (unit - floor) * height; }
            public double Depth(double x, double y, double h)
            {
                return (x * sinAz + y * cosAz) * cosTilt + h * sinTilt;
            }
        }
    }
}
