using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    // Windows associates execution-state requests with the calling thread.
    // The tray, timer and disposal all run on the same WinForms UI thread.
    internal sealed class KeepAwake : IDisposable
    {
        private const uint Continuous = 0x80000000;
        private const uint SystemRequired = 1;
        private const uint DisplayRequired = 2;
        private readonly Timer timer = new Timer { Interval = 1000 };
        private readonly Stopwatch elapsed = new Stopwatch();
        private TimeSpan? duration;
        private string label = "";

        public event EventHandler Changed;
        public bool Active { get { return elapsed.IsRunning; } }
        public TimeSpan? RequestedDuration { get { return duration; } }
        public string Label { get { return label; } }

        public void Cycle()
        {
            if (!Active) Start(TimeSpan.FromMinutes(30));
            else if (!duration.HasValue) Stop();
            else if (duration.Value <= TimeSpan.FromMinutes(30)) Start(TimeSpan.FromHours(1));
            else Start(null);
        }

        public KeepAwake() { timer.Tick += OnTick; }

        public bool Start(TimeSpan? requested)
        {
            if (requested.HasValue && requested.Value <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException("requested");
            if (SetThreadExecutionState(Continuous | SystemRequired | DisplayRequired) == 0) return false;
            duration = requested;
            elapsed.Restart();
            timer.Enabled = requested.HasValue;
            UpdateLabel();
            return true;
        }

        public bool Stop()
        {
            if (Active && SetThreadExecutionState(Continuous) == 0) return false;
            timer.Stop();
            elapsed.Reset();
            UpdateLabel();
            return true;
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (duration.HasValue && elapsed.Elapsed >= duration.Value) Stop();
            else UpdateLabel();
        }

        private void UpdateLabel()
        {
            string next = "";
            if (Active)
                next = duration.HasValue
                    ? Math.Max(1, (int)Math.Ceiling((duration.Value - elapsed.Elapsed).TotalMinutes)) + " 分钟"
                    : "持续";
            if (next == label) return;
            label = next;
            if (Changed != null) Changed(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            if (Active) Stop();
            timer.Dispose();
        }

        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint flags);
    }
}
