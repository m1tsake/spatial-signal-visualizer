using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace SpaceSignal
{
    internal sealed class HighRateWakeup : IDisposable
    {
        private const uint HighResolutionTimer = 0x00000002;
        private const uint TimerAccess = 0x00100000 | 0x00000002;
        private const int MinimumWakePeriodMilliseconds = 3;

        private readonly Control dispatcher;
        private readonly Action pulse;
        private readonly MethodInvoker deliver;
        private readonly object gate = new object();
        private WaitHandle timer;
        private AutoResetEvent scheduleChanged;
        private int activeRate;
        private long generation;
        private long postedGeneration;
        private bool posted;
        private bool disposed;

        public HighRateWakeup(Control dispatcher, Action pulse)
        {
            if (dispatcher == null)
                throw new ArgumentNullException("dispatcher");
            if (pulse == null)
                throw new ArgumentNullException("pulse");
            this.dispatcher = dispatcher;
            this.pulse = pulse;
            deliver = Deliver;
        }

        public bool Start(int framesPerSecond)
        {
            lock (gate)
            {
                if (disposed)
                    return false;
                if (framesPerSecond <= 60 || !dispatcher.IsHandleCreated)
                {
                    StopLocked();
                    return false;
                }
                if (activeRate == framesPerSecond)
                    return true;

                bool newTimer = timer == null;
                WaitHandle waitable = timer ?? CreateTimer();
                if (waitable == null)
                    return false;

                // Wake slightly ahead of the cadence to allow for timer rounding and dispatch latency.
                int period = Math.Max(MinimumWakePeriodMilliseconds, 950 / framesPerSecond);
                long dueTime = -period * TimeSpan.TicksPerMillisecond;
                if (!SetWaitableTimer(waitable.SafeWaitHandle, ref dueTime, period, IntPtr.Zero, IntPtr.Zero, false))
                {
                    if (newTimer)
                        waitable.Dispose();
                    else
                        StopLocked();
                    return false;
                }

                activeRate = framesPerSecond;
                generation++;
                if (newTimer)
                {
                    timer = waitable;
                    scheduleChanged = new AutoResetEvent(false);
                    var worker = new Thread(WaitForTimer) { IsBackground = true, Name = "Playback wakeup" };
                    worker.Start();
                }
                else
                    scheduleChanged.Set();
                return true;
            }
        }

        public void Stop()
        {
            lock (gate)
                StopLocked();
        }

        private void StopLocked()
        {
            if (activeRate == 0)
                return;
            activeRate = 0;
            generation++;
            CancelWaitableTimer(timer.SafeWaitHandle);
            scheduleChanged.Set();
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed)
                    return;
                StopLocked();
                disposed = true;
                if (scheduleChanged != null)
                    scheduleChanged.Set();
            }
        }

        private void WaitForTimer()
        {
            var handles = new WaitHandle[] { scheduleChanged, timer };
            try
            {
                while (true)
                {
                    long observedGeneration;
                    lock (gate)
                    {
                        if (disposed)
                            return;
                        observedGeneration = generation;
                    }
                    if (WaitHandle.WaitAny(handles) == 1)
                        QueuePulse(observedGeneration);
                }
            }
            finally
            {
                // The worker closes both handles after leaving its wait.
                timer.Dispose();
                scheduleChanged.Dispose();
            }
        }

        private void QueuePulse(long observedGeneration)
        {
            lock (gate)
            {
                if (disposed || activeRate == 0 || generation != observedGeneration || posted)
                    return;
                posted = true;
                postedGeneration = observedGeneration;
            }
            try
            {
                dispatcher.BeginInvoke(deliver);
            }
            catch (InvalidOperationException)
            {
                lock (gate)
                    posted = false;
            }
        }

        private void Deliver()
        {
            bool current;
            lock (gate)
                current = !disposed && activeRate != 0 && postedGeneration == generation;
            try
            {
                if (current)
                    pulse();
            }
            finally
            {
                lock (gate)
                    posted = false;
            }
        }

        private static WaitHandle CreateTimer()
        {
            SafeWaitHandle handle;
            try
            {
                handle = CreateWaitableTimerExW(IntPtr.Zero, null, HighResolutionTimer, TimerAccess);
            }
            catch (EntryPointNotFoundException)
            {
                return null;
            }
            if (handle.IsInvalid)
            {
                handle.Dispose();
                return null;
            }
            return new TimerHandle(handle);
        }

        private sealed class TimerHandle : WaitHandle
        {
            internal TimerHandle(SafeWaitHandle handle)
            {
                SafeWaitHandle = handle;
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern SafeWaitHandle CreateWaitableTimerExW(
            IntPtr attributes, string name, uint flags, uint access);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWaitableTimer(
            SafeWaitHandle timer, ref long dueTime, int period, IntPtr completion, IntPtr state,
            [MarshalAs(UnmanagedType.Bool)] bool resume);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CancelWaitableTimer(SafeWaitHandle timer);
    }
}
