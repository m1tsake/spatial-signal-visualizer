using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;

namespace SpaceSignal
{
    internal sealed class WaveformView : SignalCanvas
    {
        private const int ChartTop = 36;
        private const int MinimumMarkerSpacing = 8;
        internal static readonly Color RawZeroInk = Theme.Hex(0x506981);
        internal static readonly Color BaselineInk = Theme.Hex(0x744CA0);
        private Bitmap backdrop;
        private Rectangle graph;
        private VoltageScale waveformScale;
        private bool scrubbing;
        private bool continuousScrub;
        private Rectangle scrubClickBounds;
        private bool rangeArmed;
        private bool rangeDragging;
        private Point rangeStart;
        private Point rangeEnd;
        private double rangeReferenceVoltage;

        public event Action ScrubStarted;
        public event Action ScrubEnded;
        public event Action<double> TimeSelected;
        public event Action<bool> RangeSelectionChanged;
        public event Action<double, double> RangeSelected;

        public bool RangeSelectionArmed { get { return rangeArmed || rangeDragging; } }
        public bool SnapClicksToSamples { get; set; }
        public bool ShowRawZero { get; private set; }
        public bool ShowBaselineSignal { get; private set; }
        public bool UseBaselineOrigin { get; private set; }

        public WaveformView()
        {
            ShowRawZero = true;
            ShowBaselineSignal = true;
            UseBaselineOrigin = true;
            AccessibleName = "电压波形和回放位置";
            AccessibleDescription = "点击或拖动波形定位。开启平滑过渡后，单击定位到最近的原始样点。按住 Shift 拖框选择量程，按 Esc 取消。";
            AccessibleRole = AccessibleRole.Graphic;
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
        }

        public void SetBaselineDisplay(bool showRawZero, bool showBaseline, bool useBaselineOrigin)
        {
            if (ShowRawZero == showRawZero && ShowBaselineSignal == showBaseline &&
                UseBaselineOrigin == useBaselineOrigin)
                return;
            SetRangeSelection(false);
            ShowRawZero = showRawZero;
            ShowBaselineSignal = showBaseline;
            UseBaselineOrigin = useBaselineOrigin;
            UpdateWaveformScale();
            ClearBackdrop();
            Invalidate();
        }

        public int PeakFrame(Recording recording, int channel)
        {
            return UsesRawOrigin(recording) ? recording.RawPeakFrameFor(channel) : recording.PeakFrameFor(channel);
        }

        public double VoltageAt(Recording recording, int frame, int channel)
        {
            return UsesRawOrigin(recording) ? recording.RawVoltageAt(frame, channel) : recording.VoltageAt(frame, channel);
        }

        private bool UsesRawOrigin(Recording recording)
        {
            return recording.HasBaseline && !UseBaselineOrigin;
        }

        private void UpdateWaveformScale()
        {
            if (Recording == null)
                return;
            waveformScale = Recording.Scale;
            if (!Recording.HasBaseline)
                return;

            if (UseBaselineOrigin && ShowRawZero)
                waveformScale = new VoltageScale(Math.Min(waveformScale.Minimum, -Recording.BaselineMaximum),
                    Math.Max(waveformScale.Maximum, -Recording.BaselineMinimum));
            else if (!UseBaselineOrigin)
            {
                waveformScale = Recording.RawScale;
                if (ShowBaselineSignal)
                    waveformScale = new VoltageScale(Math.Min(waveformScale.Minimum, Recording.BaselineMinimum),
                        Math.Max(waveformScale.Maximum, Recording.BaselineMaximum));
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Prepare(g);
            Theme.Box(g, ClientRectangle, 4, Theme.Card, Focused && ShowFocusCues ? Theme.Accent : Theme.Line);
            Theme.CardTitle(g, "电压波形");
            if (Recording == null || Width < 180 || Height < 100)
                return;

            int readoutX = Recording.Channels.Length > 1 || Recording.IsCustom ? 241 : 96;
            double voltage = UsesRawOrigin(Recording) ? Recording.RawVoltageAt(Position, SelectedChannel) :
                Recording.VoltageAt(Position, SelectedChannel);
            string readout = SignalFormat.Voltage(voltage) + " V";
            Theme.Label(g, readout, Theme.NumberSmall, Theme.Accent, new Rectangle(readoutX, 6, 121, 32));

            if (backdrop == null)
                BuildBackdrop();
            g.DrawImageUnscaled(backdrop, 0, ChartTop);
            DrawManualRange(g);

            var point = new PointF((float)XAtOffset(Recording.OffsetAt(Position)), YAtVoltage(voltage));
            bool atPeak = Position.Fraction == 0 && Position.Frame == PeakFrame(Recording, SelectedChannel);
            using (var cursor = new Pen(Theme.Accent, 1))
            using (var halo = new SolidBrush(Theme.Accent))
            using (var center = new SolidBrush(atPeak ? Theme.Peak : Theme.Plot))
            {
                g.DrawLine(cursor, point.X, graph.Top, point.X, graph.Bottom + 4);
                g.FillEllipse(halo, point.X - 4, point.Y - 4, 8, 8);
                g.FillEllipse(center, point.X - 2, point.Y - 2, 4, 4);
            }
            if (RangeSelectionArmed)
                DrawRangeSelection(g);
        }

        private void DrawManualRange(Graphics g)
        {
            VoltageScale range = DisplayScale;
            if (range == Recording.Scale)
                return;

            double reference = RangeReferenceVoltage();
            double lower = range.Minimum + reference;
            double upper = range.Maximum + reference;
            if (upper < waveformScale.Minimum || lower > waveformScale.Maximum)
            {
                if (!RangeSelectionArmed)
                    DrawRangeHint(g, "设定量程位于波形纵轴范围之外");
                return;
            }

            float top = YAtVoltage(upper);
            float bottom = YAtVoltage(lower);
            using (var fill = new SolidBrush(Color.FromArgb(24, Theme.Accent)))
            using (var line = new Pen(Theme.Accent) { DashStyle = DashStyle.Dash })
            {
                g.FillRectangle(fill, graph.Left, top, graph.Width, bottom - top);
                if (upper <= waveformScale.Maximum)
                    g.DrawLine(line, graph.Left, top, graph.Right, top);
                if (lower >= waveformScale.Minimum)
                    g.DrawLine(line, graph.Left, bottom, graph.Right, bottom);
            }
        }

        private void DrawRangeSelection(Graphics g)
        {
            string hint = UsesRawOrigin(Recording) ? "按光标处的基线换算空间量程，Esc 取消" : "拖框选择电压上下界，Esc 取消";
            if (rangeDragging)
            {
                var draft = new Rectangle(Math.Min(rangeStart.X, rangeEnd.X), Math.Min(rangeStart.Y, rangeEnd.Y),
                    Math.Abs(rangeEnd.X - rangeStart.X), Math.Abs(rangeEnd.Y - rangeStart.Y));
                using (var fill = new SolidBrush(Color.FromArgb(52, Theme.Accent)))
                using (var edge = new Pen(Theme.Accent))
                {
                    g.FillRectangle(fill, draft);
                    g.DrawRectangle(edge, draft);
                }
                double lower;
                double upper;
                if (TryReadSelection(out lower, out upper))
                    hint = SignalFormat.Voltage(lower) + " ～ " + SignalFormat.Voltage(upper) + " V";
            }
            DrawRangeHint(g, hint);
        }

        private void DrawRangeHint(Graphics g, string text)
        {
            int width = Math.Min(graph.Width - 16, TextRenderer.MeasureText(text, Theme.Caption).Width + 12);
            var label = new Rectangle(graph.Left + 8, graph.Top + 5, width, 22);
            Theme.Box(g, label, 3, Theme.Card, Theme.Line);
            Theme.Label(g, text, Theme.Caption, Theme.Accent, Rectangle.Inflate(label, -6, 0));
        }

        private void BuildBackdrop()
        {
            graph = new Rectangle(61, ChartTop + 10, Width - 110, Height - ChartTop - 35);
            backdrop = new Bitmap(Width, Height - ChartTop, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(backdrop))
            {
                g.Clear(Color.Transparent);
                Theme.Prepare(g);
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (var labels = new SolidBrush(Theme.Card))
                    g.FillRectangle(labels, 2, 0, Width - 4, backdrop.Height - 3);
                var plot = new Rectangle(graph.X, graph.Y - ChartTop, graph.Width, graph.Height);
                using (var plotFill = new SolidBrush(Theme.Background))
                using (var ink = new SolidBrush(Theme.Muted))
                using (var grid = new Pen(Theme.Grid))
                using (var edge = new Pen(Theme.Line))
                using (var format = new StringFormat(StringFormatFlags.NoWrap)
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center,
                    Trimming = StringTrimming.EllipsisCharacter
                })
                {
                    g.FillRectangle(plotFill, plot);
                    for (int index = 0; index <= 4; index++)
                    {
                        double fraction = index / 4.0;
                        int x = (int)Math.Round(plot.X + plot.Width * fraction);
                        g.DrawLine(grid, x, plot.Top, x, plot.Bottom);
                        double timestamp = Recording.Times[0] + Recording.Duration * fraction;
                        if (index != 0 && Recording.Count == 1)
                            continue;
                        int left = Math.Max(0, Math.Min(Width - 79, x - 39));
                        g.DrawString(SignalFormat.Time(timestamp), Theme.Tick, ink,
                            new Rectangle(left, plot.Bottom + 5, 78, 19), format);
                    }
                    format.Alignment = StringAlignment.Far;
                    for (int index = 0; index <= 2; index++)
                    {
                        double fraction = 1 - index / 2.0;
                        int y = plot.Top + plot.Height * index / 2;
                        g.DrawLine(grid, plot.Left, y, plot.Right, y);
                        g.DrawString(SignalFormat.VoltageTick(waveformScale.Value(fraction), waveformScale),
                            Theme.Tick, ink, new Rectangle(4, y - 8, plot.Left - 13, 17), format);
                    }
                    g.DrawRectangle(edge, plot);
                    format.Alignment = StringAlignment.Near;
                    g.DrawString("s", Theme.Tick, ink, new Rectangle(Width - 18, plot.Bottom + 5, 12, 19), format);
                }

                DrawWave(g, plot, ChartTop);
                if (Recording.HasBaseline)
                    DrawReferenceSignals(g, plot);
            }
        }

        private void DrawWave(Graphics g, Rectangle plot, int offsetY)
        {
            Func<int, double> voltageAt = frame => VoltageAt(Recording, frame, SelectedChannel);
            PointF[] points = SelectedChannel >= Recording.InputChannelCount ?
                HorizontalTrace(plot, showAcrossPlot: Recording.Count > 1) :
                Envelope(voltageAt, offsetY);
            int peakFrame = PeakFrame(Recording, SelectedChannel);
            PointF peak = PointAt(peakFrame, voltageAt(peakFrame), offsetY);
            using (var stroke = new Pen(Palette.Trace, 1.55f))
            using (var mark = new SolidBrush(Theme.Peak))
            {
                stroke.LineJoin = LineJoin.Round;
                if (points.Length > 1)
                {
                    float ground = YAtVoltage(0) - offsetY;
                    using (var area = new GraphicsPath())
                    using (var shade = new LinearGradientBrush(Rectangle.Inflate(plot, 0, 1),
                        Color.FromArgb(49, Palette.Trace), Color.FromArgb(4, Palette.Trace), LinearGradientMode.Vertical))
                    {
                        area.AddLines(points);
                        area.AddLine(points[points.Length - 1], new PointF(points[points.Length - 1].X, ground));
                        area.AddLine(new PointF(points[points.Length - 1].X, ground), new PointF(points[0].X, ground));
                        area.CloseFigure();
                        g.FillPath(shade, area);
                    }
                    g.DrawLines(stroke, points);
                }
                DrawSampleMarkers(g, offsetY);
                g.FillEllipse(mark, peak.X - 3.5f, peak.Y - 3.5f, 7, 7);
            }
        }

        private void DrawReferenceSignals(Graphics g, Rectangle plot)
        {
            int legendY = plot.Top + 1;
            if (ShowRawZero)
            {
                PointF[] points = UseBaselineOrigin ? Envelope(frame => -Recording.BaselineAt(frame), ChartTop) :
                    HorizontalTrace(plot);
                DrawReference(g, points, plot.Right + 4, legendY, "原始 0", RawZeroInk, DashStyle.Dash);
                legendY += 15;
            }
            if (ShowBaselineSignal)
            {
                PointF[] points = UseBaselineOrigin ? HorizontalTrace(plot) :
                    Envelope(Recording.BaselineAt, ChartTop);
                DrawReference(g, points, plot.Right + 4, legendY, "基线", BaselineInk, DashStyle.Dot);
            }
        }

        private static void DrawReference(Graphics g, PointF[] points, int legendX, int legendY,
            string name, Color ink, DashStyle style)
        {
            using (var pen = new Pen(ink, 1.4f) { DashStyle = style })
            using (var dot = new SolidBrush(ink))
            {
                if (points.Length > 1)
                    g.DrawLines(pen, points);
                else
                    g.FillEllipse(dot, points[0].X - 2, points[0].Y - 2, 4, 4);
            }
            Theme.Label(g, name, Theme.Tick, ink, new Rectangle(legendX, legendY, 42, 15));
        }

        private PointF[] HorizontalTrace(Rectangle plot, bool showAcrossPlot = true)
        {
            float y = YAtVoltage(0) - ChartTop;
            var start = new PointF(plot.Left, y);
            return showAcrossPlot ? new[] { start, new PointF(plot.Right, y) } : new[] { start };
        }

        private void DrawSampleMarkers(Graphics g, int offsetY)
        {
            ChannelSamples samples = Recording.SamplesFor(SelectedChannel);
            if (samples.Count == 0 || samples.Count - 1 > graph.Width / MinimumMarkerSpacing)
                return;

            double previousX = double.NegativeInfinity;
            for (int index = 0; index < samples.Count; index++)
            {
                double x = XAtOffset(samples.OffsetAt(index));
                if (x - previousX < MinimumMarkerSpacing)
                    return;
                previousX = x;
            }

            using (var outline = new SolidBrush(Theme.Background))
            using (var fill = new SolidBrush(Palette.Trace))
            {
                for (int index = 0; index < samples.Count; index++)
                {
                    double offset = samples.OffsetAt(index);
                    double voltage = samples.VoltageAt(index);
                    if (Recording.HasBaseline && UseBaselineOrigin)
                        voltage = Recording.VoltageDifference(voltage, Recording.BaselineAtOffset(offset));
                    float x = (float)XAtOffset(offset);
                    float y = YAtVoltage(voltage) - offsetY;
                    g.FillEllipse(outline, x - 3, y - 3, 6, 6);
                    g.FillEllipse(fill, x - 2, y - 2, 4, 4);
                }
            }
        }

        private PointF[] Envelope(Func<int, double> voltageAt, int yOffset)
        {
            var points = new List<PointF>(Math.Min(Recording.Count, graph.Width * 4));
            int begin = 0;
            while (begin < Recording.Count)
            {
                int column = (int)XAt(begin);
                int lowest = begin;
                int highest = begin;
                double low = voltageAt(begin);
                double high = low;
                int end = begin + 1;
                while (end < Recording.Count && (int)XAt(end) == column)
                {
                    double voltage = voltageAt(end);
                    if (voltage < low)
                    {
                        lowest = end;
                        low = voltage;
                    }
                    if (voltage > high)
                    {
                        highest = end;
                        high = voltage;
                    }
                    end++;
                }

                points.Add(PointAt(begin, voltageAt(begin), yOffset));
                int earlier = Math.Min(lowest, highest);
                int later = Math.Max(lowest, highest);
                if (earlier > begin)
                    points.Add(PointAt(earlier, voltageAt(earlier), yOffset));
                if (later > earlier)
                    points.Add(PointAt(later, voltageAt(later), yOffset));
                if (end - 1 > later)
                    points.Add(PointAt(end - 1, voltageAt(end - 1), yOffset));
                begin = end;
            }
            return points.ToArray();
        }

        private double XAt(int frame)
        {
            return XAtOffset(Recording.OffsetAt(frame));
        }

        private double XAtOffset(double offset)
        {
            return graph.X + (Recording.Duration == 0 ? 0 : offset / Recording.Duration * graph.Width);
        }

        private PointF PointAt(int frame, double voltage, int yOffset)
        {
            return new PointF((float)XAt(frame), YAtVoltage(voltage) - yOffset);
        }

        private float YAtVoltage(double voltage)
        {
            return graph.Bottom - (float)(waveformScale.Unit(voltage) * graph.Height);
        }

        private double RangeReferenceVoltage()
        {
            return rangeDragging ? rangeReferenceVoltage : UsesRawOrigin(Recording) ? Recording.BaselineAt(Position) : 0;
        }

        public void SetRangeSelection(bool enabled)
        {
            bool wasArmed = RangeSelectionArmed;
            rangeArmed = enabled;
            if (enabled && scrubbing)
                Capture = false;
            if (!enabled)
                ClearRangeDrag();
            NotifyRangeSelection(wasArmed);
        }

        protected override void OnRecordingChanged()
        {
            SetRangeSelection(false);
            UpdateWaveformScale();
            graph = Rectangle.Empty;
            ClearBackdrop();
        }

        protected override void OnChannelChanged()
        {
            ClearBackdrop();
        }

        protected override void OnPaletteChanged()
        {
            ClearBackdrop();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            if (rangeDragging)
                SetRangeSelection(false);
            graph = Rectangle.Empty;
            ClearBackdrop();
            base.OnSizeChanged(e);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            if (!Enabled)
                SetRangeSelection(false);
            base.OnEnabledChanged(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                ClearBackdrop();
            base.Dispose(disposing);
        }

        private void ClearBackdrop()
        {
            if (backdrop != null)
            {
                backdrop.Dispose();
                backdrop = null;
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (Recording == null || graph.IsEmpty || e.Button != MouseButtons.Left)
                return;

            if (RangeSelectionArmed || (ModifierKeys & Keys.Shift) != 0)
            {
                if (!graph.Contains(e.Location))
                    return;
                Focus();
                bool wasArmed = RangeSelectionArmed;
                rangeReferenceVoltage = RangeReferenceVoltage();
                rangeDragging = true;
                rangeStart = rangeEnd = e.Location;
                Capture = true;
                NotifyRangeSelection(wasArmed);
                return;
            }

            if (!Rectangle.Inflate(graph, 5, 8).Contains(e.Location))
                return;
            Focus();
            Size dragSize = SystemInformation.DragSize;
            scrubClickBounds = new Rectangle(e.X - dragSize.Width / 2, e.Y - dragSize.Height / 2,
                dragSize.Width, dragSize.Height);
            continuousScrub = !SnapClicksToSamples;
            scrubbing = true;
            Capture = true;
            if (ScrubStarted != null)
                ScrubStarted();
            if (continuousScrub)
                SelectTime(e.X, snap: false);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Cursor = scrubbing || rangeDragging || (!graph.IsEmpty && Rectangle.Inflate(graph, 5, 8).Contains(e.Location))
                ? Cursors.Cross : Cursors.Default;
            if (rangeDragging)
            {
                Point next = LimitToGraph(e.Location);
                if (rangeEnd != next)
                {
                    rangeEnd = next;
                    InvalidateRange();
                }
            }
            else if (scrubbing)
            {
                if (!scrubClickBounds.Contains(e.Location))
                    continuousScrub = true;
                if (continuousScrub)
                    SelectTime(e.X, snap: false);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left)
                return;
            if (rangeDragging)
            {
                rangeEnd = LimitToGraph(e.Location);
                double lower;
                double upper;
                if (TryReadSelection(out lower, out upper))
                {
                    SetRangeSelection(false);
                    if (RangeSelected != null)
                        RangeSelected(lower, upper);
                }
                else
                {
                    bool wasArmed = RangeSelectionArmed;
                    ClearRangeDrag();
                    NotifyRangeSelection(wasArmed);
                }
            }
            else if (scrubbing)
            {
                SelectTime(e.X, snap: !continuousScrub && scrubClickBounds.Contains(e.Location));
                Capture = false;
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && rangeDragging)
                SetRangeSelection(false);
            if (!Capture && scrubbing)
            {
                scrubbing = false;
                if (ScrubEnded != null)
                    ScrubEnded();
            }
        }

        private bool TryReadSelection(out double lower, out double upper)
        {
            int top = Math.Min(rangeStart.Y, rangeEnd.Y);
            int bottom = Math.Max(rangeStart.Y, rangeEnd.Y);
            lower = waveformScale.Value((graph.Bottom - bottom) / (double)graph.Height) - rangeReferenceVoltage;
            upper = waveformScale.Value((graph.Bottom - top) / (double)graph.Height) - rangeReferenceVoltage;
            return bottom - top >= 3 && lower < upper && !double.IsInfinity(lower) && !double.IsInfinity(upper);
        }

        private Point LimitToGraph(Point point)
        {
            return new Point(Math.Max(graph.Left, Math.Min(graph.Right, point.X)),
                Math.Max(graph.Top, Math.Min(graph.Bottom, point.Y)));
        }

        private void ClearRangeDrag()
        {
            if (!rangeDragging)
                return;
            rangeDragging = false;
            Capture = false;
        }

        private void NotifyRangeSelection(bool wasArmed)
        {
            if (wasArmed != RangeSelectionArmed && RangeSelectionChanged != null)
                RangeSelectionChanged(RangeSelectionArmed);
            InvalidateRange();
        }

        private void InvalidateRange()
        {
            if (!graph.IsEmpty)
                Invalidate(Rectangle.Inflate(graph, 1, 1));
        }

        private void SelectTime(int x, bool snap)
        {
            if (TimeSelected == null || Recording == null || graph.Width <= 0)
                return;

            int clampedX = Math.Max(graph.Left, Math.Min(graph.Right, x));
            double offset = (clampedX - graph.Left) / (double)graph.Width * Recording.Duration;
            if (snap)
                offset = Recording.SamplesFor(SelectedChannel).NearestOffset(offset);
            TimeSelected(offset);
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keyData)
        {
            if (keyData == Keys.Escape && RangeSelectionArmed)
            {
                SetRangeSelection(false);
                return true;
            }
            return base.ProcessCmdKey(ref message, keyData);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            Invalidate();
        }
    }
}
