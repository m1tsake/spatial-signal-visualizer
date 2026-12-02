using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace SpaceSignal
{
    internal sealed class PlaybackTiming
    {
        public const int ReadoutMilliseconds = 100;
        private static readonly long ReadoutPeriod = Math.Max(1L, Stopwatch.Frequency * ReadoutMilliseconds / 1000);
        private readonly Queue<long> frames = new Queue<long>();
        private long started;
        private long nextReadout;
        private long latestFrame;
        private long? frameBeforeWindow;

        public void Reset(long timestamp)
        {
            started = timestamp;
            nextReadout = timestamp + ReadoutPeriod;
            frames.Clear();
            frameBeforeWindow = null;
        }

        public void RecordFrame(long timestamp)
        {
            frames.Enqueue(timestamp);
            latestFrame = timestamp;
        }

        public bool TryMeasure(long timestamp, out double frameRate, out double frameMilliseconds)
        {
            frameRate = 0;
            frameMilliseconds = double.NaN;
            if (timestamp < nextReadout)
                return false;
            nextReadout += ((timestamp - nextReadout) / ReadoutPeriod + 1) * ReadoutPeriod;

            // Refresh the readout ten times a second, averaging over the last second.
            long cutoff = timestamp - Stopwatch.Frequency;
            while (frames.Count > 0 && frames.Peek() <= cutoff)
                frameBeforeWindow = frames.Dequeue();
            long elapsed = timestamp - Math.Max(started, cutoff);
            frameRate = frames.Count * (double)Stopwatch.Frequency / elapsed;
            if (frames.Count > 0)
            {
                long first = frameBeforeWindow ?? frames.Peek();
                int intervals = frameBeforeWindow.HasValue ? frames.Count : frames.Count - 1;
                if (intervals > 0)
                    frameMilliseconds = (latestFrame - first) * 1000.0 / Stopwatch.Frequency / intervals;
            }
            return true;
        }
    }
}
