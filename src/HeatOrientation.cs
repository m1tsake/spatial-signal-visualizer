using System;
using System.Drawing;

namespace SpaceSignal
{
    internal struct HeatOrientation : IEquatable<HeatOrientation>
    {
        public HeatOrientation(int quarterTurns, bool mirrored) : this()
        {
            QuarterTurns = (quarterTurns % 4 + 4) % 4;
            Mirrored = mirrored;
        }

        public int QuarterTurns { get; private set; }
        public bool Mirrored { get; private set; }
        public bool IsIdentity { get { return QuarterTurns == 0 && !Mirrored; } }
        public bool SwapsAxes { get { return QuarterTurns % 2 != 0; } }

        public HeatOrientation Rotate(int quarterTurns)
        {
            int turns = quarterTurns % 4;
            // After a screen mirror, a clockwise screen turn reverses the original rotation.
            return new HeatOrientation(QuarterTurns + (Mirrored ? -turns : turns), Mirrored);
        }

        public HeatOrientation FlipHorizontal()
        {
            return new HeatOrientation(QuarterTurns, !Mirrored);
        }

        public HeatOrientation FlipVertical()
        {
            return new HeatOrientation(QuarterTurns + 2, !Mirrored);
        }

        public Size DisplaySize(Size sourceSize)
        {
            return SwapsAxes ? new Size(sourceSize.Height, sourceSize.Width) : sourceSize;
        }

        public Point ToDisplay(Point source, Size sourceSize)
        {
            Point cell = Turn(source, sourceSize, QuarterTurns);
            if (Mirrored)
                cell.X = DisplaySize(sourceSize).Width - 1 - cell.X;
            return cell;
        }

        public Point ToSource(Point cell, Size sourceSize)
        {
            Size displaySize = DisplaySize(sourceSize);
            if (Mirrored)
                cell.X = displaySize.Width - 1 - cell.X;
            return Turn(cell, displaySize, (4 - QuarterTurns) % 4);
        }

        public bool Equals(HeatOrientation other)
        {
            return QuarterTurns == other.QuarterTurns && Mirrored == other.Mirrored;
        }

        public override bool Equals(object obj)
        {
            return obj is HeatOrientation && Equals((HeatOrientation)obj);
        }

        public override int GetHashCode()
        {
            return QuarterTurns + (Mirrored ? 4 : 0);
        }

        private static Point Turn(Point cell, Size size, int turns)
        {
            switch (turns)
            {
                case 1: return new Point(size.Height - 1 - cell.Y, cell.X);
                case 2: return new Point(size.Width - 1 - cell.X, size.Height - 1 - cell.Y);
                case 3: return new Point(cell.Y, size.Width - 1 - cell.X);
                default: return cell;
            }
        }
    }
}
