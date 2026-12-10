using System;
using System.Diagnostics;

namespace SpaceSignal
{
    internal sealed class PulsePlayback
    {
        public const int HoldMilliseconds = 300;
        private static readonly long HoldTicks = Math.Max(1, Stopwatch.Frequency * HoldMilliseconds / 1000);

        private Recording recording;
        private long lastPositionVersion;
        private long lastLoopCount;
        private int lastFrame;
        private RetainedPulse[] heldPeaks;
        private RetainedPulse[] snapshot;
        private long nextExpiration = long.MaxValue;

        public void Reset()
        {
            recording = null;
            heldPeaks = null;
            snapshot = null;
            nextExpiration = long.MaxValue;
        }

        public SamplePosition Apply(Recording recording, SamplePosition position, long timestamp,
            long positionVersion, long loopCount)
        {
            bool newRecording = this.recording != recording;
            bool newPosition = newRecording || positionVersion != lastPositionVersion;
            long crossedLoops = newPosition ? 0 : unchecked(loopCount - lastLoopCount);
            if (newPosition || (crossedLoops == 0 && position.Frame < lastFrame))
            {
                this.recording = recording;
                int channels = recording.InputChannelCount;
                if (newRecording)
                    heldPeaks = new RetainedPulse[channels];
                else
                    Array.Clear(heldPeaks, 0, heldPeaks.Length);
                snapshot = null;
                nextExpiration = long.MaxValue;
                lastFrame = position.Frame - 1;
            }

            if (crossedLoops != 0 || position.Frame > lastFrame || timestamp >= nextExpiration)
                UpdateHeldPeaks(recording, position.Frame, timestamp, crossedLoops);

            lastPositionVersion = positionVersion;
            lastLoopCount = loopCount;
            lastFrame = position.Frame;
            return snapshot == null ? position : position.WithRetainedPeaks(snapshot, timestamp);
        }

        private void UpdateHeldPeaks(Recording recording, int frame, long now, long crossedLoops)
        {
            bool changed = false;
            nextExpiration = long.MaxValue;
            long expiration = now + HoldTicks;
            for (int channel = 0; channel < heldPeaks.Length; channel++)
            {
                RetainedPulse held = heldPeaks[channel];
                double observed = FindObservedPeak(recording, channel, frame, crossedLoops);
                if (observed != 0 && Math.Abs(observed) >= Math.Abs(held.ValueAt(now)))
                {
                    held = new RetainedPulse(observed, expiration);
                    heldPeaks[channel] = held;
                    changed = true;
                }
                else if (held.Peak != 0 && held.ExpiresAt <= now)
                {
                    held = default(RetainedPulse);
                    heldPeaks[channel] = held;
                    changed = true;
                }
                if (held.Peak != 0)
                    nextExpiration = Math.Min(nextExpiration, held.ExpiresAt);
            }

            if (nextExpiration == long.MaxValue)
                snapshot = null;
            else if (changed)
                // A queued renderer may still be using the previous snapshot.
                snapshot = (RetainedPulse[])heldPeaks.Clone();
        }

        private double FindObservedPeak(Recording recording, int channel, int frame, long crossedLoops)
        {
            if (crossedLoops == 0)
                return recording.PeakVoltageInRange(channel, lastFrame + 1, frame);
            if (crossedLoops != 1)
                return recording.VoltageAt(recording.PeakFrameFor(channel), channel);

            double beforeWrap = recording.PeakVoltageInRange(channel, lastFrame + 1, recording.Count - 1);
            double afterWrap = recording.PeakVoltageInRange(channel, 0, frame);
            return Math.Abs(afterWrap) >= Math.Abs(beforeWrap) ? afterWrap : beforeWrap;
        }

        internal struct RetainedPulse
        {
            public readonly double Peak;
            public readonly long ExpiresAt;

            public RetainedPulse(double peak, long expiresAt)
            {
                Peak = peak;
                ExpiresAt = expiresAt;
            }

            public double ValueAt(long timestamp)
            {
                long remaining = ExpiresAt - timestamp;
                if (remaining <= 0)
                    return 0;
                if (remaining >= HoldTicks)
                    return Peak;
                double fraction = remaining / (double)HoldTicks;
                return Peak * fraction * fraction;
            }
        }
    }
}
