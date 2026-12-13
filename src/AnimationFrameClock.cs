using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace PcActivityMonitor
{
    // One outstanding deadline and one UI message at most. Input and WM_PAINT
    // get to run between frames even when the renderer misses a deadline.
    internal sealed class AnimationFrameClock : NativeWindow, IDisposable
    {
        private const int FrameMessage = 0x8001; // WM_APP + 1 on our message-only HWND
        private const uint TimerAccess = 0x00100002; // SYNCHRONIZE | TIMER_MODIFY_STATE
        private const uint PaintOrTimer = 0x0020 | 0x0010; // QS_PAINT | QS_TIMER
        private const int TargetFramesPerSecond = 165;
        private readonly long period = (long)Math.Round((double)Stopwatch.Frequency / TargetFramesPerSecond);
        private readonly Action tick;
        private readonly object gate = new object();
        private readonly TimerWaitHandle timer;
        private readonly ManualResetEvent quitting;
        private readonly Thread waiter;
        private System.Windows.Forms.Timer fallback;
        private IntPtr destination;
        private long deadline;
        private bool posted;
        private bool running;
        private bool afterPaint;
        private bool sawIdle;
        private bool disposed;
        private readonly bool useLegacyResolution;
        private bool resolutionHeld;

        private sealed class TimerWaitHandle : WaitHandle
        {
            internal TimerWaitHandle(SafeWaitHandle handle) { SafeWaitHandle = handle; }
        }

        public AnimationFrameClock(Action tick)
        {
            this.tick = tick;
            try
            {
                CreateHandle(new CreateParams { Caption = "Kora animation clock", Parent = new IntPtr(-3) });
                destination = Handle;
                SafeWaitHandle handle = CreateWaitableTimerEx(IntPtr.Zero, null, 2, TimerAccess);
                if (handle.IsInvalid)
                {
                    handle.Dispose();
                    handle = CreateWaitableTimerEx(IntPtr.Zero, null, 0, TimerAccess);
                    useLegacyResolution = true;
                }
                if (handle.IsInvalid) { handle.Dispose(); return; }
                timer = new TimerWaitHandle(handle);
                quitting = new ManualResetEvent(false);
                waiter = new Thread(WaitForFrame) { IsBackground = true, Name = "Kora frame clock" };
                waiter.Start();
            }
            catch (Exception)
            {
                // Fall back cleanly to WinForms Timer on older Windows 10 builds or restricted desktops.
                destination = IntPtr.Zero;
            }
        }

        public void RequestFrame()
        {
            if (!running)
            {
                running = true;
                deadline = Stopwatch.GetTimestamp();
                if (useLegacyResolution)
                {
                    try { resolutionHeld = TimeBeginPeriod(1) == 0; }
                    catch (Exception) { resolutionHeld = false; }
                }
                Application.Idle += OnIdle;
            }
            else if (fallback == null && timer != null &&
                (sawIdle || (GetQueueStatus(PaintOrTimer) >> 16) != 0))
            {
                // WM_TIMER (telemetry and hover) is lower priority than posted
                // messages and WM_PAINT. Prefer the next idle handoff, but a
                // native menu or a nested message pump may not raise that event.
                sawIdle = false;
                long backup = -TimeSpan.TicksPerMillisecond * 64;
                afterPaint = SetWaitableTimer(timer.SafeWaitHandle, ref backup, 0, IntPtr.Zero, IntPtr.Zero, false);
                if (afterPaint) return;
            }
            Arm();
        }

        private void OnIdle(object sender, EventArgs e)
        {
            sawIdle = true;
            if (!afterPaint) return;
            afterPaint = false;
            Arm();
        }

        private void Arm()
        {
            long now = Stopwatch.GetTimestamp();
            deadline += period;
            // After a slow paint, submit the latest state as soon as the UI is
            // available instead of waiting another display interval or catching up.
            if (deadline <= now) deadline = now;
            long due = -Math.Max(1L, (deadline - now) * TimeSpan.TicksPerSecond / Stopwatch.Frequency);
            if (fallback == null && timer != null &&
                SetWaitableTimer(timer.SafeWaitHandle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) return;

            if (fallback == null)
            {
                fallback = new System.Windows.Forms.Timer { Interval = 1000 / TargetFramesPerSecond };
                fallback.Tick += delegate { fallback.Stop(); if (running) tick(); };
            }
            fallback.Start();
        }

        private void WaitForFrame()
        {
            // Park when idle. Keep animation delivery independent of the thread
            // pool used by hardware sampling, disk IO and other background work.
            WaitHandle[] signals = { quitting, timer };
            while (WaitHandle.WaitAny(signals) == 1)
            {
                lock (gate)
                {
                    if (destination != IntPtr.Zero && !posted)
                        posted = PostMessage(destination, FrameMessage, IntPtr.Zero, IntPtr.Zero);
                }
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg != FrameMessage) { base.WndProc(ref m); return; }
            lock (gate) posted = false;
            afterPaint = false;
            if (running) tick();
        }

        public void Stop()
        {
            if (!running) return;
            running = false;
            afterPaint = false;
            sawIdle = false;
            Application.Idle -= OnIdle;
            if (timer != null) CancelWaitableTimer(timer.SafeWaitHandle);
            if (fallback != null) fallback.Stop();
            if (resolutionHeld)
            {
                try { TimeEndPeriod(1); }
                catch (Exception) { }
                resolutionHeld = false;
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                destination = IntPtr.Zero;
            }
            Stop();
            if (waiter != null)
            {
                if (quitting != null) quitting.Set();
                waiter.Join();
            }
            if (quitting != null) quitting.Dispose();
            if (timer != null) timer.Dispose();
            if (fallback != null) fallback.Dispose();
            if (Handle != IntPtr.Zero) DestroyHandle();
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", CharSet = CharSet.Unicode)]
        private static extern SafeWaitHandle CreateWaitableTimerEx(IntPtr security, string name, uint flags, uint access);
        [DllImport("kernel32.dll")] private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period,
            IntPtr completion, IntPtr argument, bool resume);
        [DllImport("kernel32.dll")] private static extern bool CancelWaitableTimer(SafeWaitHandle timer);
        [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern uint GetQueueStatus(uint flags);
        [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")] private static extern int TimeBeginPeriod(uint ms);
        [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")] private static extern int TimeEndPeriod(uint ms);
    }
}
