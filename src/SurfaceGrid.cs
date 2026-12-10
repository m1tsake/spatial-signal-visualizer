namespace SpaceSignal
{
    internal sealed class SurfaceGrid
    {
        public const int Border = -2;
        public const int Missing = -1;
        public readonly int Rows;
        public readonly int Columns;
        public readonly bool Padded;
        public readonly bool SkipEmptyChannels;
        public readonly int[] Channels;

        public SurfaceGrid(Recording recording, bool padded, bool skipEmptyChannels)
        {
            Padded = padded;
            SkipEmptyChannels = skipEmptyChannels;
            int offset = padded ? 1 : 0;
            Rows = recording.Rows + offset * 2;
            Columns = recording.Columns + offset * 2;
            Channels = new int[Rows * Columns];
            for (int row = 0; row < Rows; row++)
            {
                for (int column = 0; column < Columns; column++)
                {
                    bool border = padded && (row == 0 || column == 0 || row == Rows - 1 || column == Columns - 1);
                    Channels[row * Columns + column] = border ? Border :
                        recording.RenderChannelAt(column - offset, row - offset, skipEmptyChannels);
                }
            }
        }

        public double X(int column) { return AxisPosition(column, Columns); }
        public double Y(int row) { return AxisPosition(row, Rows); }

        public int VertexFor(SensorPosition sensor)
        {
            int offset = Padded ? 1 : 0;
            return (sensor.Row + offset) * Columns + sensor.Column + offset;
        }

        private double AxisPosition(int index, int length)
        {
            if (!Padded)
                return index + 0.5 - length * 0.5;

            // Place the baseline supports at the outside edges of the outer grid cells.
            double half = (length - 2) * 0.5;
            if (index == 0)
                return -half;
            if (index == length - 1)
                return half;
            return index - 0.5 - half;
        }

        public static double PaddedSpacing(int segment, int length)
        {
            return segment == 0 || segment == length - 2 ? 0.5 : 1;
        }
    }
}
