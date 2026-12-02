using System;
using System.Globalization;
using System.Linq;

namespace SpaceSignal
{
    internal sealed class ChannelSource
    {
        public readonly string Name;
        public readonly string Path;
        public readonly double[] Times;
        public readonly string[] ChannelNames;
        public readonly double[][] Voltages;

        public ChannelSource(string name, string path, double[] times, string[] channelNames, double[][] voltages)
        {
            Name = name;
            Path = path;
            Times = times;
            ChannelNames = channelNames;
            Voltages = voltages;
        }

        public string DescribeChannel(int index)
        {
            string number = "第 " + (index + 1) + " 路";
            string name = ChannelNames[index];
            return string.IsNullOrEmpty(name) ? number : number + " · " + name;
        }

        public double[] Align(int index, double[] target)
        {
            double[] signal = Voltages[index];
            if (ReferenceEquals(Times, target) || Times.SequenceEqual(target))
                return signal;

            var aligned = new double[target.Length];
            int right = Array.BinarySearch(Times, target[0]);
            if (right < 0)
                right = ~right;
            for (int frame = 0; frame < target.Length; frame++)
            {
                double time = target[frame];
                while (Times[right] < time)
                    right++;
                if (Times[right] == time)
                {
                    aligned[frame] = signal[right];
                    continue;
                }

                double ratio = (time - Times[right - 1]) / (Times[right] - Times[right - 1]);
                aligned[frame] = signal[right - 1] * (1 - ratio) + signal[right] * ratio;
            }
            return aligned;
        }

        public override string ToString()
        {
            return Path == null ? Name : Name + "  ·  " + System.IO.Path.GetDirectoryName(Path);
        }
    }

    internal sealed class ChannelInput
    {
        public readonly ChannelSource Source;
        public readonly int Index;

        public ChannelInput(ChannelSource source, int index)
        {
            if (source == null)
                throw new ArgumentNullException("source");
            if (index < 0 || index >= source.ChannelNames.Length)
                throw new ArgumentOutOfRangeException("index");
            Source = source;
            Index = index;
        }

        public string Description { get { return Source.Name + " · " + Source.DescribeChannel(Index); } }

        public static string DisplayChannel(int row, int column, int columns)
        {
            return DisplayChannel(row * columns + column);
        }

        public static string DisplayChannel(int index)
        {
            return "CH " + (index + 1).ToString("00", CultureInfo.InvariantCulture);
        }

        public static string Coordinates(int row, int column)
        {
            return "X" + (column + 1) + "Y" + (row + 1);
        }
    }
}
