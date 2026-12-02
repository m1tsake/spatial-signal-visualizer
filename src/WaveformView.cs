using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace SpaceSignal
{
    internal sealed class WaveformView : SignalCanvas
    {
        private const int ChartTop = 36;
        private Bitmap backdrop;
        private Rectangle graph;
        private bool scrubbing;
        private bool rangeArmed;
        private bool rangeDragging;
        private Point rangeStart;
        private Point rangeEnd;

        public event Action ScrubStarted;
        public event Action ScrubEnded;
        public event Action<double> TimeSelected;
        public event Action<bool> RangeSelectionChanged;
        public event Action<double, double> RangeSelected;

        public bool RangeSelectionArmed { get { return rangeArmed || rangeDragging; } }

        public WaveformView()
        {
            AccessibleName = "电压波形和回放位置";
            AccessibleDescription = "点击或拖动波形定位。按住 Shift 拖框选择量程，按 Esc 取消。回放热键可以在设置中修改。";
            AccessibleRole = AccessibleRole.Graphic;
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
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
            double voltage = Recording.VoltageAt(Position, SelectedChannel);
            string readout = SignalFormat.Voltage(voltage) + " V";
            Theme.Label(g, readout, Theme.NumberSmall, Theme.Accent, new Rectangle(readoutX, 6, 121, 32));

            if (backdrop == null)
                BuildBackdrop();
            g.DrawImageUnscaled(backdrop, 0, ChartTop);
            DrawManualRange(g);

            var point = new PointF((float)XAtOffset(Recording.OffsetAt(Position)), YAtVoltage(voltage));
            bool atPeak = Position.Fraction == 0 && Position.Frame == Recording.PeakFrameFor(SelectedChannel);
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
            VoltageScale source = Recording.Scale;
            VoltageScale range = DisplayScale;
            if (range == source)
                return;

            if (range.Maximum < source.Minimum || range.Minimum > source.Maximum)
            {
                if (!RangeSelectionArmed)
                    DrawRangeHint(g, "设定量程位于波形纵轴范围之外");
                return;
            }

            float top = YAtVoltage(range.Maximum);
            float bottom = YAtVoltage(range.Minimum);
            using (var fill = new SolidBrush(Color.FromArgb(24, Theme.Accent)))
            using (var line = new Pen(Theme.Accent) { DashStyle = DashStyle.Dash })
            {
                g.FillRectangle(fill, graph.Left, top, graph.Width, bottom - top);
                if (range.Maximum <= source.Maximum)
                    g.DrawLine(line, graph.Left, top, graph.Right, top);
                if (range.Minimum >= source.Minimum)
                    g.DrawLine(line, graph.Left, bottom, graph.Right, bottom);
            }
        }

        private void DrawRangeSelection(Graphics g)
        {
            string hint = "拖框选择电压上下界，Esc 取消";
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
            backdrop = new Bitmap(Width, Height - ChartTop);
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
                        g.DrawString(SignalFormat.VoltageTick(Recording.Scale.Value(fraction), Recording.Scale),
                            Theme.Tick, ink, new Rectangle(4, y - 8, plot.Left - 13, 17), format);
                    }
                    g.DrawRectangle(edge, plot);
                    format.Alignment = StringAlignment.Near;
                    g.DrawString("s", Theme.Tick, ink, new Rectangle(Width - 18, plot.Bottom + 5, 12, 19), format);
                }

                DrawWave(g, plot, ChartTop);
            }
        }

        private void DrawWave(Graphics g, Rectangle plot, int offsetY)
        {
            PointF[] points = Envelope(offsetY);
            PointF peak = PointAt(Recording.PeakFrameFor(SelectedChannel));
            peak.Y -= offsetY;
            using (var stroke = new Pen(Palette.Trace, 1.55f))
            using (var mark = new SolidBrush(Theme.Peak))
            {
                stroke.LineJoin = LineJoin.Round;
                if (points.Length > 1)
                {
                    float ground = plot.Bottom - (float)(plot.Height * Recording.Scale.Unit(0));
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
                g.FillEllipse(mark, peak.X - 3.5f, peak.Y - 3.5f, 7, 7);
            }
        }

        private PointF[] Envelope(int yOffset)
        {
            if (SelectedChannel >= Recording.InputChannelCount)
            {
                float zero = YAtVoltage(0) - yOffset;
                return Recording.Count == 1 ? new[] { new PointF(graph.Left, zero) } :
                    new[] { new PointF(graph.Left, zero), new PointF(graph.Right, zero) };
            }

            var points = new List<PointF>(Math.Min(Recording.Count, graph.Width * 4));
            int begin = 0;
            while (begin < Recording.Count)
            {
                int column = (int)XAt(begin);
                int lowest = begin;
                int highest = begin;
                int end = begin + 1;
                while (end < Recording.Count && (int)XAt(end) == column)
                {
                    double voltage = Recording.VoltageAt(end, SelectedChannel);
                    if (voltage < Recording.VoltageAt(lowest, SelectedChannel))
                        lowest = end;
                    if (voltage > Recording.VoltageAt(highest, SelectedChannel))
                        highest = end;
                    end++;
                }

                AddVertex(points, begin, yOffset);
                int earlier = Math.Min(lowest, highest);
                int later = Math.Max(lowest, highest);
                if (earlier > begin)
                    AddVertex(points, earlier, yOffset);
                if (later > earlier)
                    AddVertex(points, later, yOffset);
                if (end - 1 > later)
                    AddVertex(points, end - 1, yOffset);
                begin = end;
            }
            return points.ToArray();
        }

        private void AddVertex(List<PointF> points, int frame, int yOffset)
        {
            PointF point = PointAt(frame);
            points.Add(new PointF(point.X, point.Y - yOffset));
        }

        private double XAt(int frame)
        {
            return XAtOffset(Recording.OffsetAt(frame));
        }

        private double XAtOffset(double offset)
        {
            return graph.X + (Recording.Duration == 0 ? 0 : offset / Recording.Duration * graph.Width);
        }

        private PointF PointAt(int frame)
        {
            return new PointF((float)XAt(frame), YAtVoltage(Recording.VoltageAt(frame, SelectedChannel)));
        }

        private float YAtVoltage(double voltage)
        {
            return graph.Bottom - (float)(Recording.Scale.Unit(voltage) * graph.Height);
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
                rangeDragging = true;
                rangeStart = rangeEnd = e.Location;
                Capture = true;
                NotifyRangeSelection(wasArmed);
                return;
            }

            if (!Rectangle.Inflate(graph, 5, 8).Contains(e.Location))
                return;
            Focus();
            scrubbing = true;
            Capture = true;
            if (ScrubStarted != null)
                ScrubStarted();
            SelectTime(e.X);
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
                SelectTime(e.X);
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
                SelectTime(e.X);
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
            lower = Recording.Scale.Value((graph.Bottom - bottom) / (double)graph.Height);
            upper = Recording.Scale.Value((graph.Bottom - top) / (double)graph.Height);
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

        private void SelectTime(int x)
        {
            if (TimeSelected != null)
                TimeSelected((x - graph.Left) / (double)graph.Width * Recording.Duration);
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
