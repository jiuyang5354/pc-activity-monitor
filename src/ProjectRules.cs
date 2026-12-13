using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    internal sealed class ProjectRules
    {
        private sealed class State
        {
            public readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, int> Ratings = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> Assignments = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private static readonly Color[] Colors = {
            Color.FromArgb(68, 151, 238), Color.FromArgb(49, 183, 178), Color.FromArgb(169, 118, 221),
            Color.FromArgb(233, 157, 63), Color.FromArgb(83, 181, 114), Color.FromArgb(223, 113, 138)
        };
        private readonly string file;
        private State state = new State();
        public event EventHandler Changed;

        public ProjectRules() : this(Path.Combine(Program.GetAppDataDirectory(), "project_rules.tsv")) { }

        internal ProjectRules(string path)
        {
            file = path;
            try { state = Read(); }
            catch (Exception) { }
        }

        public string[] Projects { get { return state.Names.Values.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToArray(); } }

        public int? RatingFor(string project)
        {
            int score;
            return project != null && state.Ratings.TryGetValue(project, out score) ? (int?)score : null;
        }

        public Color ColorFor(string project)
        {
            if (string.IsNullOrEmpty(project)) return Theme.TextMuted;
            uint hash = 0;
            foreach (char c in project) hash = unchecked(hash * 31 + char.ToUpperInvariant(c));
            return Colors[hash % Colors.Length];
        }

        // An empty title is the default for all windows of this application.
        private static string Key(string app, string title) { return app + "\0" + (title ?? ""); }

        public string Resolve(string app, string title)
        {
            string project;
            if (state.Assignments.TryGetValue(Key(app, title), out project)) return project;
            return state.Assignments.TryGetValue(Key(app, ""), out project) ? project : null;
        }

        public void Assign(IWin32Window owner, string app, string title, string project)
        {
            if (string.IsNullOrWhiteSpace(app) || string.IsNullOrWhiteSpace(project)) return;
            Change(owner, s => {
                string known;
                if (!s.Names.TryGetValue(project, out known)) throw new InvalidOperationException("该项目已移除。");
                s.Assignments[Key(app, title)] = known;
            });
        }

        public void EditAssignment(IWin32Window owner, string app, string title)
        {
            if (string.IsNullOrWhiteSpace(app)) return;
            using (var dialog = new ProjectDialog("分配活动", 434, 245))
            {
                dialog.AddLabel("应用 | " + app, 18);
                dialog.AddLabel(string.IsNullOrEmpty(title) ? "无窗口标题" : title, 46);
                var scope = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "规则范围" };
                if (!string.IsNullOrEmpty(title)) scope.Items.Add("匹配此应用与窗口标题");
                scope.Items.Add("匹配此应用的所有窗口");
                dialog.Place(scope, 84);
                var names = new ComboBox { AccessibleName = "项目名称", MaxLength = 64 };
                names.Items.AddRange(Projects);
                dialog.AddLabel("选择项目或输入新项目名", 127);
                dialog.Place(names, 151);
                Button clear = dialog.AddLeftButton("移除规则", delegate {
                    string key = Key(app, scope.SelectedIndex == scope.Items.Count - 1 ? "" : title);
                    if (Change(dialog, s => s.Assignments.Remove(key))) dialog.Close();
                });
                scope.SelectedIndexChanged += delegate {
                    bool all = scope.SelectedIndex == scope.Items.Count - 1;
                    string direct;
                    clear.Enabled = state.Assignments.TryGetValue(Key(app, all ? "" : title), out direct);
                    names.Text = direct ?? Resolve(app, all ? "" : title) ?? "";
                };
                scope.SelectedIndex = 0;
                dialog.SetSave(delegate {
                    string name = names.Text.Trim();
                    if (!Valid(dialog, name)) return false;
                    string key = Key(app, scope.SelectedIndex == scope.Items.Count - 1 ? "" : title);
                    return Change(dialog, s => {
                        if (!s.Names.ContainsKey(name)) s.Names.Add(name, name);
                        s.Assignments[key] = s.Names[name];
                    });
                });
                dialog.ShowDialog(owner);
            }
        }

        public void EditName(IWin32Window owner, string old)
        {
            using (var dialog = new ProjectDialog(old == null ? "新建项目" : "编辑项目", 360, 210))
            {
                dialog.AddLabel("项目名称", 16);
                var input = new TextBox { AccessibleName = "项目名称", Text = old ?? "", MaxLength = 64 };
                dialog.Place(input, 44);
                int? rating = RatingFor(old);
                var rated = new CheckBox { Text = "计入专注评分（0–100）", Checked = rating.HasValue, AutoSize = true };
                dialog.Place(rated, 84);
                var score = new NumericUpDown { AccessibleName = "专注评分", Enabled = rated.Checked, Value = rating ?? 100 };
                dialog.Place(score, 114);
                rated.CheckedChanged += delegate { score.Enabled = rated.Checked; };
                dialog.SetSave(delegate {
                    return SaveProject(dialog, old, input.Text.Trim(), rated.Checked ? (int?)score.Value : null);
                });
                dialog.ShowDialog(owner);
            }
        }

        internal bool SaveProject(IWin32Window owner, string old, string name, int? rating)
        {
            if (!Valid(owner, name)) return false;
            if (rating < 0 || rating > 100) throw new ArgumentOutOfRangeException("rating");
            return Change(owner, s => {
                if (old != null && !s.Names.ContainsKey(old)) throw new InvalidOperationException("该项目已移除。");
                if (!string.Equals(old, name, StringComparison.OrdinalIgnoreCase) && s.Names.ContainsKey(name))
                    throw new InvalidOperationException("该项目名称已存在。");
                if (old != null)
                {
                    s.Names.Remove(old);
                    s.Ratings.Remove(old);
                    foreach (string key in AssignedKeys(s, old)) s.Assignments[key] = name;
                }
                s.Names[name] = name;
                if (rating.HasValue) s.Ratings[name] = rating.Value;
            });
        }

        public void Delete(IWin32Window owner, string name)
        {
            if (MessageBox.Show(owner, "删除「" + name + "」和它的归类规则？活动记录将保留。", "删除项目",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            Change(owner, s => {
                foreach (string key in AssignedKeys(s, name)) s.Assignments.Remove(key);
                s.Names.Remove(name);
                s.Ratings.Remove(name);
            });
        }

        private static bool Valid(IWin32Window owner, string name)
        {
            if (name.Length > 0 && name.Length <= 64 && !name.Any(char.IsControl) && name != "未归类") return true;
            MessageBox.Show(owner, "请输入 1 至 64 个字符的项目名。「未归类」是保留名称。", "项目名称");
            return false;
        }

        private static string[] AssignedKeys(State s, string name)
        {
            return s.Assignments.Where(p => string.Equals(p.Value, name, StringComparison.OrdinalIgnoreCase)).Select(p => p.Key).ToArray();
        }

        private static string Encode(string value) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(value)); }
        private static string Decode(string value) { return Encoding.UTF8.GetString(Convert.FromBase64String(value)); }

        private State Read()
        {
            var next = new State();
            if (!File.Exists(file)) return next;
            foreach (string line in File.ReadAllLines(file, Encoding.UTF8))
            {
                string[] parts = line.Split('\t');
                try
                {
                    if ((parts.Length == 2 || parts.Length == 3) && parts[0] == "P")
                    {
                        string name = Decode(parts[1]);
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            next.Names[name] = name;
                            int rating;
                            if (parts.Length == 3 &&
                                int.TryParse(parts[2], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out rating) &&
                                rating >= 0 && rating <= 100)
                                next.Ratings[name] = rating;
                        }
                    }
                    else if (parts.Length == 3 && parts[0] == "R")
                    {
                        string key = Decode(parts[1]);
                        string project;
                        if (key.IndexOf('\0') > 0 && next.Names.TryGetValue(Decode(parts[2]), out project))
                            next.Assignments[key] = project;
                    }
                }
                catch (FormatException) { } // Preserve the remaining readable entries.
            }
            return next;
        }

        private bool Change(IWin32Window owner, Action<State> edit)
        {
            try
            {
                string dir = Path.GetDirectoryName(file);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                using (File.Open(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                {
                    State next = Read();
                    edit(next);
                    string temporary = file + ".tmp";
                    try
                    {
                        using (var writer = new StreamWriter(temporary, false, new UTF8Encoding(false)))
                        {
                            foreach (string name in next.Names.Values)
                            {
                                int rating;
                                writer.WriteLine("P\t" + Encode(name) + (next.Ratings.TryGetValue(name, out rating) ? "\t" + rating.ToString(System.Globalization.CultureInfo.InvariantCulture) : ""));
                            }
                            foreach (var rule in next.Assignments) writer.WriteLine("R\t" + Encode(rule.Key) + "\t" + Encode(rule.Value));
                        }
                        if (File.Exists(file)) File.Replace(temporary, file, null, true);
                        else File.Move(temporary, file);
                        state = next;
                    }
                    finally { if (File.Exists(temporary)) File.Delete(temporary); }
                }
            }
            catch (IOException e) { MessageBox.Show(owner, "无法保存项目规则。\n" + e.Message, "项目"); return false; }
            catch (UnauthorizedAccessException e) { MessageBox.Show(owner, "无法保存项目规则。\n" + e.Message, "项目"); return false; }
            catch (InvalidOperationException e) { MessageBox.Show(owner, e.Message, "项目"); return false; }
            var changed = Changed;
            if (changed != null) changed(this, EventArgs.Empty);
            return true;
        }
    }
}
