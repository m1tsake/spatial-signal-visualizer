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

        public static void Triangle(Graphics g, Pen pen, PointF a, PointF b, PointF c,
            double va, double vb, double vc, ColorPreset palette)
        {
            double low = Math.Min(va, Math.Min(vb, vc));
            double high = Math.Max(va, Math.Max(vb, vc));
            if (low == high)
                return;
            for (int i = 1; i < Divisions; i++)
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
                pen.Color = palette == null ? Theme.SceneText : Ink(palette.At(level));
                g.DrawLine(pen, first, second);
            }
        }

        // A one-dimensional profile intersects each horizontal plane at a point.
        public static void Profile(Graphics g, Pen pen, PointF a, PointF b, double va, double vb)
        {
            for (int i = 1; i < Divisions; i++)
            {
                double level = i / (double)Divisions;
                if ((va < level) == (vb < level))
                    continue;
                PointF point = Between(a, b, (level - va) / (vb - va));
                pen.Color = Theme.SceneText;
                g.DrawEllipse(pen, point.X - 2, point.Y - 2, 4, 4);
            }
        }
    }
}
