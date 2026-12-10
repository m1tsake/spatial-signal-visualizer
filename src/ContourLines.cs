using System;
using System.Drawing;

namespace SpaceSignal
{
    internal static class ContourLines
    {
        public const int Divisions = 10;

        public static Color Ink(Color background)
        {
            return background.R * 0.299 + background.G * 0.587 + background.B * 0.114 < 135
                ? Theme.SceneText : Theme.Text;
        }

        public static PointF Between(PointF a, PointF b, double fraction)
        {
            return new PointF((float)(a.X + (b.X - a.X) * fraction),
                (float)(a.Y + (b.Y - a.Y) * fraction));
        }

        public static void Levels(double low, double high, double hiddenEdge, out int first, out int last)
        {
            const double tolerance = 1e-12;
            first = Math.Max(1, (int)Math.Ceiling(low * Divisions));
            last = Math.Min(Divisions - 1, (int)Math.Floor(high * Divisions));
            if (hiddenEdge <= low + tolerance && Math.Abs(first / (double)Divisions - hiddenEdge) <= tolerance)
                first++;
            if (hiddenEdge >= high - tolerance && Math.Abs(last / (double)Divisions - hiddenEdge) <= tolerance)
                last--;
        }

        public static double HiddenEdge(double a, bool borderA, double b, bool borderB, bool borderC)
        {
            if (borderA && (borderB || borderC))
                return a;
            return borderB && borderC ? b : double.NaN;
        }

        public static double BorderLevel(double a, bool borderA, double b, bool borderB, double c, bool borderC)
        {
            if (borderA)
                return a;
            if (borderB)
                return b;
            return borderC ? c : double.NaN;
        }

        public static void Triangle(Graphics g, Pen pen, PointF a, PointF b, PointF c,
            double va, double vb, double vc, ColorPreset palette, GpuSurfaceRenderer gpu, double hiddenEdge)
        {
            double low = Math.Min(va, Math.Min(vb, vc));
            double high = Math.Max(va, Math.Max(vb, vc));
            if (low == high)
                return;
            float width = gpu == null ? 0 : pen.Width;
            int firstLevel, lastLevel;
            Levels(low, high, hiddenEdge, out firstLevel, out lastLevel);
            for (int i = firstLevel; i <= lastLevel; i++)
            {
                double level = i / (double)Divisions;
                if (level < low || level > high)
                    continue;
                // At a local minimum keep an entire coincident edge, too.
                bool aboveA = level == low ? va > level : va >= level;
                bool aboveB = level == low ? vb > level : vb >= level;
                bool aboveC = level == low ? vc > level : vc >= level;
                PointF first, second;
                if (aboveA == aboveB)
                {
                    first = Between(c, a, (level - vc) / (va - vc));
                    second = Between(c, b, (level - vc) / (vb - vc));
                }
                else if (aboveA == aboveC)
                {
                    first = Between(b, a, (level - vb) / (va - vb));
                    second = Between(b, c, (level - vb) / (vc - vb));
                }
                else
                {
                    first = Between(a, b, (level - va) / (vb - va));
                    second = Between(a, c, (level - va) / (vc - va));
                }
                Color color = palette == null ? Theme.SceneText : Ink(palette.At(level));
                if (gpu == null)
                {
                    pen.Color = color;
                    g.DrawLine(pen, first, second);
                }
                else
                {
                    gpu.AddStroke(first, second, width, color);
                }
            }
        }

        // A one-dimensional profile intersects each horizontal plane at a point.
        public static void Profile(Graphics g, Pen pen, PointF a, PointF b, double va, double vb,
            GpuSurfaceRenderer gpu = null)
        {
            const float radius = 2;
            float width = gpu == null ? 0 : pen.Width;
            for (int i = 1; i < Divisions; i++)
            {
                double level = i / (double)Divisions;
                if ((va < level) == (vb < level))
                    continue;
                PointF point = Between(a, b, (level - va) / (vb - va));
                if (gpu == null)
                {
                    pen.Color = Theme.SceneText;
                    g.DrawEllipse(pen, point.X - radius, point.Y - radius, radius * 2, radius * 2);
                }
                else
                {
                    gpu.AddRing(point, radius, width, Theme.SceneText);
                }
            }
        }
    }
}
