using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace SpaceSignal
{
    internal sealed class SensorPosition
    {
        public readonly string Name;
        public readonly int Column;
        public readonly int Row;
        public readonly string SourceDescription;

        public SensorPosition(string name, int column, int row, string sourceDescription = null)
        {
            Name = name;
            Column = column;
            Row = row;
            SourceDescription = sourceDescription;
        }
    }

    internal struct SamplePosition : IEquatable<SamplePosition>
    {
        public readonly int Frame;
        public readonly double Fraction;
        private readonly PulsePlayback.RetainedPulse[] retainedPeaks;
        private readonly long pulseTimestamp;

        public SamplePosition(int frame, double fraction = 0)
            : this(frame, fraction, null, 0) { }

        private SamplePosition(int frame, double fraction, PulsePlayback.RetainedPulse[] retainedPeaks, long pulseTimestamp)
        {
            Frame = frame;
            Fraction = fraction;
            this.retainedPeaks = retainedPeaks;
            this.pulseTimestamp = pulseTimestamp;
        }

        // The caller passes a snapshot that will never be modified after publication.
        internal SamplePosition WithRetainedPeaks(PulsePlayback.RetainedPulse[] peaks, long timestamp)
        {
            return new SamplePosition(Frame, Fraction, peaks, timestamp);
        }

        internal double ApplyRetainedPeak(int channel, double voltage)
        {
            if (retainedPeaks == null)
                return voltage;
            double peak = retainedPeaks[channel].ValueAt(pulseTimestamp);
            return Math.Abs(peak) > Math.Abs(voltage) ? peak : voltage;
        }

        public bool Equals(SamplePosition other)
        {
            return Frame == other.Frame && Fraction == other.Fraction && pulseTimestamp == other.pulseTimestamp &&
                ReferenceEquals(retainedPeaks, other.retainedPeaks);
        }

        public override bool Equals(object value)
        {
            return value is SamplePosition && Equals((SamplePosition)value);
        }

        public override int GetHashCode()
        {
            return Frame ^ Fraction.GetHashCode() ^ pulseTimestamp.GetHashCode() ^
                (retainedPeaks == null ? 0 : retainedPeaks.GetHashCode());
        }
    }

    internal struct ChannelSamples
    {
        private readonly double[] times;
        private readonly double[] voltages;
        private readonly int first;
        private readonly int count;
        private readonly double origin;

        internal ChannelSamples(double[] offsets, double[] voltages)
            : this(offsets, voltages, 0, offsets.Length, 0) { }

        private ChannelSamples(double[] times, double[] voltages, int first, int count, double origin)
        {
            this.times = times;
            this.voltages = voltages;
            this.first = first;
            this.count = count;
            this.origin = origin;
        }

        public int Count { get { return count; } }

        public double OffsetAt(int index) { return times[SourceIndex(index)] - origin; }
        public double VoltageAt(int index) { return voltages[SourceIndex(index)]; }

        public double NearestOffset(double offset)
        {
            if (count == 0 || double.IsNaN(offset))
                return offset;

            int low = 0;
            int high = count;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (times[first + middle] - origin < offset)
                    low = middle + 1;
                else
                    high = middle;
            }

            if (low == 0)
                return OffsetAt(0);
            if (low == count)
                return OffsetAt(count - 1);

            double before = OffsetAt(low - 1);
            double after = OffsetAt(low);
            return offset - before <= after - offset ? before : after;
        }

        internal static ChannelSamples During(ChannelInput input, double start, double end)
        {
            double[] times = input.Source.Times;
            int first = Array.BinarySearch(times, start);
            int last = Array.BinarySearch(times, end);
            first = first >= 0 ? first : ~first;
            last = last >= 0 ? last + 1 : ~last;
            return first < last ? new ChannelSamples(times, input.Source.Voltages[input.Index], first, last - first, start)
                : default(ChannelSamples);
        }

        private int SourceIndex(int index)
        {
            if ((uint)index >= (uint)count)
                throw new ArgumentOutOfRangeException("index");
            return first + index;
        }
    }

    internal sealed class Recording
    {
        internal const int MaximumGridSize = 64;
        internal const int MaximumAutomaticChannels = MaximumGridSize * MaximumGridSize;
        private static readonly char[] Spaces = { ' ', '\t' };
        private static readonly string[] TimeHeaders =
            { "时间", "时间(s)", "时间(秒)", "时间[s]", "时间/秒", "time", "time(s)", "time[s]", "t", "t(s)",
              "timestamp", "timestamp(s)", "time_s", "seconds" };
        private static readonly string[] VoltageHeaders =
            { "电压", "电压(v)", "电压(伏)", "电压[v]", "电压/伏", "voltage", "voltage(v)", "voltage[v]", "v" };
        private readonly double[] offsets;
        private readonly double[][] voltages;
        private readonly double[] baselineVoltages;
        private readonly ChannelSamples[] sourceSamples;
        private readonly int[,] channelGrid;
        private readonly int[] peakFrames;
        private readonly int[] rawPeakFrames;

        public readonly string Name;
        public readonly bool IsExample;
        public readonly bool IsCustom;
        public readonly ChannelSource Source;
        public readonly double[] Times;
        public readonly SensorPosition[] Channels;
        public readonly int InputChannelCount;
        public readonly int Columns;
        public readonly int Rows;
        public readonly double SampleRate;
        public readonly VoltageScale Scale;
        public readonly VoltageScale RawScale;
        public readonly double BaselineMinimum;
        public readonly double BaselineMaximum;
        public readonly string BaselineName;
        public readonly int PeakFrame;
        public readonly int PeakChannel;

        private Recording(string name, bool example, double[] times, double[][] voltages,
            SensorPosition[] channels, int columns, int rows, ChannelSource source = null, bool custom = false,
            ChannelSamples[] sourceSamples = null,
            double[] baselineVoltages = null, string baselineName = null)
        {
            Name = name;
            IsExample = example;
            IsCustom = custom;
            Source = source;
            Times = times;
            InputChannelCount = channels.Length;
            Columns = columns;
            Rows = rows;

            channelGrid = new int[rows, columns];
            for (int channel = 0; channel < channels.Length; channel++)
                channelGrid[channels[channel].Row, channels[channel].Column] = channel + 1;

            int cellCount = rows * columns;
            if (InputChannelCount < cellCount)
            {
                // A null signal represents a constant zero without allocating a sample array.
                Array.Resize(ref channels, cellCount);
                Array.Resize(ref voltages, cellCount);
                int channel = InputChannelCount;
                for (int row = 0; row < rows; row++)
                {
                    for (int column = 0; column < columns; column++)
                    {
                        if (channelGrid[row, column] != 0)
                            continue;
                        string label = custom ? ChannelInput.DisplayChannel(row, column, columns) :
                            ChannelInput.DisplayChannel(channel);
                        channels[channel] = new SensorPosition(label, column, row, "未分配 · 默认 0 V");
                        channelGrid[row, column] = channel + 1;
                        channel++;
                    }
                }
            }
            Channels = channels;
            this.voltages = voltages;
            this.sourceSamples = sourceSamples;
            this.baselineVoltages = baselineVoltages;
            BaselineName = baselineName;

            offsets = new double[times.Length];
            for (int index = 0; index < times.Length; index++)
                offsets[index] = times[index] - times[0];
            SampleRate = CalculateSampleRate();

            double minimum = 0;
            double maximum = 0;
            double rawMinimum = 0;
            double rawMaximum = 0;
            if (HasBaseline)
            {
                foreach (double voltage in baselineVoltages)
                {
                    BaselineMinimum = Math.Min(BaselineMinimum, voltage);
                    BaselineMaximum = Math.Max(BaselineMaximum, voltage);
                }
            }
            double peakMagnitude = -1;
            peakFrames = new int[channels.Length];
            rawPeakFrames = HasBaseline ? new int[channels.Length] : peakFrames;
            var peaksBySignal = new Dictionary<double[], SignalPeaks>();
            for (int channel = 0; channel < InputChannelCount; channel++)
            {
                double[] signal = voltages[channel];
                SignalPeaks peaks;
                if (!peaksBySignal.TryGetValue(signal, out peaks))
                {
                    double channelPeakMagnitude = -1;
                    double channelRawPeakMagnitude = -1;
                    for (int frame = 0; frame < signal.Length; frame++)
                    {
                        double voltage = signal[frame];
                        if (HasBaseline)
                        {
                            rawMinimum = Math.Min(rawMinimum, voltage);
                            rawMaximum = Math.Max(rawMaximum, voltage);
                            double rawMagnitude = Math.Abs(voltage);
                            if (rawMagnitude > channelRawPeakMagnitude)
                            {
                                channelRawPeakMagnitude = rawMagnitude;
                                peaks.RawFrame = frame;
                            }
                            voltage = VoltageDifference(voltage, baselineVoltages[frame]);
                        }
                        minimum = Math.Min(minimum, voltage);
                        maximum = Math.Max(maximum, voltage);
                        double magnitude = Math.Abs(voltage);
                        if (magnitude > channelPeakMagnitude)
                        {
                            peaks.Frame = frame;
                            channelPeakMagnitude = magnitude;
                        }
                    }
                    peaksBySignal.Add(signal, peaks);
                }

                peakFrames[channel] = peaks.Frame;
                if (HasBaseline)
                    rawPeakFrames[channel] = peaks.RawFrame;
                double channelMagnitude = Math.Abs(VoltageAt(peaks.Frame, channel));
                if (channelMagnitude > peakMagnitude ||
                    (channelMagnitude == peakMagnitude && peaks.Frame < PeakFrame))
                {
                    peakMagnitude = channelMagnitude;
                    PeakFrame = peaks.Frame;
                    PeakChannel = channel;
                }
            }
            Scale = new VoltageScale(minimum, maximum);
            RawScale = HasBaseline ? new VoltageScale(rawMinimum, rawMaximum) : Scale;
        }

        private struct SignalPeaks
        {
            public int Frame;
            public int RawFrame;
        }

        public bool HasBaseline { get { return baselineVoltages != null; } }

        public int Count { get { return Times.Length; } }
        public double Duration { get { return offsets[offsets.Length - 1]; } }
        public double OffsetAt(int frame) { return offsets[frame]; }

        public double OffsetAt(SamplePosition position)
        {
            double offset = offsets[position.Frame];
            return position.Fraction == 0 ? offset :
                offset + (offsets[position.Frame + 1] - offset) * position.Fraction;
        }

        public double TimeAt(SamplePosition position)
        {
            return ValueAt(Times, position);
        }

        public double VoltageAt(int frame, int channel)
        {
            double[] signal = voltages[channel];
            if (signal == null)
                return 0;
            return HasBaseline ? VoltageDifference(signal[frame], baselineVoltages[frame]) : signal[frame];
        }

        public double VoltageAt(SamplePosition position, int channel)
        {
            double[] signal = voltages[channel];
            if (signal == null)
                return 0;
            double voltage = ValueAt(signal, position);
            if (HasBaseline)
                voltage = VoltageDifference(voltage, BaselineAt(position));
            return position.ApplyRetainedPeak(channel, voltage);
        }

        public double RawVoltageAt(int frame, int channel)
        {
            double[] signal = voltages[channel];
            return signal == null ? 0 : signal[frame];
        }

        public double RawVoltageAt(SamplePosition position, int channel)
        {
            double[] signal = voltages[channel];
            return signal == null ? 0 : ValueAt(signal, position);
        }

        public double BaselineAt(int frame) { return HasBaseline ? baselineVoltages[frame] : 0; }
        public double BaselineAt(SamplePosition position) { return HasBaseline ? ValueAt(baselineVoltages, position) : 0; }

        public double BaselineAtOffset(double offset)
        {
            return BaselineAt(InterpolatedPosition(FrameAt(offset), offset));
        }

        public static double VoltageDifference(double voltage, double baseline)
        {
            double difference = voltage - baseline;
            return double.IsInfinity(difference) ? Math.Sign(difference) * double.MaxValue : difference;
        }

        public ChannelSamples SamplesFor(int channel)
        {
            if ((uint)channel >= (uint)InputChannelCount)
                return default(ChannelSamples);
            return sourceSamples == null ? new ChannelSamples(offsets, voltages[channel]) : sourceSamples[channel];
        }

        internal double PeakVoltageInRange(int channel, int first, int last)
        {
            double[] signal = voltages[channel];
            double peak = 0;
            double magnitude = 0;
            for (int frame = first; frame <= last; frame++)
            {
                double sample = HasBaseline ? VoltageDifference(signal[frame], baselineVoltages[frame]) : signal[frame];
                double absolute = Math.Abs(sample);
                if (absolute >= magnitude)
                {
                    peak = sample;
                    magnitude = absolute;
                }
            }
            return peak;
        }

        private static double ValueAt(double[] values, SamplePosition position)
        {
            double before = values[position.Frame];
            if (position.Fraction == 0)
                return before;
            double after = values[position.Frame + 1];
            if (Math.Sign(before) == Math.Sign(after))
                return before + (after - before) * position.Fraction;
            // An opposite-sign span can overflow even when both samples are finite.
            return before * (1 - position.Fraction) + after * position.Fraction;
        }

        public SamplePosition InterpolatedPosition(int frame, double offset)
        {
            if (frame >= Count - 1 || offset <= offsets[frame])
                return new SamplePosition(frame);
            double fraction = (offset - offsets[frame]) / (offsets[frame + 1] - offsets[frame]);
            return new SamplePosition(frame, fraction);
        }

        public int PeakFrameFor(int channel) { return peakFrames[channel]; }
        public int RawPeakFrameFor(int channel) { return rawPeakFrames[channel]; }

        public int ChannelAt(int column, int row)
        {
            if (column < 0 || column >= Columns || row < 0 || row >= Rows)
                return -1;
            return channelGrid[row, column] - 1;
        }

        public int RenderChannelAt(int column, int row, bool skipEmptyChannels)
        {
            int channel = ChannelAt(column, row);
            return skipEmptyChannels && channel >= InputChannelCount ? -1 : channel;
        }

        public int FrameAt(double offset)
        {
            int index = Array.BinarySearch(offsets, offset);
            return index >= 0 ? index : Math.Max(0, ~index - 1);
        }

        public static Recording LoadExample()
        {
            return LoadResource("Example.CustomVoltage", "12_1x1_0p5hz.txt");
        }

        public static Recording LoadGridExample()
        {
            return LoadResource("Example.GridVoltage", "多通道演示.txt");
        }

        private static Recording LoadResource(string resource, string name)
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
            using (var reader = new StreamReader(stream))
                return Parse(reader, name, true);
        }

        public static Recording LoadFile(string path, int? channelCount = null)
        {
            string fullPath = Path.GetFullPath(path);
            return ReadDiskFile(fullPath, reader => Parse(reader, Path.GetFileName(fullPath), false, fullPath, channelCount));
        }

        internal static int? DetectHeaderlessChannelCount(string path)
        {
            return ReadDiskFile(path, reader =>
            {
                int lineNumber = 0;
                TableHeader header;
                bool keepEmptyFields;
                string[] fields = ReadTableStart(reader, false, ref lineNumber, out header, out keepEmptyFields);
                return header == TableHeader.None ? fields.Length - 1 : (int?)null;
            });
        }

        public static ChannelSource LoadChannelSource(string path)
        {
            string fullPath = Path.GetFullPath(path);
            return ReadDiskFile(fullPath, reader =>
            {
                SensorPosition[] positions;
                int columns;
                int rows;
                return ReadTable(reader, Path.GetFileName(fullPath), fullPath, true,
                    out positions, out columns, out rows);
            });
        }

        private static T ReadDiskFile<T>(string path, Func<TextReader, T> read)
        {
            try
            {
                using (var reader = new StreamReader(path, new UTF8Encoding(false, true), true))
                    return read(reader);
            }
            catch (DecoderFallbackException)
            {
                using (var reader = new StreamReader(path, Encoding.GetEncoding("GB18030"), true))
                    return read(reader);
            }
        }

        internal static Recording Parse(TextReader reader, string name, bool example, string path = null,
            int? channelCount = null)
        {
            SensorPosition[] positions;
            int columns;
            int rows;
            ChannelSource source = ReadTable(reader, name, path, false, out positions, out columns, out rows,
                channelCount);
            double[][] signals = source.Voltages;
            if (signals.Length != positions.Length)
                Array.Resize(ref signals, positions.Length);
            return new Recording(name, example, source.Times, signals, positions, columns, rows, source);
        }

        private static ChannelSource ReadTable(TextReader reader, string name, string path, bool custom,
            out SensorPosition[] positions, out int columns, out int rows,
            int? channelCount = null)
        {
            int lineNumber = 0;
            TableHeader header;
            bool keepEmptyFields;
            string[] fields = ReadTableStart(reader, custom, ref lineNumber, out header, out keepEmptyFields);
            int availableChannels = fields.Length - 1;
            if (availableChannels < 1)
                throw new FormatException(string.Format("第 {0} 行至少需要时间和一路电压。", lineNumber));
            if (channelCount.HasValue && (header != TableHeader.None || channelCount.Value < 1 ||
                channelCount.Value > availableChannels))
                throw new FormatException("指定通道数只能用于无表头文件，且应在 1 到文件实际通道数之间。");

            positions = null;
            columns = rows = 1;
            if (!custom)
            {
                positions = header == TableHeader.Channels
                    ? ReadChannelHeaders(fields, lineNumber, out columns, out rows)
                    : ArrangeChannels(channelCount ?? availableChannels, out columns, out rows);
            }

            bool hasHeader = header != TableHeader.None;
            var times = new List<double>();
            var names = new string[availableChannels];
            var values = new List<double>[availableChannels];
            for (int channel = 0; channel < values.Length; channel++)
            {
                if (hasHeader)
                    names[channel] = fields[channel + 1].Trim();
                values[channel] = new List<double>();
            }

            if (hasHeader)
                fields = ReadDataFields(reader, keepEmptyFields, ref lineNumber);
            while (fields != null)
            {
                int expected = values.Length + 1;
                if (fields.Length != expected)
                    throw new FormatException(string.Format(
                        "第 {0} 行有 {1} 列，应为 {2} 列（时间和 {3} 路电压）。",
                        lineNumber, fields.Length, expected, values.Length));

                double time;
                if (!TryReadNumber(fields[0], out time))
                    throw new FormatException(string.Format("第 {0} 行的时间（秒）不是有效数字。", lineNumber));
                if (times.Count > 0 && time <= times[times.Count - 1])
                    throw new FormatException(string.Format("第 {0} 行的时间需要大于上一行。", lineNumber));

                if (times.Count > 0 && double.IsInfinity(time - times[0]))
                    throw new FormatException(string.Format("第 {0} 行的时间超出可显示范围。", lineNumber));

                times.Add(time);
                for (int channel = 0; channel < values.Length; channel++)
                {
                    double value;
                    if (!TryReadNumber(fields[channel + 1], out value))
                        throw new FormatException(string.Format("第 {0} 行第 {1} 列的电压（伏）缺失或不是有效数字。",
                            lineNumber, channel + 2));
                    values[channel].Add(value);
                }
                fields = ReadDataFields(reader, keepEmptyFields, ref lineNumber);
            }

            if (times.Count == 0)
                throw new FormatException("文件中没有找到采样记录。");

            return new ChannelSource(name, path, times.ToArray(), names, Array.ConvertAll(values, signal => signal.ToArray()));
        }

        private static string[] ReadTableStart(TextReader reader, bool custom, ref int lineNumber,
            out TableHeader header, out bool keepEmptyFields)
        {
            string trimmed;
            string line = ReadDataLine(reader, ref lineNumber, out trimmed);
            if (line == null)
                throw new FormatException("文件中没有找到采样记录。");

            string[] fields = SplitFields(line);
            string[] trimmedFields = trimmed.Length == line.Length ? fields : SplitFields(trimmed);
            if (trimmedFields.Length == 2 &&
                Array.IndexOf(TimeHeaders, NormalizeHeader(trimmedFields[0])) >= 0 &&
                Array.IndexOf(VoltageHeaders, NormalizeHeader(trimmedFields[1])) >= 0)
                header = TableHeader.Legacy;
            else
                header = Array.IndexOf(TimeHeaders, NormalizeHeader(fields[0])) >= 0 ? TableHeader.Channels : TableHeader.None;
            keepEmptyFields = header != TableHeader.Legacy && (header == TableHeader.Channels || custom);
            return keepEmptyFields ? fields : trimmedFields;
        }

        private static string[] ReadDataFields(TextReader reader, bool keepEmptyFields, ref int lineNumber)
        {
            string trimmed;
            string line = ReadDataLine(reader, ref lineNumber, out trimmed);
            return line == null ? null : SplitFields(keepEmptyFields ? line : trimmed);
        }

        private static string ReadDataLine(TextReader reader, ref int lineNumber, out string trimmed)
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                lineNumber++;
                trimmed = line.Trim();
                if (trimmed.Length != 0 && !trimmed.StartsWith("#") && !trimmed.StartsWith("//"))
                    return line;
            }
            trimmed = null;
            return null;
        }

        internal static void AutomaticGridSize(int channelCount, out int columns, out int rows)
        {
            if (channelCount < 1 || channelCount > MaximumAutomaticChannels)
                throw new FormatException("自动布局支持 1 到 " + MaximumAutomaticChannels + " 路电压，请手动指定范围内的通道数。");
            columns = channelCount <= 15 ? channelCount : (int)Math.Ceiling(Math.Sqrt(channelCount));
            rows = (channelCount + columns - 1) / columns;
        }

        private static SensorPosition[] ArrangeChannels(int channelCount, out int columns, out int rows)
        {
            AutomaticGridSize(channelCount, out columns, out rows);
            var channels = new SensorPosition[channelCount];
            for (int channel = 0; channel < channels.Length; channel++)
                channels[channel] = new SensorPosition(ChannelInput.DisplayChannel(channel), channel % columns,
                    channel / columns);
            return channels;
        }

        private enum TableHeader { None, Legacy, Channels }

        public static Recording CreateCustom(ChannelInput[,] inputs, ChannelInput baseline = null)
        {
            int rows = inputs.GetLength(0);
            int columns = inputs.GetLength(1);
            if (rows < 1 || rows > MaximumGridSize || columns < 1 || columns > MaximumGridSize)
                throw new ArgumentException("网格的行数和列数各支持 1–" + MaximumGridSize + "。", "inputs");

            var signalsBySource = new Dictionary<ChannelSource, Dictionary<int, double[]>>();
            var positions = new List<SensorPosition>();
            var assigned = new List<ChannelInput>();
            for (int row = 0; row < rows; row++)
            {
                for (int column = 0; column < columns; column++)
                {
                    ChannelInput input = inputs[row, column];
                    if (input == null)
                        continue;

                    if (!signalsBySource.ContainsKey(input.Source))
                        signalsBySource.Add(input.Source, new Dictionary<int, double[]>());
                    assigned.Add(input);
                    positions.Add(new SensorPosition(ChannelInput.DisplayChannel(row, column, columns),
                        column, row, input.Description));
                }
            }

            if (assigned.Count == 0 && baseline == null)
                return new Recording("未接入数据", false, new[] { 0.0 }, new double[0][],
                    new SensorPosition[0], columns, rows, custom: true);

            if (baseline != null && !signalsBySource.ContainsKey(baseline.Source))
                signalsBySource.Add(baseline.Source, new Dictionary<int, double[]>());
            ChannelSource first = assigned.Count > 0 ? assigned[0].Source : baseline.Source;
            double[] times = signalsBySource.Count == 1 ? first.Times : CommonTimes(signalsBySource.Keys);
            var signals = new double[assigned.Count][];
            var sourceSamples = signalsBySource.Count > 1 ? new ChannelSamples[assigned.Count] : null;
            for (int channel = 0; channel < assigned.Count; channel++)
            {
                ChannelInput input = assigned[channel];
                Dictionary<int, double[]> cached = signalsBySource[input.Source];
                if (!cached.TryGetValue(input.Index, out signals[channel]))
                {
                    signals[channel] = input.Source.Align(input.Index, times);
                    cached.Add(input.Index, signals[channel]);
                }
                if (sourceSamples != null)
                    sourceSamples[channel] = ChannelSamples.During(input, times[0], times[times.Length - 1]);
            }

            double[] baselineSignal = null;
            if (baseline != null && !signalsBySource[baseline.Source].TryGetValue(baseline.Index, out baselineSignal))
                baselineSignal = baseline.Source.Align(baseline.Index, times);

            string name = signalsBySource.Count == 1 ? first.Name : signalsBySource.Count + " 个输入文件";
            return new Recording(name, false, times, signals, positions.ToArray(), columns, rows, custom: true,
                sourceSamples: sourceSamples, baselineVoltages: baselineSignal,
                baselineName: baseline == null ? null : baseline.Description);
        }

        private static double[] CommonTimes(IEnumerable<ChannelSource> sources)
        {
            double start = double.NegativeInfinity;
            double end = double.PositiveInfinity;
            foreach (ChannelSource source in sources)
            {
                start = Math.Max(start, source.Times[0]);
                end = Math.Min(end, source.Times[source.Times.Length - 1]);
            }

            if (start > end)
                throw new FormatException("所选文件的时间轴没有重叠，请检查各文件的时间范围。时间单位为秒。");

            // Keep every source sample inside the overlap so narrow peaks survive the merge.
            var combined = new SortedSet<double>();
            foreach (ChannelSource source in sources)
            {
                double[] times = source.Times;
                int index = Array.BinarySearch(times, start);
                if (index < 0)
                    index = ~index;
                for (; index < times.Length && times[index] <= end; index++)
                    combined.Add(times[index]);
            }
            var result = new double[combined.Count];
            combined.CopyTo(result);
            return result;
        }

        private static string[] SplitFields(string line)
        {
            if (line.IndexOf('\t') >= 0)
                return line.Split('\t');
            if (line.IndexOf(',') >= 0)
                return line.Split(',');
            if (line.IndexOf(';') >= 0)
                return line.Split(';');
            return line.Split(Spaces, StringSplitOptions.RemoveEmptyEntries);
        }

        private static SensorPosition[] ReadChannelHeaders(string[] fields, int lineNumber, out int columns, out int rows)
        {
            if (fields.Length < 2)
                throw new FormatException(string.Format("第 {0} 行缺少通道坐标，格式为 X1Y1、X2Y1 等。", lineNumber));

            var channels = new SensorPosition[fields.Length - 1];
            var occupied = new HashSet<int>();
            columns = 0;
            rows = 0;
            for (int channel = 0; channel < channels.Length; channel++)
            {
                string label = NormalizeHeader(fields[channel + 1]);
                int delimiter = label.IndexOf('y');
                int x;
                int y;
                if (label.Length < 4 || label[0] != 'x' || delimiter < 2 || delimiter == label.Length - 1 ||
                    !int.TryParse(label.Substring(1, delimiter - 1), NumberStyles.None, CultureInfo.InvariantCulture, out x) ||
                    !int.TryParse(label.Substring(delimiter + 1), NumberStyles.None, CultureInfo.InvariantCulture, out y) ||
                    x < 1 || x > MaximumGridSize || y < 1 || y > MaximumGridSize)
                {
                    throw new FormatException(string.Format(
                        "第 {0} 行第 {1} 列缺少有效的通道坐标。使用 X1Y1 格式（X、Y 各为 1–{2}），也可以在自定义模式中分配通道。",
                        lineNumber, channel + 2, MaximumGridSize));
                }

                if (!occupied.Add((y - 1) * MaximumGridSize + x - 1))
                    throw new FormatException(string.Format("第 {0} 行第 {1} 列重复使用坐标 X{2}Y{3}。",
                        lineNumber, channel + 2, x, y));

                channels[channel] = new SensorPosition(ChannelInput.DisplayChannel(channel), x - 1, y - 1);
                columns = Math.Max(columns, x);
                rows = Math.Max(rows, y);
            }
            return channels;
        }

        private static string NormalizeHeader(string field)
        {
            return field.Trim().Replace(" ", "").Replace('（', '(').Replace('）', ')').ToLowerInvariant();
        }

        private static bool TryReadNumber(string field, out double number)
        {
            return double.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out number) &&
                !double.IsNaN(number) && !double.IsInfinity(number);
        }

        private double CalculateSampleRate()
        {
            if (Count < 2)
                return double.NaN;

            double period = Duration / (Count - 1);
            for (int index = 1; index < Count; index++)
            {
                if (Math.Abs(Times[index] - Times[index - 1] - period) > period * 0.02)
                    return double.NaN;
            }
            double rate = 1.0 / period;
            return double.IsInfinity(rate) ? double.NaN : rate;
        }
    }

    internal sealed class VoltageScale
    {
        private readonly double magnitude;
        private readonly double start;
        private readonly double span;

        public readonly double Minimum;
        public readonly double Maximum;

        public VoltageScale(double minimum, double maximum)
        {
            Minimum = minimum;
            Maximum = maximum > minimum ? maximum : 1;
            magnitude = Math.Max(Math.Abs(Minimum), Math.Abs(Maximum));
            start = Minimum / magnitude;
            span = Maximum / magnitude - start;
        }

        public double Unit(double voltage)
        {
            return Math.Max(0, Math.Min(1, (voltage / magnitude - start) / span));
        }

        public double Value(double unit)
        {
            return Minimum * (1 - unit) + Maximum * unit;
        }
    }

    internal sealed class PlaybackClock
    {
        private readonly Stopwatch stopwatch = new Stopwatch();
        private double anchor;

        public Recording Recording { get; private set; }
        public int Frame { get; private set; }
        public double Offset { get; private set; }
        public double Speed { get; private set; }
        public long PositionVersion { get; private set; }
        public long LoopCount { get; private set; }
        public bool Loop { get; set; }
        public bool IsPlaying { get { return stopwatch.IsRunning; } }
        public bool AtEnd { get { return Recording.Count > 1 && Offset >= Recording.Duration; } }

        public PlaybackClock(Recording recording)
        {
            Speed = 1;
            SetRecording(recording);
        }

        public void SetRecording(Recording recording)
        {
            stopwatch.Reset();
            Recording = recording;
            LoopCount = 0;
            SeekFrame(recording.IsExample ? recording.PeakFrame : 0);
        }

        public void Play()
        {
            if (IsPlaying || Recording.Count < 2)
                return;
            if (AtEnd)
                SeekFrame(0);
            anchor = Offset;
            stopwatch.Restart();
        }

        public void Pause()
        {
            if (IsPlaying)
                Advance();
            stopwatch.Reset();
            anchor = Offset;
        }

        public void SeekFrame(int frame)
        {
            frame = Math.Max(0, Math.Min(Recording.Count - 1, frame));
            SetPosition(Recording.OffsetAt(frame));
            Frame = frame;
        }

        public void SeekOffset(double offset)
        {
            SetPosition(Math.Max(0, Math.Min(Recording.Duration, offset)));
            Frame = Recording.FrameAt(Offset);
        }

        public void SetSpeed(double speed)
        {
            bool resume = IsPlaying;
            Pause();
            Speed = speed;
            if (resume && !AtEnd)
                Play();
        }

        public bool Advance()
        {
            if (!IsPlaying)
                return false;

            int prior = Frame;
            double elapsed = stopwatch.Elapsed.TotalSeconds;
            double duration = Recording.Duration;
            double offset = anchor + elapsed * Speed;
            if (offset >= duration)
            {
                if (Loop)
                {
                    double crossed = Math.Floor(offset / duration);
                    if (double.IsInfinity(offset))
                    {
                        // Reduce real elapsed time before scaling when playback time has overflowed.
                        double period = duration / Speed;
                        double progress = period > 0 ? (elapsed % period) * Speed : 0;
                        crossed = Math.Floor(elapsed / period);
                        double untilWrap = duration - anchor;
                        if (progress >= untilWrap)
                        {
                            offset = progress - untilWrap;
                            crossed++;
                        }
                        else
                            offset = anchor + progress;
                    }
                    else
                        offset %= duration;
                    LoopCount = unchecked(LoopCount + (crossed >= long.MaxValue ? long.MaxValue : (long)crossed));
                    anchor = offset;
                    stopwatch.Restart();
                }
                else
                {
                    Offset = anchor = duration;
                    Frame = Recording.Count - 1;
                    stopwatch.Reset();
                    return true;
                }
            }
            Offset = offset;
            Frame = Recording.FrameAt(offset);
            return prior != Frame;
        }

        private void SetPosition(double offset)
        {
            PositionVersion++;
            Offset = anchor = offset;
            if (IsPlaying)
                stopwatch.Restart();
        }
    }

    internal static class SignalFormat
    {
        public static string Voltage(double value)
        {
            return value.ToString("G7", CultureInfo.InvariantCulture);
        }

        public static string Time(double value)
        {
            double magnitude = Math.Abs(value);
            return value.ToString(magnitude >= 1e7 || (magnitude > 0 && magnitude < 1e-6)
                ? "G6" : "0.000###", CultureInfo.InvariantCulture);
        }

        public static string VoltageTick(double value, VoltageScale scale)
        {
            double magnitude = Math.Max(Math.Abs(scale.Minimum), Math.Abs(scale.Maximum));
            double step = (scale.Maximum - scale.Minimum) / 4;
            if (double.IsInfinity(step))
                step = scale.Maximum / 4 - scale.Minimum / 4;

            if (magnitude >= 0.01 && magnitude < 10000 && step >= 1e-10)
            {
                int decimals = step >= 0.04 ? 2 : (int)Math.Ceiling(-Math.Log10(step)) + 1;
                return value.ToString(decimals <= 2 ? "0.##" : "0." + new string('#', decimals),
                    CultureInfo.InvariantCulture);
            }

            int digits = step > 0
                ? Math.Min(17, Math.Max(4, (int)Math.Ceiling(Math.Log10(magnitude) - Math.Log10(step)) + 2))
                : 17;
            return value.ToString("G" + digits, CultureInfo.InvariantCulture);
        }

        public static string SampleRate(Recording recording)
        {
            if (recording.Count == 1)
                return "—";
            if (double.IsNaN(recording.SampleRate))
                return "不等间隔";
            double rate = recording.SampleRate;
            return rate.ToString(rate < 1 || rate >= 1e7 ? "G4" : "#,0.##", CultureInfo.InvariantCulture) + " Hz";
        }
    }
}
