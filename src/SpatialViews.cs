using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Windows.Forms;

namespace SpaceSignal
{
    internal abstract class SignalCanvas : BufferedCanvas
    {
        public const int ChartHeaderHeight = 42;
        private VoltageScale manualScale;
        private int visualVersion;
        private int drawnVisualVersion = -1;
        private SamplePosition drawnPosition;

        public event Action FrameDrawn;

        protected Recording Recording { get; private set; }
        protected SamplePosition Position { get; private set; }
        protected int SelectedChannel { get; private set; }
        protected ColorPreset Palette { get; private set; }
        protected bool ChartFullscreen { get; private set; }
        protected bool FullscreenHeaderVisible { get; private set; }
        private Rectangle ChartHeader { get { return new Rectangle(0, 0, Width, ChartHeaderHeight); } }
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

        public void SetChartFullscreen(bool value)
        {
            if (ChartFullscreen == value)
                return;
            ChartFullscreen = value;
            FullscreenHeaderVisible = false;
            OnChartFullscreenChanged();
            MarkVisualChange();
            Invalidate();
        }

        public void SetFullscreenHeaderVisible(bool value)
        {
            if (FullscreenHeaderVisible == value)
                return;
            FullscreenHeaderVisible = value;
            Invalidate(ChartHeader);
        }

        protected bool IsFullscreenHeaderAt(Point location)
        {
            return FullscreenHeaderVisible && ChartHeader.Contains(location);
        }

        protected void DrawFullscreenHeader(Graphics g, Rectangle clip)
        {
            if (!FullscreenHeaderVisible || !clip.IntersectsWith(ChartHeader))
                return;
            using (var fill = new SolidBrush(Theme.Card))
            using (var separator = new Pen(Theme.Line))
            {
                g.FillRectangle(fill, ChartHeader);
                g.DrawLine(separator, 0, ChartHeaderHeight - 1, Width, ChartHeaderHeight - 1);
            }
            CachedLabel(g, AccessibleName, Theme.Heading, Theme.Text, new Rectangle(16, 6, 192, 32));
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

        protected static void CopyBackdrop(Graphics g, Bitmap background)
        {
            // Both canvases clear the entire backdrop to the opaque control color.
            CompositingMode previous = g.CompositingMode;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImageUnscaled(background, Point.Empty);
            g.CompositingMode = previous;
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
        protected virtual void OnChartFullscreenChanged() { }
        protected virtual void OnScaleChanged() { }
    }

    internal sealed class HeatView : SignalCanvas
    {
        private const int RasterTileThreshold = 64;
        private const int HeaderReadingLeft = 108;
        private const int DefaultHeaderButtonInset = 118;
        private const int LegendPanelWidth = 96;
        private const int LegendBarWidth = 13;
        private static readonly long MaximumPaintDelay = Stopwatch.Frequency / 60;
        private static readonly Color EmptyReadingInk = Theme.EmptyChannelText(Theme.Card);
        private Rectangle grid;
        private Size displayGridSize;
        private Rectangle[] tiles = new Rectangle[0];
        private Bitmap backdrop;
        private double[] gridValues;
        private Color[] gridColors;
        private SamplePosition? rasterPosition;
        private bool hasTileLabels;
        private Font readingFont;
        private int readingFontSize;
        private bool compactGrid;
        private Color emptyTileInk;
        private bool skipEmptyChannels;
        private int hoveredChannel = -1;
        private int bottomInset;
        private int headerButtonInset = DefaultHeaderButtonInset;
        private long lastGridPaint;

        public event Action<int> ChannelSelected;

        public void SetSkipEmptyChannels(bool skip)
        {
            if (skipEmptyChannels == skip)
                return;
            skipEmptyChannels = skip;
            hoveredChannel = -1;
            ClearBackdrop();
            MarkVisualChange();
            Invalidate();
        }

        private int VisibleTileCount
        {
            get { return skipEmptyChannels ? Recording.InputChannelCount : tiles.Length; }
        }

        public HeatView()
        {
            AccessibleName = "二维热力图";
            AccessibleDescription = "点击网格中的测点查看该通道的波形。";
            AccessibleRole = AccessibleRole.Graphic;
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
        }

        public HeatOrientation Orientation { get; private set; }
        public bool CompactTiles { get; private set; }

        public void SetCompactTiles(bool compact)
        {
            if (CompactTiles == compact)
                return;
            CompactTiles = compact;
            ClearBackdrop();
            MarkVisualChange();
            Invalidate();
        }

        public void SetOrientation(HeatOrientation orientation)
        {
            if (Orientation.Equals(orientation))
                return;
            Orientation = orientation;
            ClearGridLayout();
            Cursor = Cursors.Default;
            MarkVisualChange();
            Invalidate();
        }

        public void SetHeaderButtonInset(int pixels)
        {
            pixels = Math.Max(0, pixels);
            if (headerButtonInset == pixels)
                return;
            Rectangle oldReadingBounds = CompactReadingBounds;
            headerButtonInset = pixels;
            Invalidate(Rectangle.Union(oldReadingBounds, CompactReadingBounds));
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
            bool gridInClip = !grid.IsEmpty && e.ClipRectangle.IntersectsWith(grid);
            if (gridInClip && tiles.Length >= RasterTileThreshold &&
                (!rasterPosition.HasValue || !rasterPosition.Value.Equals(Position)))
                UpdateGridPixels();
            CopyBackdrop(g, backdrop);
            if (grid.IsEmpty)
            {
                lastGridPaint = Stopwatch.GetTimestamp();
                DrawFullscreenHeader(g, e.ClipRectangle);
                return;
            }

            bool multipleCells = HasMultipleCells;
            int visibleTiles = VisibleTileCount;
            if (gridInClip)
            {
                lastGridPaint = Stopwatch.GetTimestamp();
                if (tiles.Length < RasterTileThreshold)
                {
                    VoltageScale scale = DisplayScale;
                    // Pixel-aligned edges keep the background from showing between touching cells.
                    SmoothingMode smoothing = g.SmoothingMode;
                    if (CompactTiles)
                        g.SmoothingMode = SmoothingMode.None;
                    using (var brush = new SolidBrush(Theme.Plot))
                    {
                        for (int index = 0; index < visibleTiles; index++)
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
                    g.SmoothingMode = smoothing;
                }
                if (hasTileLabels)
                {
                    // TextRenderer normally acquires and releases a GDI context for each label.
                    using (var text = new TileTextContext(g))
                    {
                        for (int index = 0; index < visibleTiles; index++)
                        {
                            if (e.ClipRectangle.IntersectsWith(tiles[index]))
                                DrawTileReading(text, index, gridValues[index], gridColors[index], multipleCells);
                        }
                    }
                }
            }
            if (multipleCells && SelectedChannel >= 0 && SelectedChannel < visibleTiles &&
                e.ClipRectangle.IntersectsWith(Rectangle.Inflate(tiles[SelectedChannel], 3, 3)))
            {
                Color heat = Palette.At(DisplayScale.Unit(Recording.VoltageAt(Position, SelectedChannel)));
                DrawTileSelection(g, tiles[SelectedChannel], heat);
            }
            DrawFullscreenHeader(g, e.ClipRectangle);
            if ((!ChartFullscreen || FullscreenHeaderVisible) && compactGrid && e.ClipRectangle.IntersectsWith(CompactReadingBounds))
                DrawCompactReading(g);
            if (gridInClip)
                ReportDrawnFrame();
        }

        private unsafe void UpdateGridPixels()
        {
            // The layout and visible channel set stay fixed until ClearBackdrop.
            // Only repaint opaque tile interiors. Gaps and skipped cells keep the original background.
            BitmapData bitmap = backdrop.LockBits(grid, ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
            try
            {
                VoltageScale scale = DisplayScale;
                int inputChannels = Recording.InputChannelCount;
                int visibleTiles = VisibleTileCount;
                Color zeroColor = Palette.At(scale.Unit(0));
                for (int index = 0; index < visibleTiles; index++)
                {
                    bool hasInput = index < inputChannels;
                    double value = hasInput ? Recording.VoltageAt(Position, index) : 0;
                    Color color = hasInput ? Palette.At(scale.Unit(value)) : zeroColor;
                    if (hasTileLabels)
                    {
                        gridValues[index] = value;
                        gridColors[index] = color;
                    }
                    int argb = color.ToArgb();
                    Rectangle fill = TileFill(tiles[index]);
                    byte* start = (byte*)bitmap.Scan0 + (fill.Top - grid.Top) * bitmap.Stride +
                        (fill.Left - grid.Left) * sizeof(int);
                    for (int row = 0; row < fill.Height; row++, start += bitmap.Stride)
                    {
                        int* pixels = (int*)start;
                        for (int x = 0; x < fill.Width; x++)
                            pixels[x] = argb;
                    }
                }
            }
            finally
            {
                backdrop.UnlockBits(bitmap);
            }
            rasterPosition = Position;
        }

        private void DrawBackdrop(Graphics g)
        {
            g.Clear(BackColor);
            Theme.Prepare(g);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            Theme.Box(g, ClientRectangle, 4, Theme.Card, Theme.Line);
            if (!ChartFullscreen)
                CachedLabel(g, AccessibleName, Theme.Heading, Theme.Text, new Rectangle(16, 6, 88, 32));
            grid = Rectangle.Empty;
            compactGrid = false;
            int plotTop = ChartFullscreen ? 10 : ChartHeaderHeight + 1;
            Rectangle plot = new Rectangle(10, plotTop, Width - 20, Height - plotTop - 10 - bottomInset);
            if (Recording == null || plot.Width < 140 || plot.Height < 94)
                return;

            Theme.Box(g, plot, 3, Theme.Plot, Theme.Line);
            int gridWidth = plot.Width - LegendPanelWidth;
            int legendHeight = (int)Math.Round(plot.Height * 0.8);
            int legendTop = plot.Top + (plot.Height - legendHeight) / 2;
            DrawLegend(g, new Rectangle(plot.Left + gridWidth + 6, legendTop + 24, LegendBarWidth, legendHeight - 33));

            var sourceSize = new Size(Recording.Columns, Recording.Rows);
            displayGridSize = Orientation.DisplaySize(sourceSize);
            double pitch = Math.Min((gridWidth - 46) / (double)displayGridSize.Width,
                (plot.Height - 58) / (double)displayGridSize.Height);
            if (pitch < 1)
            {
                CachedLabel(g, "放大窗口查看网格", Theme.Caption, Theme.Muted,
                    new Rectangle(plot.Location, new Size(gridWidth, plot.Height)), StringAlignment.Center);
                return;
            }

            // Keep whole-pixel tiles in roomy layouts. Dense layouts distribute the leftover pixels across the grid.
            if (pitch >= 16)
                pitch = Math.Floor(pitch);
            int pixelWidth = (int)Math.Round(pitch * displayGridSize.Width);
            int pixelHeight = (int)Math.Round(pitch * displayGridSize.Height);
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
                Point cell = Orientation.ToDisplay(new Point(channel.Column, channel.Row), sourceSize);
                tiles[index] = Rectangle.FromLTRB(ColumnEdge(cell.X), RowEdge(cell.Y),
                    ColumnEdge(cell.X + 1), RowEdge(cell.Y + 1));
            }
            using (var background = new SolidBrush(Theme.Background))
            using (var border = new Pen(Theme.Axis))
            {
                g.FillRectangle(background, grid);
                g.DrawRectangle(border, grid.X - 1, grid.Y - 1, grid.Width + 1, grid.Height + 1);
            }

            DrawAxisLabels(g, sourceSize, pitch);
        }

        private void DrawAxisLabels(Graphics g, Size sourceSize, double pitch)
        {
            bool swapped = Orientation.SwapsAxes;
            int columnInterval = (int)Math.Ceiling(34 / pitch);
            int columnLabels = (displayGridSize.Width - 1) / columnInterval + 1;
            for (int label = 0; label < columnLabels; label++)
            {
                int col = GridLabelCell(label, columnLabels, displayGridSize.Width);
                int x = (ColumnEdge(col) + ColumnEdge(col + 1)) / 2;
                Point source = Orientation.ToSource(new Point(col, 0), sourceSize);
                string text = swapped ? "Y" + (source.Y + 1) : "X" + (source.X + 1);
                CachedLabel(g, text, Theme.Tick, Theme.Muted,
                    new Rectangle(x - 18, grid.Bottom + 8, 36, 16), StringAlignment.Center);
            }
            int rowInterval = (int)Math.Ceiling(16 / pitch);
            int rowLabels = (displayGridSize.Height - 1) / rowInterval + 1;
            for (int label = 0; label < rowLabels; label++)
            {
                int row = GridLabelCell(label, rowLabels, displayGridSize.Height);
                int y = (RowEdge(row) + RowEdge(row + 1)) / 2;
                Point source = Orientation.ToSource(new Point(0, row), sourceSize);
                string text = swapped ? "X" + (source.X + 1) : "Y" + (source.Y + 1);
                CachedLabel(g, text, Theme.Tick, Theme.Muted,
                    new Rectangle(grid.X - 41, y - 8, 31, 16), StringAlignment.Far);
            }
        }

        private int ColumnEdge(int column)
        {
            // Round the boundary up to match ChannelUnder's division at every pixel.
            return grid.Left + (column * grid.Width + displayGridSize.Width - 1) / displayGridSize.Width;
        }

        private int RowEdge(int row)
        {
            return grid.Top + (row * grid.Height + displayGridSize.Height - 1) / displayGridSize.Height;
        }

        private Rectangle TileFill(Rectangle tile)
        {
            return CompactTiles || Math.Min(tile.Width, tile.Height) < 5 ? tile : Rectangle.Inflate(tile, -1, -1);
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
                int readingWidth = Math.Max(0, Width - HeaderReadingLeft - headerButtonInset);
                return new Rectangle(HeaderReadingLeft, 6, readingWidth, 32);
            }
        }

        private void DrawCompactReading(Graphics g)
        {
            int index = hoveredChannel >= 0 ? hoveredChannel : SelectedChannel;
            if (index < 0 || index >= VisibleTileCount)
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

            int readingCapacity = bounds.Width / 7;
            if (reading.Length > readingCapacity)
                reading = voltage.ToString("G4", CultureInfo.InvariantCulture) + " V";
            if (reading.Length > readingCapacity)
                reading = voltage.ToString("G2", CultureInfo.InvariantCulture) + "V";
            if (reading.Length > readingCapacity)
                reading = voltage.ToString("0E-0", CultureInfo.InvariantCulture) + "V";
            bounds.Height /= 2;
            Theme.Label(g, coordinates, Theme.Tick, ink, bounds, TextFormatFlags.Right);
            bounds.Offset(0, bounds.Height);
            Theme.Label(g, reading, Theme.Tick, ink, bounds, TextFormatFlags.Right);
        }

        protected override void OnRecordingChanged() { ClearGridLayout(); }
        protected override void OnPaletteChanged() { ClearBackdrop(); }
        protected override void OnScaleChanged() { ClearBackdrop(); }
        protected override void OnChartFullscreenChanged() { ClearGridLayout(); }

        protected override void OnSizeChanged(EventArgs e)
        {
            ClearGridLayout();
            base.OnSizeChanged(e);
        }

        private void ClearGridLayout()
        {
            grid = Rectangle.Empty;
            displayGridSize = Size.Empty;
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
            rasterPosition = null;
            gridValues = null;
            gridColors = null;
            if (backdrop == null)
                return;
            backdrop.Dispose();
            backdrop = null;
        }

        private int ChannelUnder(Point location)
        {
            if (!HasMultipleCells || !grid.Contains(location) || IsFullscreenHeaderAt(location))
                return -1;
            int column = (location.X - grid.X) * displayGridSize.Width / grid.Width;
            int row = (location.Y - grid.Y) * displayGridSize.Height / grid.Height;
            Point source = Orientation.ToSource(new Point(column, row), new Size(Recording.Columns, Recording.Rows));
            return Recording.RenderChannelAt(source.X, source.Y, skipEmptyChannels);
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
            if (compactGrid && (!ChartFullscreen || FullscreenHeaderVisible))
                Invalidate(CompactReadingBounds);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !grid.Contains(e.Location) || IsFullscreenHeaderAt(e.Location))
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
        private const double DefaultAzimuth = 35;
        private const double DefaultTilt = 29;
        private const int CameraGuideInset = 34;
        private readonly Timer cameraTimer;
        private readonly BackgroundSurfaceRenderer backgroundRenderer;
        private readonly List<SurfaceFace> columnFaces = new List<SurfaceFace>();
        private readonly PointF[] columnPoints = new PointF[4];
        private static readonly Comparison<SurfaceFace> FaceOrder = (left, right) => left.Depth.CompareTo(right.Depth);
        private double[] columnUnits;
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
        private bool playbackActive;
        private bool reducePlaybackQuality = VisualizationSettings.Default.ReducePlaybackQuality;
        private int playbackQualityThreshold = VisualizationSettings.Default.PlaybackQualityThreshold;
        private bool gpuEnabled;
        private bool gpuInitializationAttempted;
        private string gpuAdapterId = string.Empty;
        private GpuSurfaceRenderer gpuRenderer;
        private bool sceneDirty = true;
        private double[] voltageLevels = new double[0];
        private Rectangle plot;
        private Rectangle meshBounds;
        private Projection projection;
        private Bitmap sceneBackdrop;
        private Bitmap sceneOverlay;
        private Rectangle[] overlayRegions;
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
            azimuth = StartingAzimuth(Recording);
            tilt = DefaultTilt;
            zoom = 1;
            panX = 0;
            panY = 0;
            RefreshCameraNow();
        }

        public void SetViewAngles(double azimuth, double tilt)
        {
            this.azimuth = azimuth;
            this.tilt = tilt;
            RefreshCameraNow();
        }

        public void RotateClockwise()
        {
            // With screen Y pointing down, positive azimuth rotates X toward Y in the top view.
            SetViewAngles(Math.IEEERemainder(azimuth + 90, 360), tilt);
        }

        public void FitView(int badgeTop)
        {
            if (Recording == null || plot.Width < 110 || plot.Height < 100)
                return;
            Rectangle scene = GetScene();
            var camera = new Projection(scene, Recording, DisplayScale, azimuth, tilt, 1, 0, 0);
            int bottom = Math.Min(plot.Bottom - CameraGuideInset, badgeTop) - 2;
            int availableHeight = bottom - plot.Top - 10;
            var target = new Size((int)(0.9 * plot.Width), Math.Min((int)(0.9 * plot.Height), availableHeight));
            double fittedHeight;
            zoom = camera.FitZoom(target, out fittedHeight);
            double centerY = Math.Min(plot.Top + plot.Height * 0.5, bottom - fittedHeight * 0.5);
            panX = 0;
            panY = (centerY - scene.Top) / scene.Height - 0.5;
            RefreshCameraNow();
        }

        private void RefreshCameraNow()
        {
            CancelPlaybackRendering();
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

        protected override void OnChartFullscreenChanged()
        {
            CancelPlaybackRendering();
            sceneDirty = true;
            plot = GetPlot();
        }

        public void SetDisplayOptions(bool showGrid, bool showVertices, bool markMissingVertices, bool showContours = false,
            bool skipEmptyChannels = false)
        {
            if (displayOptions.ShowGrid == showGrid && displayOptions.ShowVertices == showVertices &&
                displayOptions.MarkMissingVertices == markMissingVertices && displayOptions.ShowContours == showContours &&
                displayOptions.SkipEmptyChannels == skipEmptyChannels)
                return;
            CancelPlaybackRendering();
            MarkSceneDirty();
            displayOptions = new SurfaceDisplayOptions(showGrid, showVertices, markMissingVertices, showContours,
                skipEmptyChannels: skipEmptyChannels);
            Invalidate();
        }

        public void SetPlaybackQuality(bool reduce, int threshold)
        {
            if (reducePlaybackQuality == reduce && playbackQualityThreshold == threshold)
                return;
            reducePlaybackQuality = reduce;
            playbackQualityThreshold = threshold;
            CancelPlaybackRendering();
            MarkVisualChange();
            Invalidate();
        }

        public void SetGpuOptions(bool enabled, string adapterId)
        {
            adapterId = adapterId ?? string.Empty;
            if (gpuEnabled == enabled && gpuAdapterId == adapterId)
                return;
            bool redraw = gpuEnabled || enabled;
            gpuEnabled = enabled;
            gpuAdapterId = adapterId;
            gpuInitializationAttempted = false;
            ReleaseGpuRenderer();
            if (redraw)
            {
                backgroundRenderer.SetGpuOptions(enabled, adapterId);
                MarkVisualChange();
                Invalidate();
            }
        }

        public void SetRenderStyle(SurfaceStyle style)
        {
            if (renderStyle == style)
                return;
            CancelPlaybackRendering();
            if (gpuRenderer == null)
                gpuInitializationAttempted = false;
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
                return reducePlaybackQuality && playbackActive && renderStyle == SurfaceStyle.Mountain &&
                    Recording != null && Recording.Columns * Recording.Rows > playbackQualityThreshold;
            }
        }

        private SurfaceDisplayOptions RenderOptions
        {
            get
            {
                return new SurfaceDisplayOptions(displayOptions.ShowGrid, displayOptions.ShowVertices,
                    displayOptions.MarkMissingVertices, displayOptions.ShowContours, UsePlaybackPerformance,
                    displayOptions.SkipEmptyChannels);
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
            columnUnits = null;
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
            if (ChartFullscreen)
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
                ReleaseGpuRenderer();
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
            else if (overlayRegions == null && projection != null)
                overlayRegions = OverlayRegions(sceneOverlay);
            Graphics g = e.Graphics;
            if (FullscreenHeaderVisible && e.ClipRectangle.Bottom <= ChartHeaderHeight)
            {
                DrawFullscreenHeader(g, e.ClipRectangle);
                return;
            }
            CopyBackdrop(g, sceneBackdrop);
            if (projection == null)
            {
                cameraPaintPending = false;
                DrawFullscreenHeader(g, e.ClipRectangle);
                return;
            }
            if (!e.ClipRectangle.IntersectsWith(plot))
                return;

            if (!backgroundRenderer.TryDraw(g, Position, SelectedChannel))
            {
                Theme.Prepare(g);
                GraphicsState state = g.Save();
                Rectangle plotClip = Rectangle.Inflate(plot, -2, -2);
                g.SetClip(plotClip, CombineMode.Intersect);
                if (renderStyle == SurfaceStyle.Columns)
                    DrawCells(g, projection, plotClip);
                else if (meshBounds.Width > 0 && meshBounds.Height > 0)
                {
                    if (!TryDrawGpu(g, meshBounds))
                        mesh.Draw(g, Position, SelectedChannel, Palette, projection, renderStyle, meshBounds, RenderOptions);
                    else if (mesh.UsesMountainSurface(renderStyle))
                        mesh.DrawVertices(g, Position, SelectedChannel, Palette, projection, renderStyle, RenderOptions);
                }
                g.Restore(state);
            }
            if (overlayRegions == null)
                g.DrawImageUnscaled(sceneOverlay, Point.Empty);
            else
                foreach (Rectangle area in overlayRegions)
                    if (area.IntersectsWith(e.ClipRectangle))
                        g.DrawImage(sceneOverlay, area, area, GraphicsUnit.Pixel);
            DrawFullscreenHeader(g, e.ClipRectangle);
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
            int top = ChartFullscreen ? 1 : ChartHeaderHeight;
            return new Rectangle(1, top, Math.Max(0, Width - 2), Math.Max(0, Height - top - 1));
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
            overlayRegions = null;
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
                if (!ChartFullscreen)
                    CachedLabel(back, AccessibleName, Theme.Heading, Theme.Text, new Rectangle(16, 6, 192, 32));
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
                    if (ChartFullscreen)
                        DrawExpandedLegend(overlay);
                    var guide = new Rectangle(plot.Right - 246, plot.Bottom - CameraGuideInset, 234, 23);
                    Theme.Box(overlay, guide, 3, Theme.Scene, Theme.SceneGrid);
                    CachedLabel(overlay, "左拖旋转  ·  右拖平移  ·  滚轮缩放", Theme.Caption, Theme.SceneText,
                        guide, StringAlignment.Center);
                }
            }
            sceneDirty = false;
        }

        // During playback the camera is usually stationary. Locate the labels once
        // on the first repaint, so a moving camera never pays for scanning a new overlay.
        private static unsafe Rectangle[] OverlayRegions(Bitmap overlay)
        {
            const int block = 64;
            var regions = new List<Rectangle>();
            var bounds = new Rectangle(Point.Empty, overlay.Size);
            BitmapData data = overlay.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                for (int top = 0; top < bounds.Height; top += block)
                {
                    int bottom = Math.Min(top + block, bounds.Height);
                    int start = -1;
                    for (int left = 0; left < bounds.Width; left += block)
                    {
                        int right = Math.Min(left + block, bounds.Width);
                        bool visible = false;
                        for (int y = top; y < bottom && !visible; y++)
                        {
                            int* row = (int*)((byte*)data.Scan0 + y * data.Stride);
                            for (int x = left; x < right; x++)
                            {
                                if (row[x] == 0)
                                    continue;
                                visible = true;
                                break;
                            }
                        }
                        if (visible && start < 0)
                            start = left;
                        if (start >= 0 && (!visible || right == bounds.Width))
                        {
                            regions.Add(Rectangle.FromLTRB(start, top, visible ? right : left, bottom));
                            start = -1;
                        }
                    }
                }
            }
            finally { overlay.UnlockBits(data); }
            return regions.ToArray();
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
            {
                g.FillPolygon(fill, floor);
                if (displayOptions.ShowGrid)
                {
                    for (double column = Math.Ceiling(-outerX * 2) / 2; column < outerX; column += 0.5)
                        g.DrawLine(reference, camera.Point(column, -outerY, 0), camera.Point(column, outerY, 0));
                    for (double row = Math.Ceiling(-outerY * 2) / 2; row < outerY; row += 0.5)
                        g.DrawLine(reference, camera.Point(-outerX, row, 0), camera.Point(outerX, row, 0));
                }
                g.DrawPolygon(reference, floor);
                g.DrawPolygon(axis, FloorCorners(camera, x, y));

                if (!displayOptions.ShowGrid)
                    return;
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
            }
            if (!camera.ShowsVoltageAxis)
                return;
            using (var back = new Pen(Theme.Hex(0x6F7A72)) { DashStyle = DashStyle.Dash })
            {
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
            if (camera.ShowsVoltageAxis)
                DrawVoltageAxis(g, camera);
            var gridLabels = new List<Rectangle>(16);
            DrawGridLabels(g, camera, true, gridLabels);
            DrawGridLabels(g, camera, false, gridLabels);
        }

        private void DrawVoltageAxis(Graphics g, Projection camera)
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
                    string label = SignalFormat.VoltageTick(voltage, scale);
                    bool fitsOnLeft = point.X - 9 - g.MeasureString(label, Theme.Tick).Width >= plot.Left + 2;
                    int labelX = fitsOnLeft ? (int)point.X - 83 : (int)point.X + 6;
                    CachedLabel(g, label, Theme.Tick, Theme.SceneText, new Rectangle(labelX, (int)point.Y - 8, 74, 16),
                        fitsOnLeft ? StringAlignment.Far : StringAlignment.Near);
                }
            }
            CachedLabel(g, "V", Theme.Tick, Theme.SceneText,
                new Rectangle((int)top.X - 14, Math.Max(plot.Top + 2, (int)top.Y - 20), 24, 16));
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
            if (step == 0)
                return;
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

        private void DrawCells(Graphics g, Projection camera, Rectangle bounds)
        {
            columnFaces.Clear();
            bool joined = renderStyle == SurfaceStyle.Columns && Recording.Scale.Minimum < 0;
            double zero = camera.Unit(0);
            if (joined)
                BuildJoinedColumns(camera, zero);
            else
                BuildSpacedColumns(camera, zero);

            if (!TryDrawGpu(g, bounds, columns: true))
            {
                SmoothingMode smoothing = g.SmoothingMode;
                // Shared edges must cover the background exactly once.
                if (joined)
                    g.SmoothingMode = SmoothingMode.None;
                DrawColumnFaces(g, null);
                g.SmoothingMode = smoothing;
            }
            mesh.DrawVertices(g, Position, SelectedChannel, Palette, camera, renderStyle, RenderOptions);
        }

        private void BuildSpacedColumns(Projection camera, double zero)
        {
            const double gap = 0.075;
            int count = displayOptions.SkipEmptyChannels ? Recording.InputChannelCount : Recording.Channels.Length;
            for (int channel = 0; channel < count; channel++)
            {
                SensorPosition position = Recording.Channels[channel];
                double unit = camera.Unit(Recording.VoltageAt(Position, channel));
                Color heat = Palette.At(unit);
                double x0 = position.Column - camera.HalfX + gap;
                double x1 = x0 + 1 - 2 * gap;
                double y0 = position.Row - camera.HalfY + gap;
                double y1 = y0 + 1 - 2 * gap;
                AddColumnCap(camera, x0, y0, x1, y1, unit, heat, drawBorder: true);
                if (unit != zero)
                {
                    double xFace = camera.FrontX > 0 ? x1 : x0;
                    double yFace = camera.FrontY > 0 ? y1 : y0;
                    AddColumnSide(camera, xFace, y0, xFace, y1, zero, unit, heat, 0.45, drawBorder: true);
                    AddColumnSide(camera, x0, yFace, x1, yFace, zero, unit, heat, 0.28, drawBorder: true);
                }
            }
            columnFaces.Sort(FaceOrder);
        }

        private void BuildJoinedColumns(Projection camera, double zero)
        {
            bool skipEmptyChannels = displayOptions.SkipEmptyChannels;
            if (columnUnits == null)
                columnUnits = new double[Recording.Channels.Length];
            int count = skipEmptyChannels ? Recording.InputChannelCount : columnUnits.Length;
            for (int channel = 0; channel < count; channel++)
                columnUnits[channel] = camera.Unit(Recording.VoltageAt(Position, channel));

            int columnStep = camera.FrontX > 0 ? 1 : -1;
            int rowStep = camera.FrontY > 0 ? 1 : -1;
            // Traversal follows the camera ray through the cells, independent of column height.
            // A shared wall belongs to the nearer cell and is drawn before its cap.
            for (int rowIndex = 0; rowIndex < Recording.Rows; rowIndex++)
            {
                int row = rowStep > 0 ? rowIndex : Recording.Rows - 1 - rowIndex;
                double y0 = row - camera.HalfY;
                double y1 = y0 + 1;
                double farY = rowStep > 0 ? y0 : y1;
                double nearY = rowStep > 0 ? y1 : y0;
                for (int columnIndex = 0; columnIndex < Recording.Columns; columnIndex++)
                {
                    int column = columnStep > 0 ? columnIndex : Recording.Columns - 1 - columnIndex;
                    int channel = Recording.RenderChannelAt(column, row, skipEmptyChannels);
                    if (channel < 0)
                        continue;
                    double x0 = column - camera.HalfX;
                    double x1 = x0 + 1;
                    double farX = columnStep > 0 ? x0 : x1;
                    double nearX = columnStep > 0 ? x1 : x0;
                    double unit = columnUnits[channel];
                    Color heat = Palette.At(unit);

                    int farColumn = Recording.RenderChannelAt(column - columnStep, row, skipEmptyChannels);
                    if (farColumn >= 0)
                        AddColumnStep(camera, farX, y0, farX, y1, zero, unit, columnUnits[farColumn], 0.45);
                    int farRow = Recording.RenderChannelAt(column, row - rowStep, skipEmptyChannels);
                    if (farRow >= 0)
                        AddColumnStep(camera, x0, farY, x1, farY, zero, unit, columnUnits[farRow], 0.28);

                    AddColumnCap(camera, x0, y0, x1, y1, unit, heat, drawBorder: unit >= zero);
                    if (unit != zero && Recording.RenderChannelAt(column + columnStep, row, skipEmptyChannels) < 0)
                        AddColumnSide(camera, nearX, y0, nearX, y1, zero, unit, heat, 0.45, drawBorder: unit > zero);
                    if (unit != zero && Recording.RenderChannelAt(column, row + rowStep, skipEmptyChannels) < 0)
                        AddColumnSide(camera, x0, nearY, x1, nearY, zero, unit, heat, 0.28, drawBorder: unit > zero);
                }
            }
        }

        private void AddColumnStep(Projection camera, double x0, double y0, double x1, double y1,
            double zero, double unit, double neighbor, double shade)
        {
            if (unit == neighbor)
                return;
            double low = Math.Min(unit, neighbor);
            double high = Math.Max(unit, neighbor);
            if (low < zero)
                AddColumnSide(camera, x0, y0, x1, y1, low, Math.Min(high, zero), Palette.At(low), shade, drawBorder: false);
            if (high > zero)
                AddColumnSide(camera, x0, y0, x1, y1, Math.Max(low, zero), high, Palette.At(high), shade, drawBorder: false);
        }

        private void AddColumnCap(Projection camera, double x0, double y0, double x1, double y1,
            double unit, Color heat, bool drawBorder)
        {
            double z = camera.HeightAt(unit);
            columnFaces.Add(new SurfaceFace(camera.Point(x0, y0, z), camera.Point(x1, y0, z),
                camera.Point(x1, y1, z), camera.Point(x0, y1, z), heat,
                camera.Depth((x0 + x1) / 2, (y0 + y1) / 2, z), true, drawBorder));
        }

        private void AddColumnSide(Projection camera, double x0, double y0, double x1, double y1,
            double firstUnit, double secondUnit, Color heat, double shade, bool drawBorder)
        {
            double firstZ = camera.HeightAt(firstUnit);
            double secondZ = camera.HeightAt(secondUnit);
            columnFaces.Add(new SurfaceFace(camera.Point(x0, y0, firstZ), camera.Point(x1, y1, firstZ),
                camera.Point(x1, y1, secondZ), camera.Point(x0, y0, secondZ), Theme.Mix(heat, Theme.Scene, shade),
                camera.Depth((x0 + x1) / 2, (y0 + y1) / 2, (firstZ + secondZ) / 2),
                false, drawBorder, firstUnit, secondUnit));
        }

        private bool TryDrawGpu(Graphics graphics, Rectangle bounds, bool columns = false)
        {
            if (!gpuEnabled)
                return false;
            if (!gpuInitializationAttempted)
            {
                gpuInitializationAttempted = true;
                gpuRenderer = GpuSurfaceRenderer.TryCreate(gpuAdapterId);
            }
            if (gpuRenderer == null)
                return false;

            try
            {
                if (columns)
                {
                    if (!gpuRenderer.Begin(bounds))
                        return false;
                    DrawColumnFaces(null, gpuRenderer);
                }
                else if (!mesh.QueueGpu(gpuRenderer, Position, SelectedChannel, Palette, projection, renderStyle, bounds, RenderOptions))
                {
                    return false;
                }
                if (gpuRenderer.TryDraw(graphics))
                    return true;
            }
            catch (OutOfMemoryException)
            {
                // A growing GPU batch can fail before it is submitted.
            }

            ReleaseGpuRenderer();
            return false;
        }

        private void ReleaseGpuRenderer()
        {
            if (gpuRenderer != null)
            {
                gpuRenderer.Dispose();
                gpuRenderer = null;
            }
        }

        private void DrawColumnFaces(Graphics g, GpuSurfaceRenderer gpu)
        {
            const float contourWidth = 1.4f;
            using (var brush = gpu == null ? new SolidBrush(Theme.Scene) : null)
            using (var edge = gpu == null && displayOptions.ShowGrid ? new Pen(Theme.Scene) : null)
            using (var contour = gpu == null && displayOptions.ShowContours ? new Pen(Theme.SceneText, contourWidth) : null)
            {
                foreach (SurfaceFace face in columnFaces)
                {
                    if (gpu == null)
                    {
                        brush.Color = face.Color;
                        columnPoints[0] = face.A;
                        columnPoints[1] = face.B;
                        columnPoints[2] = face.C;
                        columnPoints[3] = face.D;
                        g.FillPolygon(brush, columnPoints);
                    }
                    else
                    {
                        gpu.AddQuad(face.A, face.B, face.C, face.D, face.Color);
                    }
                    if (displayOptions.ShowGrid && face.DrawBorder)
                    {
                        Color lineColor = Theme.Mix(face.Color, face.IsTop ? Theme.SceneText : Theme.Scene, 0.40);
                        if (gpu == null)
                        {
                            edge.Color = lineColor;
                            g.DrawPolygon(edge, columnPoints);
                        }
                        else
                        {
                            gpu.AddStroke(face.A, face.B, 1, lineColor);
                            gpu.AddStroke(face.B, face.C, 1, lineColor);
                            gpu.AddStroke(face.C, face.D, 1, lineColor);
                            gpu.AddStroke(face.D, face.A, 1, lineColor);
                        }
                    }
                    if (!face.IsTop && displayOptions.ShowContours)
                    {
                        Color lineColor = ContourLines.Ink(face.Color);
                        if (contour != null)
                            contour.Color = lineColor;
                        for (int i = 1; i < ContourLines.Divisions; i++)
                        {
                            double level = i / (double)ContourLines.Divisions;
                            double t = (level - face.FirstUnit) / (face.SecondUnit - face.FirstUnit);
                            if (t >= 0 && t <= 1 && (face.DrawBorder || t > 0))
                            {
                                PointF a = ContourLines.Between(face.A, face.D, t);
                                PointF b = ContourLines.Between(face.B, face.C, t);
                                if (gpu == null)
                                    g.DrawLine(contour, a, b);
                                else
                                    gpu.AddStroke(a, b, contourWidth, lineColor);
                            }
                        }
                    }
                }
            }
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
            if (dragButton != MouseButtons.None || !plot.Contains(e.Location) || IsFullscreenHeaderAt(e.Location) ||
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
                Cursor = plot.Contains(e.Location) && !IsFullscreenHeaderAt(e.Location) ? Cursors.Hand : Cursors.Default;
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
                Point location = PointToClient(MousePosition);
                Cursor = plot.Contains(location) && !IsFullscreenHeaderAt(location) ? Cursors.Hand : Cursors.Default;
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!plot.Contains(e.Location) || IsFullscreenHeaderAt(e.Location))
                return;
            Rectangle scene = GetScene();
            if (scene.Width <= 0 || scene.Height <= 0)
                return;
            double nextZoom = Math.Max(0.55, Math.Min(Math.Max(4, zoom), zoom * Math.Pow(1.12, e.Delta / 120.0)));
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
                tilt = Math.Max(0, Math.Min(90, tilt - dy * 0.35));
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
            public readonly bool DrawBorder;
            public readonly double FirstUnit;
            public readonly double SecondUnit;

            public SurfaceFace(PointF a, PointF b, PointF c, PointF d, Color color, double depth, bool isTop,
                bool drawBorder, double firstUnit = 0, double secondUnit = 0)
            {
                A = a;
                B = b;
                C = c;
                D = d;
                Color = color;
                Depth = depth;
                IsTop = isTop;
                DrawBorder = drawBorder;
                FirstUnit = firstUnit;
                SecondUnit = secondUnit;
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
            public bool ShowsVoltageAxis { get { return cosTilt != 0; } }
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
                sinAz = Math.Abs(azimuth) == 180 ? 0 : Math.Sin(az);
                cosAz = Math.Abs(azimuth) == 90 ? 0 : Math.Cos(az);
                sinTilt = Math.Sin(slope);
                cosTilt = tilt == 90 ? 0 : Math.Cos(slope);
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

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public PointF Point(double x, double y, double h)
            {
                double horizontal = x * cosAz - y * sinAz;
                double vertical = (x * sinAz + y * cosAz) * sinTilt - (h - pivotHeight) * cosTilt;
                return new PointF((float)(centerX + horizontal * scale), (float)(centerY + vertical * scale));
            }

            public Rectangle MeshBounds(Rectangle clip)
            {
                // Include the baseline supports at the outside edges of the measurement cells.
                const int margin = 10;
                double radiusX, radiusY;
                ProjectedRadii(out radiusX, out radiusY);
                Rectangle bounds = Rectangle.FromLTRB(
                    (int)Math.Floor(centerX - radiusX * scale) - margin,
                    (int)Math.Floor(centerY - radiusY * scale) - margin,
                    (int)Math.Ceiling(centerX + radiusX * scale) + margin,
                    (int)Math.Ceiling(centerY + radiusY * scale) + margin);
                return Rectangle.Intersect(bounds, clip);
            }

            public double FitZoom(Size target, out double fittedHeight)
            {
                double radiusX, radiusY;
                ProjectedRadii(out radiusX, out radiusY);
                // Use the full display scale so playback can reach either voltage bound.
                double projectedHeight = 2 * radiusY * scale;
                double zoom = Math.Min(target.Width / (2 * radiusX * scale), target.Height / projectedHeight);
                fittedHeight = projectedHeight * zoom;
                return zoom;
            }

            private void ProjectedRadii(out double radiusX, out double radiusY)
            {
                radiusX = Math.Abs(HalfX * cosAz) + Math.Abs(HalfY * sinAz);
                radiusY = (Math.Abs(HalfX * sinAz) + Math.Abs(HalfY * cosAz)) * Math.Abs(sinTilt)
                    + height * 0.5 * Math.Abs(cosTilt);
            }

            public double Unit(double v) { return voltage.Unit(v); }
            public double Height(double v) { return HeightAt(Unit(v)); }
            public double HeightAt(double unit) { return (unit - floor) * height; }
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public double Depth(double x, double y, double h)
            {
                return (x * sinAz + y * cosAz) * cosTilt + h * sinTilt;
            }
        }
    }
}
