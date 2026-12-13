using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    internal sealed class ClipboardQuickPanel : Form
    {
        private readonly GlobalClipboardController controller;
        private readonly TextBox search = new TextBox { AccessibleName = "搜索剪贴板" };
        private readonly ListBox history = List("剪贴板搜索结果"), queued = List("待粘贴队列");
        private readonly CheckBox arrange = new CheckBox { Text = "点击记录加入队列", AutoSize = true };
        private readonly Label status = new Label { AutoEllipsis = true };
        private readonly Label queueHeading = new Label();
        private readonly TableLayoutPanel layout = new TableLayoutPanel();
        private readonly FlowLayoutPanel toolbar = Bar(), queueActions = Bar();
        private readonly Button earlier = ProjectDialog.MakeButton("上移"), later = ProjectDialog.MakeButton("下移"),
            remove = ProjectDialog.MakeButton("移除"), next = ProjectDialog.MakeButton("粘贴下一项");
        private List<ClipboardHistoryEntry> results = new List<ClipboardHistoryEntry>();
        private bool modal;

        internal ClipboardQuickPanel(GlobalClipboardController controller)
        {
            this.controller = controller;
            Text = "快捷剪贴板";
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            MinimizeBox = MaximizeBox = false;
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            Size available = Screen.FromPoint(Cursor.Position).WorkingArea.Size;
            MinimumSize = new Size(Math.Min(Theme.S(560), available.Width), Math.Min(Theme.S(320), available.Height));
            Size = new Size(Math.Min(Theme.S(740), available.Width), Math.Min(Theme.S(424), available.Height));
            layout.Dock = DockStyle.Fill;
            layout.Padding = new Padding(Theme.S(12));
            layout.ColumnCount = 2;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
            foreach (int height in new[] { 41, 36, 0, 44, 34 })
                layout.RowStyles.Add(new RowStyle(height == 0 ? SizeType.Percent : SizeType.Absolute, height == 0 ? 100 : Theme.S(height)));
            var searchBar = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 3 };
            searchBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            searchBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            searchBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            searchBar.Controls.Add(new Label { Text = "搜索", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            search.Dock = DockStyle.Fill;
            search.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            searchBar.Controls.Add(search, 1, 0);
            var settings = ProjectDialog.MakeButton("快捷键设置");
            settings.AutoSize = true;
            settings.Click += delegate {
                modal = true;
                try { controller.ConfigureShortcuts(this); }
                finally { modal = false; RefreshQueue(); }
            };
            searchBar.Controls.Add(settings, 2, 0);
            layout.Controls.Add(searchBar, 0, 0);
            layout.SetColumnSpan(searchBar, 2);
            var historyHeading = new Label { Text = "剪贴板历史", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill };
            queueHeading.TextAlign = ContentAlignment.MiddleLeft;
            queueHeading.Dock = DockStyle.Fill;
            layout.Controls.Add(historyHeading, 0, 1);
            layout.Controls.Add(queueHeading, 1, 1);
            layout.Controls.Add(history, 0, 2);
            layout.Controls.Add(queued, 1, 2);
            toolbar.Controls.Add(arrange);
            layout.Controls.Add(toolbar, 0, 3);
            foreach (var button in new[] { earlier, later, remove, next })
            {
                button.AutoSize = false;
                button.Size = new Size(Theme.S(button == next ? 84 : 42), Theme.S(30));
                button.Padding = Padding.Empty;
                button.Margin = new Padding(0, 0, Theme.S(4), 0);
                queueActions.Controls.Add(button);
            }
            layout.Controls.Add(queueActions, 1, 3);
            status.Dock = DockStyle.Fill;
            status.TextAlign = ContentAlignment.MiddleLeft;
            layout.Controls.Add(status, 0, 4);
            layout.SetColumnSpan(status, 2);
            Controls.Add(layout);
            search.TextChanged += delegate { RefreshHistory(); };
            arrange.CheckedChanged += delegate { Hint(); };
            history.MouseClick += delegate(object s, MouseEventArgs e) {
                if (e.Button == MouseButtons.Left && history.IndexFromPoint(e.Location) >= 0) UseSelection(arrange.Checked);
            };
            earlier.Click += delegate { MoveItem(-1); };
            later.Click += delegate { MoveItem(1); };
            remove.Click += delegate { RemoveItem(); };
            next.Click += delegate { controller.PasteNext(); };
            queued.SelectedIndexChanged += delegate { QueueButtons(); };
            Deactivate += delegate { if (!modal) Hide(); };
        }

        private static FlowLayoutPanel Bar()
        {
            return new FlowLayoutPanel { WrapContents = false, Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(0, Theme.S(5), 0, 0) };
        }

        private static ListBox List(string name)
        {
            return new ListBox { AccessibleName = name, Dock = DockStyle.Fill, IntegralHeight = false,
                HorizontalScrollbar = true, BorderStyle = BorderStyle.FixedSingle };
        }

        public void Open()
        {
            ApplyTheme(this);
            arrange.Enabled = controller.HasTarget;
            arrange.Checked = !arrange.Enabled;
            status.ForeColor = Theme.TextMuted;
            search.Clear();
            RefreshHistory();
            RefreshQueue();
            Show();
            NativeChrome.Apply(this);
        }

        public void ActivateSearch() { search.Focus(); }
        public void SetStatus(string text) { status.Text = text; }

        private void RefreshHistory()
        {
            results = controller.Store.GetEntries("ALL", search.Text);
            history.BeginUpdate();
            history.Items.Clear();
            foreach (ClipboardHistoryEntry entry in results) history.Items.Add(entry.CategoryLabel + "  ·  " + entry.Preview);
            if (history.Items.Count > 0) history.SelectedIndex = 0;
            history.EndUpdate();
            Hint();
        }

        private void RefreshQueue(int select = -1)
        {
            controller.PruneQueue();
            queued.BeginUpdate();
            queued.Items.Clear();
            foreach (string id in controller.QueueIds)
                queued.Items.Add((queued.Items.Count + 1) + ".  " + controller.Store.FindById(id).Preview);
            if (queued.Items.Count > 0) queued.SelectedIndex = Math.Max(0, Math.Min(select, queued.Items.Count - 1));
            queued.EndUpdate();
            queueHeading.Text = "粘贴队列  ·  " + queued.Items.Count;
            QueueButtons();
            Hint();
        }

        private void QueueButtons()
        {
            earlier.Enabled = queued.SelectedIndex > 0;
            later.Enabled = queued.SelectedIndex >= 0 && queued.SelectedIndex + 1 < queued.Items.Count;
            remove.Enabled = queued.SelectedIndex >= 0;
            next.Enabled = queued.Items.Count > 0 && controller.HasTarget;
        }

        private void Hint()
        {
            if (results.Count == 0)
                status.Text = string.IsNullOrEmpty(search.Text) ? "复制文本后可在这里找到记录。" : "没有匹配的剪贴板记录。";
            else if (arrange.Checked || !controller.HasTarget)
                status.Text = "点击记录加入队列。切到目标应用，按 " + controller.NextShortcut + " 逐项粘贴。";
            else status.Text = "点击或按 Enter 粘贴选中项。Ctrl+Enter 加入队列。";
        }

        private void UseSelection(bool enqueue)
        {
            int index = history.SelectedIndex;
            if (index < 0 || index >= results.Count) return;
            if (enqueue || !controller.HasTarget)
            {
                controller.QueueIds.Add(results[index].Id);
                RefreshQueue(controller.QueueIds.Count - 1);
            }
            else controller.PasteSelected(results[index].Id);
        }

        private void MoveItem(int offset)
        {
            int current = queued.SelectedIndex, dest = current + offset;
            if (current < 0 || dest < 0 || dest >= controller.QueueIds.Count) return;
            string id = controller.QueueIds[current];
            controller.QueueIds.RemoveAt(current);
            controller.QueueIds.Insert(dest, id);
            RefreshQueue(dest);
        }

        private void RemoveItem()
        {
            int current = queued.SelectedIndex;
            if (current < 0 || current >= controller.QueueIds.Count) return;
            controller.QueueIds.RemoveAt(current);
            RefreshQueue(current);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Hide(); return true; }
            if (search.Focused && (keyData == Keys.Up || keyData == Keys.Down) && results.Count > 0)
            {
                history.SelectedIndex = Math.Max(0, Math.Min(results.Count - 1, history.SelectedIndex + (keyData == Keys.Up ? -1 : 1)));
                return true;
            }
            if ((search.Focused || history.Focused) && (keyData == Keys.Enter || keyData == (Keys.Control | Keys.Enter)))
            { UseSelection(arrange.Checked || keyData != Keys.Enter); return true; }
            if (queued.Focused && keyData == Keys.Delete) { RemoveItem(); return true; }
            if (queued.Focused && (keyData == (Keys.Alt | Keys.Up) || keyData == (Keys.Alt | Keys.Down)))
            { MoveItem(keyData == (Keys.Alt | Keys.Up) ? -1 : 1); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private static void ApplyTheme(Control c)
        {
            c.Font = Theme.FontBody;
            c.ForeColor = Theme.TextPrimary;
            c.BackColor = c is TextBox || c is ListBox ? Theme.Field : Theme.CardSurface;
            if (c is Button) ProjectDialog.StyleButton((Button)c);
            foreach (Control child in c.Controls) ApplyTheme(child);
        }
    }

    internal sealed class ClipboardShortcutDialog : Form
    {
        private Icon appIcon;

        internal ClipboardShortcutDialog(Keys panelKey, Keys nextKey, Func<Keys, Keys, string> save)
        {
            Text = "剪贴板快捷键";
            Font = Theme.FontBody; ForeColor = Theme.TextPrimary; BackColor = Theme.CardSurface;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ShowInTaskbar = MinimizeBox = MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.None;
            appIcon = NativeChrome.CreateAppIcon();
            Icon = appIcon;
            ClientSize = new Size(Theme.S(370), Theme.S(170));
            HandleCreated += delegate { NativeChrome.Apply(this, Theme.IsDark); };
            var first = AddBinding("打开面板", panelKey, 14);
            var second = AddBinding("粘贴下一项", nextKey, 56);
            var message = new Label { AutoEllipsis = true };
            message.SetBounds(Theme.S(14), Theme.S(90), Theme.S(346), Theme.S(28));
            Controls.Add(message);
            var cancel = ProjectDialog.MakeButton("取消");
            cancel.DialogResult = DialogResult.Cancel;
            cancel.SetBounds(Theme.S(185), Theme.S(124), Theme.S(78), Theme.S(32));
            Controls.Add(cancel); CancelButton = cancel;
            var apply = ProjectDialog.MakeButton("保存");
            apply.SetBounds(Theme.S(273), Theme.S(124), Theme.S(78), Theme.S(32));
            apply.Click += delegate { string error = save(first(), second()); if (error == null) DialogResult = DialogResult.OK; else message.Text = error; };
            Controls.Add(apply); AcceptButton = apply;
            Shown += delegate { NativeChrome.Apply(this); };
        }

        private Func<Keys> AddBinding(string name, Keys value, int y)
        {
            var label = new Label { Text = name, TextAlign = ContentAlignment.MiddleLeft };
            label.SetBounds(Theme.S(14), Theme.S(y), Theme.S(108), Theme.S(29));
            Controls.Add(label);
            Keys[] modifiers = { Keys.Control | Keys.Alt, Keys.Control | Keys.Shift, Keys.Alt | Keys.Shift,
                Keys.Control | Keys.Alt | Keys.Shift, Keys.Control, Keys.Alt };
            var mods = new ComboBox { AccessibleName = name + "修饰键", DropDownStyle = ComboBoxStyle.DropDownList, ForeColor = Theme.TextPrimary, BackColor = Theme.Field };
            mods.Items.AddRange(new string[] { "Ctrl+Alt", "Ctrl+Shift", "Alt+Shift", "Ctrl+Alt+Shift", "Ctrl", "Alt" });
            mods.SelectedIndex = Array.IndexOf(modifiers, value & Keys.Modifiers);
            mods.SetBounds(Theme.S(127), Theme.S(y), Theme.S(138), Theme.S(29));
            Controls.Add(mods);
            var key = new ComboBox { AccessibleName = name + "按键", DropDownStyle = ComboBoxStyle.DropDownList, ForeColor = Theme.TextPrimary, BackColor = Theme.Field };
            var choices = new List<Keys>();
            foreach (Keys start in new[] { Keys.A, Keys.D0, Keys.F1 })
            {
                int count = start == Keys.A ? 26 : start == Keys.D0 ? 10 : 12;
                for (int i = 0; i < count; i++)
                {
                    Keys choice = start + i;
                    choices.Add(choice); key.Items.Add(GlobalClipboardController.Display(choice));
                }
            }
            key.SelectedIndex = choices.IndexOf(value & Keys.KeyCode);
            key.SetBounds(Theme.S(273), Theme.S(y), Theme.S(78), Theme.S(29));
            Controls.Add(key);
            return delegate { return modifiers[mods.SelectedIndex] | choices[key.SelectedIndex]; };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && appIcon != null)
            {
                Icon = null;
            }
            base.Dispose(disposing);
            if (disposing && appIcon != null)
            {
                appIcon.Dispose();
                appIcon = null;
            }
        }
    }
}
