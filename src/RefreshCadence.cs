using System.Diagnostics;

namespace SpaceSignal
{
    internal sealed class RefreshCadence
    {
        private long period;
        private long next;
        private bool started;

        public int Limit { get; private set; }

        public RefreshCadence(int framesPerSecond)
        {
            SetLimit(framesPerSecond);
        }

        public void SetLimit(int framesPerSecond)
        {
            Limit = framesPerSecond;
            period = (Stopwatch.Frequency + framesPerSecond - 1) / framesPerSecond;
            Reset();
        }

        public void Reset()
        {
            started = false;
        }

        public bool AllowsFrame(long timestamp)
        {
            if (!started)
            {
                started = true;
                next = timestamp;
            }
            if (timestamp < next)
                return false;

            // Advance to the next interval and skip any intervals missed while painting.
            next += ((timestamp - next) / period + 1) * period;
            return true;
        }
    }
}
