using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    internal sealed class GlobalClipboardController : IDisposable
    {
        private const int PanelId = 0x4381, NextId = 0x4382;
        private readonly ClipboardHistoryStore store;
        private readonly Action<string> notify;
        private readonly List<string> queue = new List<string>();
        private readonly Timer waitForRelease = new Timer { Interval = 25 };
        private const string Marker = "Kora.InternalClipboardReplay";
        private readonly string config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PcActivityMonitor", "clipboard-shortcuts.txt");
        private readonly uint markerFormat;
        private IntPtr host, target, focusedControl;
        private uint targetPid;
        private ClipboardQuickPanel panel;
        private Keys panelKey = Keys.Control | Keys.Alt | Keys.V;
        private Keys nextKey = Keys.Control | Keys.Alt | Keys.N;
        private bool panelRegistered, nextRegistered, configuring;
        private string pendingId;
        private bool pendingQueue;
        private Keys triggeringKey;
        private DateTime deadline;

        public GlobalClipboardController(ClipboardHistoryStore store, Action<string> notify)
        {
            this.store = store;
            this.notify = notify;
            markerFormat = RegisterClipboardFormat(Marker);
            waitForRelease.Tick += DeliverPaste;
            try
            {
                string[] lines = File.ReadAllLines(config);
                int a, b;
                if (lines.Length == 2 && int.TryParse(lines[0], out a) && int.TryParse(lines[1], out b) &&
                    a != b && Valid((Keys)a) && Valid((Keys)b))
                {
                    panelKey = (Keys)a;
                    nextKey = (Keys)b;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public string PanelShortcut { get { return Display(panelKey); } }
        public string NextShortcut { get { return Display(nextKey); } }
        internal ClipboardHistoryStore Store { get { return store; } }
        internal List<string> QueueIds { get { return queue; } }
        internal bool HasTarget { get { return IsTargetValid(); } }

        public void Attach(IntPtr handle)
        {
            if (host == handle) return;
            Detach();
            host = handle;
            RegisterPair();
            if (!panelRegistered || !nextRegistered)
                notify("剪贴板快捷键已被占用，可在快捷键设置中更换组合。");
        }

        public void Detach()
        {
            CancelPending();
            UnregisterPair();
            host = IntPtr.Zero;
        }

        private void RegisterPair()
        {
            if (host == IntPtr.Zero) return;
            panelRegistered = TryRegister(PanelId, panelKey);
            nextRegistered = TryRegister(NextId, nextKey);
        }

        private bool TryRegister(int id, Keys keys)
        {
            uint mods = 0x4000; // MOD_NOREPEAT
            if ((keys & Keys.Alt) != 0) mods |= 1;
            if ((keys & Keys.Control) != 0) mods |= 2;
            if ((keys & Keys.Shift) != 0) mods |= 4;
            return RegisterHotKey(host, id, mods, (uint)(keys & Keys.KeyCode));
        }

        private void UnregisterPair()
        {
            if (panelRegistered) UnregisterHotKey(host, PanelId);
            if (nextRegistered) UnregisterHotKey(host, NextId);
            panelRegistered = nextRegistered = false;
        }

        public bool HandleMessage(ref Message message)
        {
            if (message.Msg != 0x0312) return false;
            int id = message.WParam.ToInt32();
            if (configuring) return id == PanelId || id == NextId;
            if (id == PanelId) ShowPanel();
            else if (id == NextId) PasteNext();
            else return false;
            return true;
        }

        public bool IsOwnClipboardUpdate()
        {
            return markerFormat != 0 && IsClipboardFormatAvailable(markerFormat);
        }

        private void CaptureTarget()
        {
            IntPtr foreground = GetForegroundWindow();
            uint pid;
            uint thread = GetWindowThreadProcessId(foreground, out pid);
            focusedControl = FocusedControl(thread);
            var windowClass = new StringBuilder(80);
            GetClassName(foreground, windowClass, windowClass.Capacity);
            string name = windowClass.ToString();
            if (pid == GetCurrentProcessId() || pid == 0 || name == "Shell_TrayWnd" || name == "Shell_SecondaryTrayWnd" ||
                name == "NotifyIconOverflowWindow" || name == "#32768" || name == "Progman" || name == "WorkerW")
            {
                target = IntPtr.Zero;
                targetPid = 0;
            }
            else { target = foreground; targetPid = pid; }
        }

        private bool IsTargetValid()
        {
            uint pid;
            return target != IntPtr.Zero && GetWindowThreadProcessId(target, out pid) != 0 && pid == targetPid;
        }

        private static IntPtr FocusedControl(uint thread)
        {
            var info = new GuiThreadInfo { Size = Marshal.SizeOf(typeof(GuiThreadInfo)) };
            return thread != 0 && GetGUIThreadInfo(thread, ref info) ? info.Focus : IntPtr.Zero;
        }

        private bool IsPasteTarget()
        {
            uint pid;
            uint thread = GetWindowThreadProcessId(target, out pid);
            return target != IntPtr.Zero && thread != 0 && pid == targetPid && GetForegroundWindow() == target &&
                (focusedControl == IntPtr.Zero || FocusedControl(thread) == focusedControl);
        }

        public void ShowPanel()
        {
            if (panel != null && panel.Visible && GetForegroundWindow() == panel.Handle)
            {
                panel.Hide();
                if (IsTargetValid()) SetForegroundWindow(target);
                return;
            }
            CancelPending();
            CaptureTarget();
            if (panel == null || panel.IsDisposed) panel = new ClipboardQuickPanel(this);
            Rectangle area = target != IntPtr.Zero ? Screen.FromHandle(target).WorkingArea : Screen.FromPoint(Cursor.Position).WorkingArea;
            panel.Location = new Point(area.Left + Math.Max(0, (area.Width - panel.Width) / 2),
                area.Top + Math.Max(0, (area.Height - panel.Height) / 2));
            PruneQueue();
            panel.Open();
            SetForegroundWindow(panel.Handle);
            panel.ActivateSearch();
        }

        internal void PruneQueue() { queue.RemoveAll(id => store.FindById(id) == null); }

        internal void PasteNext()
        {
            if (pendingId != null) return;
            PruneQueue();
            if (queue.Count == 0) { notify("粘贴队列为空。"); return; }
            if (panel == null || !panel.Visible || GetForegroundWindow() != panel.Handle) CaptureTarget();
            BeginPaste(queue[0], true, nextKey);
        }

        internal void PasteSelected(string id) { BeginPaste(id, false, Keys.Enter); }

        private void BeginPaste(string id, bool fromQueue, Keys trigger)
        {
            if (pendingId != null || store.FindById(id) == null) return;
            if (!IsTargetValid())
            {
                const string hint = "请先切换到目标应用，再按全局快捷键粘贴。";
                if (panel != null && panel.Visible) panel.SetStatus(hint);
                else notify(hint);
                return;
            }
            if (panel != null && panel.Visible) panel.Hide();
            if (GetForegroundWindow() != target) SetForegroundWindow(target);
            if (GetForegroundWindow() != target) { notify("未能切回目标应用，请在目标窗口重试。"); return; }
            pendingId = id;
            pendingQueue = fromQueue;
            triggeringKey = trigger & Keys.KeyCode;
            deadline = DateTime.UtcNow.AddSeconds(2);
            waitForRelease.Start();
        }

        private void CancelPending() { waitForRelease.Stop(); pendingId = null; }

        private void DeliverPaste(object sender, EventArgs e)
        {
            if (!IsPasteTarget())
            { CancelPending(); notify("目标窗口已切换，本次粘贴已取消。"); return; }
            if (Down(Keys.ControlKey) || Down(Keys.Menu) || Down(Keys.ShiftKey) || Down(Keys.LWin) || Down(Keys.RWin) || Down(triggeringKey))
            {
                if (DateTime.UtcNow >= deadline) { CancelPending(); notify("请松开快捷键后重试。"); }
                return;
            }
            ClipboardHistoryEntry entry = store.FindById(pendingId);
            CancelPending();
            if (entry == null) return;
            try
            {
                var data = new DataObject();
                data.SetText(entry.Text, TextDataFormat.UnicodeText);
                data.SetData(Marker, false, "1");
                Clipboard.SetDataObject(data, true, 2, 20);
                if (!IsPasteTarget() || !IsOwnClipboardUpdate() || !SendPaste())
                { notify("目标应用未收到粘贴快捷键。"); return; }
                if (pendingQueue && queue.Count > 0 && queue[0] == entry.Id) queue.RemoveAt(0);
            }
            catch (ExternalException) { notify("剪贴板正忙，请稍后重试。"); }
        }

        private static bool Down(Keys key) { return (GetAsyncKeyState((int)key) & 0x8000) != 0; }

        private static bool SendPaste()
        {
            var keys = new[] { Stroke(Keys.ControlKey, false), Stroke(Keys.V, false), Stroke(Keys.V, true), Stroke(Keys.ControlKey, true) };
            uint sent = SendInput(4, keys, Marshal.SizeOf(typeof(Input)));
            if (sent > 0 && sent < 4) SendInput(2, new[] { keys[2], keys[3] }, Marshal.SizeOf(typeof(Input)));
            return sent == 4;
        }

        private static Input Stroke(Keys key, bool released)
        {
            return new Input { Type = 1, Data = new InputData { Keyboard = new KeyboardInput { Key = (ushort)key, Flags = released ? 2u : 0 } } };
        }

        public void ConfigureShortcuts(IWin32Window owner)
        {
            if (configuring) return;
            configuring = true;
            try { using (var form = new ClipboardShortcutDialog(panelKey, nextKey, SaveShortcuts)) form.ShowDialog(owner); }
            finally { configuring = false; }
        }

        private string SaveShortcuts(Keys first, Keys second)
        {
            if (first == (Keys.Control | Keys.V) || second == (Keys.Control | Keys.V)) return "请为系统粘贴保留 Ctrl+V。";
            if (!Valid(first) || !Valid(second) || first == second) return "请选择两组不同的快捷键。";
            Keys oldFirst = panelKey, oldSecond = nextKey;
            UnregisterPair();
            panelKey = first; nextKey = second;
            RegisterPair();
            string error = null;
            if (!panelRegistered || !nextRegistered) error = "快捷键已被占用，请更换组合。";
            else
            {
                string temp = config + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(config));
                    try
                    {
                        File.WriteAllLines(temp, new[] { ((int)first).ToString(CultureInfo.InvariantCulture), ((int)second).ToString(CultureInfo.InvariantCulture) });
                        if (File.Exists(config)) File.Replace(temp, config, null);
                        else File.Move(temp, config);
                    }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                }
                catch (IOException) { error = "无法保存快捷键，请稍后重试。"; }
                catch (UnauthorizedAccessException) { error = "当前账户无法写入快捷键设置。"; }
            }
            if (error != null)
            {
                UnregisterPair();
                panelKey = oldFirst; nextKey = oldSecond;
                RegisterPair();
            }
            return error;
        }

        internal static bool Valid(Keys keys)
        {
            Keys code = keys & Keys.KeyCode;
            Keys mods = keys & Keys.Modifiers;
            return keys != (Keys.Control | Keys.V) && (mods & (Keys.Control | Keys.Alt)) != 0 && (mods & ~(Keys.Control | Keys.Alt | Keys.Shift)) == 0 &&
                ((code >= Keys.A && code <= Keys.Z) || (code >= Keys.D0 && code <= Keys.D9) || (code >= Keys.F1 && code <= Keys.F12));
        }

        internal static string Display(Keys keys)
        {
            Keys code = keys & Keys.KeyCode;
            string key = code >= Keys.D0 && code <= Keys.D9 ? ((int)(code - Keys.D0)).ToString() : code.ToString();
            return ((keys & Keys.Control) != 0 ? "Ctrl+" : "") + ((keys & Keys.Alt) != 0 ? "Alt+" : "") + ((keys & Keys.Shift) != 0 ? "Shift+" : "") + key;
        }

        public void Dispose()
        {
            Detach();
            waitForRelease.Dispose();
            if (panel != null) panel.Dispose();
            queue.Clear();
        }

        [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public InputData Data; }
        [StructLayout(LayoutKind.Explicit)] private struct InputData
        {
            [FieldOffset(0)] public KeyboardInput Keyboard;
            [FieldOffset(0)] public MouseInput Mouse;
        }
        [StructLayout(LayoutKind.Sequential)] private struct KeyboardInput { public ushort Key, Scan; public uint Flags, Time; public UIntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public int X, Y; public uint Data, Flags, Time; public UIntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)] private struct GuiThreadInfo
        {
            public int Size; public uint Flags;
            public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
            public int Left, Top, Right, Bottom;
        }
        [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint key);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int length);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
        [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
        [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
    }
}
