using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SpaceSignal
{
    internal static class Theme
    {
        public static readonly Color Background = Hex(0xF7F5EF);
        public static readonly Color Card = Hex(0xFDFCF8);
        public static readonly Color Plot = Hex(0xF0EDE6);
        public static readonly Color Line = Hex(0xDAD5CA);
        public static readonly Color Grid = Hex(0xDED9D0);
        public static readonly Color Axis = Hex(0x817971);
        public static readonly Color ControlLine = Hex(0xC0B9AC);
        public static readonly Color Text = Hex(0x292A29);
        public static readonly Color Muted = Hex(0x625F59);
        public static readonly Color Accent = Hex(0x863F32);
        public static readonly Color AccentDark = Hex(0x6E3026);
        public static readonly Color Selected = Hex(0xF1E5DF);
        public static readonly Color Active = Hex(0x42604F);
        public static readonly Color Peak = Hex(0xA36828);

        public static readonly Color Scene = Hex(0x343937);
        public static readonly Color SceneFloor = Hex(0x3B4440);
        public static readonly Color SceneGrid = Hex(0x565F59);
        public static readonly Color SceneAxis = Hex(0x9AA79D);
        public static readonly Color SceneText = Hex(0xF1F0E7);
        public static readonly Color SceneMuted = Hex(0xCDD3C9);

        public static readonly Font Title = new Font("Microsoft YaHei UI", 19f, FontStyle.Bold, GraphicsUnit.Pixel);
        public static readonly Font Heading = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold, GraphicsUnit.Pixel);
        public static readonly Font Caption = new Font("Microsoft YaHei UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
        public static readonly Font Control = new Font("Microsoft YaHei UI", 13f, FontStyle.Regular, GraphicsUnit.Pixel);
        public static readonly Font Metric = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel);
        public static readonly Font Number = new Font("Consolas", 18f, FontStyle.Bold, GraphicsUnit.Pixel);
        public static readonly Font Tick = new Font("Consolas", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
        public static readonly Font NumberSmall = new Font("Consolas", 15f, FontStyle.Regular, GraphicsUnit.Pixel);

        public static Color Hex(int value)
        {
            return Color.FromArgb((value >> 16) & 255, (value >> 8) & 255, value & 255);
        }

        public static Color Mix(Color a, Color b, double ratio)
        {
            return Color.FromArgb(
                (int)Math.Round(a.R + (b.R - a.R) * ratio),
                (int)Math.Round(a.G + (b.G - a.G) * ratio),
                (int)Math.Round(a.B + (b.B - a.B) * ratio));
        }

        public static Color OverHeat(Color color)
        {
            return Luminance(color) > 0.188 ? Hex(0x131412) : Color.White;
        }

        public static Color EmptyChannelText(Color background)
        {
            const double minimumContrast = 4.5;
            double backgroundLight = Luminance(background) + 0.05;
            bool useLightInk = 1.05 / backgroundLight >= backgroundLight / 0.05;
            Color ink = useLightInk ? Hex(0xFFFF82) : Hex(0x4A1674);
            Color fallback = useLightInk ? Color.White : Color.Black;
            double limit = useLightInk ? backgroundLight * minimumContrast : backgroundLight / minimumContrast;
            double inkLight = Luminance(ink) + 0.05;
            while (useLightInk ? inkLight < limit : inkLight > limit)
            {
                ink = Mix(ink, fallback, 0.55);
                inkLight = Luminance(ink) + 0.05;
            }
            return ink;
        }

        private static double Luminance(Color color)
        {
            return Linear(color.R) * 0.2126 + Linear(color.G) * 0.7152 + Linear(color.B) * 0.0722;
        }

        private static double Linear(byte value)
        {
            double srgb = value / 255.0;
            return srgb <= 0.04045 ? srgb / 12.92 : Math.Pow((srgb + 0.055) / 1.055, 2.4);
        }

        public static void Prepare(Graphics graphics)
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
        }

        public static void Label(IDeviceContext graphics, string text, Font font, Color color,
            Rectangle bounds, TextFormatFlags align = TextFormatFlags.Left)
        {
            if (bounds.Width < 1 || bounds.Height < 1)
                return;
            TextRenderer.DrawText(graphics, text, font, bounds, color,
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | align);
        }

        public static void Box(Graphics graphics, Rectangle bounds, int radius, Color background, Color outline)
        {
            if (bounds.Width < 2 || bounds.Height < 2)
                return;
            int diameter = radius * 2;
            Rectangle box = bounds;
            box.Width--;
            box.Height--;
            using (var shape = new GraphicsPath())
            using (var brush = new SolidBrush(background))
            using (var pen = new Pen(outline))
            {
                shape.AddArc(box.Left, box.Top, diameter, diameter, 180, 90);
                shape.AddArc(box.Right - diameter, box.Top, diameter, diameter, 270, 90);
                shape.AddArc(box.Right - diameter, box.Bottom - diameter, diameter, diameter, 0, 90);
                shape.AddArc(box.Left, box.Bottom - diameter, diameter, diameter, 90, 90);
                shape.CloseFigure();
                graphics.FillPath(brush, shape);
                graphics.DrawPath(pen, shape);
            }
        }

        public static void CardTitle(Graphics graphics, string title)
        {
            Label(graphics, title, Heading, Text, new Rectangle(16, 6, 192, 32));
        }
    }

    internal enum Glyph
    {
        None, Folder, Play, Pause, Restart, Loop, Chevron, UpChevron, ResetView, Peak, Expand, Restore,
        RotateRight, FlipHorizontal, FlipVertical, ViewTop, ViewFront, ViewSide, FitView, CompactGrid
    }

    internal sealed class ActionButton : Button
    {
        private bool hovered;
        private bool pressed;
        private Glyph glyph;
        private bool selected;
        private ColorPreset preview;

        public ActionButton(string text, Glyph symbol, bool primary = false)
        {
            Text = text;
            glyph = symbol;
            Primary = primary;
            BackColor = Theme.Card;
            ForeColor = Theme.Text;
            Font = Theme.Control;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer, true);
        }

        private bool Primary { get; set; }

        public Glyph Symbol
        {
            set { glyph = value; Invalidate(); }
        }

        public bool Selected
        {
            set { selected = value; Invalidate(); }
        }

        public ColorPreset Preview
        {
            set { preview = value; Invalidate(); }
        }

        protected override void WndProc(ref Message m)
        {
            bool movedOrResized = WindowRepaint.GeometryChanged(ref m);
            base.WndProc(ref m);
            if (movedOrResized && Visible)
                Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.Clear(BackColor);
            Theme.Prepare(graphics);
            Color fill = Primary ? Theme.Accent : Theme.Card;
            Color outline = Primary ? fill : Theme.ControlLine;
            Color ink = Primary ? Theme.Card : Theme.Text;
            if (selected)
            {
                fill = Theme.Selected;
                outline = Theme.Accent;
                ink = Theme.Accent;
            }
            if (hovered && Enabled)
                fill = Primary ? Theme.AccentDark : Theme.Plot;
            if (pressed && Enabled)
                fill = Theme.Mix(fill, Color.Black, 0.075);
            if (!Enabled)
            {
                fill = Theme.Plot;
                outline = Theme.Line;
                ink = Theme.Muted;
            }
            if (Focused && ShowFocusCues)
                outline = Primary ? Color.White : Theme.Accent;

            Theme.Box(graphics, ClientRectangle, 3, fill, outline);
            if (glyph != Glyph.None && Text.Length == 0 && preview == null)
            {
                DrawGlyph(graphics, glyph, ink, (Width - 14) / 2, (Height - 14) / 2);
                return;
            }
            int textWidth = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
            bool hasIcon = glyph != Glyph.None;
            int symbolWidth = hasIcon ? 20 : 0;
            int left = Math.Max(7, (Width - textWidth - symbolWidth - (preview == null ? 0 : 33)) / 2);
            if (preview != null)
            {
                preview.DrawGradient(graphics, new Rectangle(left, (Height - 9) / 2, 27, 9));
                left += 33;
            }
            int labelX = glyph == Glyph.Chevron ? left : left + symbolWidth;
            if (hasIcon)
            {
                int iconX = glyph == Glyph.Chevron ? left + textWidth + 6 : left;
                DrawGlyph(graphics, glyph, ink, iconX, (Height - 14) / 2);
            }
            Theme.Label(graphics, Text, Font, ink, new Rectangle(labelX, 0, Width - labelX, Height));
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            hovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hovered = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            pressed = e.Button == MouseButtons.Left;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            pressed = false;
            Invalidate();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            pressed = false;
            Invalidate();
        }

        private static void DrawGlyph(Graphics graphics, Glyph symbol, Color color, int x, int y)
        {
            GraphicsState state = graphics.Save();
            graphics.TranslateTransform(x, y);
            using (var brush = new SolidBrush(color))
            using (var pen = new Pen(color, 1.35f))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                switch (symbol)
                {
                    case Glyph.Folder:
                        graphics.DrawPolygon(pen, new[]
                        {
                            new PointF(1, 11.5f), new PointF(1, 3), new PointF(5.5f, 3),
                            new PointF(7, 4.5f), new PointF(13.5f, 4.5f), new PointF(13.5f, 11.5f)
                        });
                        break;
                    case Glyph.Play:
                        graphics.FillPolygon(brush, new[] { new Point(3, 1), new Point(12, 7), new Point(3, 13) });
                        break;
                    case Glyph.Pause:
                        graphics.FillRectangle(brush, 3, 2, 3, 10);
                        graphics.FillRectangle(brush, 9, 2, 3, 10);
                        break;
                    case Glyph.Restart:
                        graphics.DrawLine(pen, 2, 2, 2, 12);
                        graphics.FillPolygon(brush, new[] { new Point(11, 1), new Point(3, 7), new Point(11, 13) });
                        break;
                    case Glyph.Loop:
                        graphics.DrawArc(pen, 2, 2, 10, 10, 200, 145);
                        graphics.DrawArc(pen, 2, 2, 10, 10, 20, 145);
                        graphics.DrawLines(pen, new[] { new PointF(12.5f, 2.5f), new PointF(12, 6.2f), new PointF(8.6f, 5) });
                        graphics.DrawLines(pen, new[] { new PointF(1.5f, 11.5f), new PointF(2, 7.8f), new PointF(5.4f, 9) });
                        break;
                    case Glyph.Chevron:
                        graphics.DrawLines(pen, new[] { new Point(3, 5), new Point(7, 9), new Point(11, 5) });
                        break;
                    case Glyph.UpChevron:
                        graphics.DrawLines(pen, new[] { new Point(3, 9), new Point(7, 5), new Point(11, 9) });
                        break;
                    case Glyph.RotateRight:
                        graphics.DrawLine(pen, 2, 3, 7, 3);
                        graphics.DrawArc(pen, 3, 3, 8, 8, -90, 90);
                        graphics.DrawLine(pen, 11, 7, 11, 11);
                        graphics.DrawLines(pen, new[] { new Point(8, 8), new Point(11, 11), new Point(14, 8) });
                        break;
                    case Glyph.FlipHorizontal:
                        graphics.DrawLine(pen, 7, 1, 7, 13);
                        graphics.DrawPolygon(pen, new[] { new Point(1, 10), new Point(1, 4), new Point(4, 10) });
                        graphics.DrawPolygon(pen, new[] { new Point(13, 10), new Point(13, 4), new Point(10, 10) });
                        break;
                    case Glyph.FlipVertical:
                        graphics.DrawLine(pen, 1, 7, 13, 7);
                        graphics.DrawPolygon(pen, new[] { new Point(4, 1), new Point(10, 1), new Point(4, 4) });
                        graphics.DrawPolygon(pen, new[] { new Point(4, 13), new Point(10, 13), new Point(4, 10) });
                        break;
                    case Glyph.ViewTop:
                    case Glyph.ViewFront:
                    case Glyph.ViewSide:
                        DrawViewGlyph(graphics, symbol, pen);
                        break;
                    case Glyph.FitView:
                        graphics.DrawEllipse(pen, 1, 1, 9, 9);
                        graphics.DrawLine(pen, 9, 9, 13, 13);
                        graphics.DrawLine(pen, 3.5f, 5.5f, 7.5f, 5.5f);
                        graphics.DrawLine(pen, 5.5f, 3.5f, 5.5f, 7.5f);
                        break;
                    case Glyph.CompactGrid:
                        graphics.DrawRectangle(pen, 2, 2, 10, 10);
                        graphics.DrawLine(pen, 7, 2, 7, 12);
                        graphics.DrawLine(pen, 2, 7, 12, 7);
                        break;
                    case Glyph.ResetView:
                        graphics.DrawArc(pen, 2, 2, 10, 10, -130, 280);
                        graphics.DrawLines(pen, new[] { new Point(2, 2), new Point(2, 6), new Point(6, 6) });
                        break;
                    case Glyph.Peak:
                        using (var marker = new SolidBrush(Theme.Peak))
                            graphics.FillEllipse(marker, 4, 4, 6, 6);
                        break;
                    case Glyph.Expand:
                        graphics.DrawLines(pen, new[] { new Point(2, 5), new Point(2, 2), new Point(5, 2) });
                        graphics.DrawLines(pen, new[] { new Point(9, 2), new Point(12, 2), new Point(12, 5) });
                        graphics.DrawLines(pen, new[] { new Point(12, 9), new Point(12, 12), new Point(9, 12) });
                        graphics.DrawLines(pen, new[] { new Point(5, 12), new Point(2, 12), new Point(2, 9) });
                        break;
                    case Glyph.Restore:
                        graphics.DrawRectangle(pen, 2, 3, 10, 8);
                        graphics.DrawLine(pen, 6, 3, 6, 11);
                        break;
                }
            }
            graphics.Restore(state);
        }

        private static void DrawViewGlyph(Graphics graphics, Glyph symbol, Pen pen)
        {
            var left = new Point(1, 4);
            var back = new Point(6, 1);
            var right = new Point(13, 3);
            var middle = new Point(8, 6);
            var lowerLeft = new Point(1, 11);
            var lowerMiddle = new Point(8, 13);
            var lowerRight = new Point(13, 10);
            Point[] face;
            if (symbol == Glyph.ViewTop)
                face = new[] { left, back, right, middle };
            else if (symbol == Glyph.ViewFront)
                face = new[] { left, middle, lowerMiddle, lowerLeft };
            else
                face = new[] { middle, right, lowerRight, lowerMiddle };
            using (var fill = new SolidBrush(Color.FromArgb(115, pen.Color)))
                graphics.FillPolygon(fill, face);
            graphics.DrawPolygon(pen, new[] { left, back, right, lowerRight, lowerMiddle, lowerLeft });
            graphics.DrawLines(pen, new[] { left, middle, right });
            graphics.DrawLine(pen, middle, lowerMiddle);
        }
    }

    internal abstract class BufferedCanvas : System.Windows.Forms.Control
    {
        protected BufferedCanvas()
        {
            BackColor = Theme.Background;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            TabStop = false;
        }

        protected override void WndProc(ref Message m)
        {
            bool movedOrResized = WindowRepaint.GeometryChanged(ref m);
            base.WndProc(ref m);
            if (movedOrResized && Visible)
                Invalidate(true);
        }
    }
}
