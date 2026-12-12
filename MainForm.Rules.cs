using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace MetroKafe.RegMon
{
    partial class MainForm
    {
        DarkListView ruleList;
        TextBox ruleSearch;
        List<IgnoreRule> shownRules = new List<IgnoreRule>();
        bool fillingRules;
        Timer ruleSaveTimer;

        Control BuildRulesPage()
        {
            var page = new Panel { BackColor = Theme.Back };

            var intro = Theme.Label(
                "Burada listelenen anahtarlar (alt anahtarlarıyla birlikte), süreçler ve değer adları canlı izlemede hiç kaydedilmez, listelerde gizlenir.\n" +
                "Desende * herhangi bir metni karşılar (ör. HKLM\\SYSTEM\\CurrentControlSet\\Services\\*\\Parameters). Listelerde bir satıra sağ tıklayarak da kural ekleyebilirsiniz.",
                9.5f, Theme.TextDim);
            intro.Dock = DockStyle.Top;
            intro.Padding = new Padding(0, 0, 0, 8);

            var row = Theme.Row(42);
            var add = Theme.Button("Ekle", true, 80);
            add.Click += (s, e) => EditRule(null);
            var edit = Theme.Button("Düzenle", false, 90);
            edit.Click += (s, e) => { var r = SelectedRules().FirstOrDefault(); if (r != null) EditRule(r); };
            var del = Theme.Button("Sil", false, 70);
            del.Click += (s, e) => DeleteRules();
            var import = Theme.Button("İçe aktar", false, 100);
            import.Click += (s, e) => ImportRules();
            var export = Theme.Button("Dışa aktar", false, 100);
            export.Click += (s, e) => ExportRules();
            var reset = Theme.Button("Hazır kuralları sıfırla", false, 180);
            reset.Click += (s, e) => ResetBuiltins();
            ruleSearch = Theme.TextBox(220);
            ruleSearch.Margin = new Padding(8, 4, 8, 0);
            ruleSearch.TextChanged += (s, e) => FillRules();
            row.Controls.AddRange(new Control[] { add, edit, del, import, export, reset, Theme.RowLabel("Ara:"), ruleSearch });

            ruleList = new DarkListView { Dock = DockStyle.Fill, CheckBoxes = true, MultiSelect = true };
            ruleList.Columns.Add("Tür", 170);
            ruleList.Columns.Add("Desen", 560);
            ruleList.Columns.Add("Not", 330);
            ruleList.Columns.Add("Kaynak", 90);
            ruleList.CellColor = (r, c) =>
            {
                if (r < 0 || r >= shownRules.Count) return null;
                if (!shownRules[r].Enabled) return Theme.TextDim;
                return c == 3 ? Theme.TextDim : (Color?)null;
            };
            ruleList.ItemChecked += (s, e) =>
            {
                if (fillingRules || e.Item.Index >= shownRules.Count) return;
                shownRules[e.Item.Index].Enabled = e.Item.Checked;
                ruleList.Invalidate();
                ScheduleRuleSave();
            };
            ruleList.DoubleClick += (s, e) => { var r = SelectedRules().FirstOrDefault(); if (r != null) EditRule(r); };
            ruleList.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) DeleteRules(); };

            ruleSaveTimer = new Timer { Interval = 400 };
            ruleSaveTimer.Tick += (s, e) => { ruleSaveTimer.Stop(); ctx.SaveRules(); ctx.Rules.NotifyChanged(); };

            page.Controls.Add(ruleList);
            page.Controls.Add(row);
            page.Controls.Add(intro);
            ctx.Rules.Changed += () => { if (IsHandleCreated) BeginInvoke((Action)FillRules); };
            FillRules();
            return page;
        }

        void ScheduleRuleSave() { ruleSaveTimer.Stop(); ruleSaveTimer.Start(); }

        IEnumerable<IgnoreRule> SelectedRules() => ruleList.SelectedIndices.Cast<int>().Where(i => i < shownRules.Count).Select(i => shownRules[i]);

        void FillRules()
        {
            string q = ruleSearch.Text.Trim();
            shownRules = ctx.Rules.Rules
                .Where(r => q.Length == 0 || r.Pattern.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || (r.Note ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(r => r.Builtin).ThenBy(r => r.Kind).ThenBy(r => r.Pattern, StringComparer.OrdinalIgnoreCase).ToList();
            fillingRules = true;
            ruleList.BeginUpdate();
            ruleList.Items.Clear();
            foreach (var r in shownRules)
                ruleList.Items.Add(new ListViewItem(new[] { IgnoreRule.KindText(r.Kind), r.Pattern, r.Note ?? "", r.Builtin ? "Hazır" : "Kullanıcı" }) { Checked = r.Enabled });
            ruleList.EndUpdate();
            ruleList.FillLastColumn();
            fillingRules = false;
        }

        void EditRule(IgnoreRule rule)
        {
            using (var f = new RuleEditForm(rule))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                if (rule == null) ctx.Rules.Rules.Add(f.Result);
                else { rule.Kind = f.Result.Kind; rule.Pattern = f.Result.Pattern; rule.Note = f.Result.Note; rule.Enabled = f.Result.Enabled; }
                ctx.SaveRules();
                ctx.Rules.NotifyChanged();
            }
        }

        void DeleteRules()
        {
            var sel = SelectedRules().ToList();
            if (sel.Count == 0) return;
            bool hasBuiltin = sel.Any(r => r.Builtin);
            string msg = $"{sel.Count} kural silinsin mi?" + (hasBuiltin ? "\n\nHazır kurallar silinmez, yalnızca kapatılır (sonraki sürümlerde geri gelmemeleri için)." : "");
            if (MessageBox.Show(this, msg, "Sil", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            foreach (var r in sel)
            {
                if (r.Builtin) r.Enabled = false;
                else ctx.Rules.Rules.Remove(r);
            }
            ctx.SaveRules();
            ctx.Rules.NotifyChanged();
        }

        void ImportRules()
        {
            using (var dlg = new OpenFileDialog { Filter = "Kural dosyası|*.json|Tüm dosyalar|*.*" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var rules = RuleSet.FromJson(File.ReadAllText(dlg.FileName, Encoding.UTF8));
                    int added = 0;
                    foreach (var r in rules)
                    {
                        var ex = ctx.Rules.Rules.FirstOrDefault(x => x.Kind == r.Kind && x.Pattern.Equals(r.Pattern, StringComparison.OrdinalIgnoreCase));
                        if (ex != null) { ex.Enabled = r.Enabled; continue; }
                        r.Builtin = false;
                        ctx.Rules.Rules.Add(r);
                        added++;
                    }
                    ctx.SaveRules();
                    ctx.Rules.NotifyChanged();
                    SetStatus($"{added} yeni kural eklendi, {rules.Count - added} var olan kural güncellendi.");
                }
                catch (Exception ex) { MessageBox.Show(this, "Okunamadı: " + ex.Message, "İçe aktar", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            }
        }

        void ExportRules()
        {
            using (var dlg = new SaveFileDialog { Filter = "Kural dosyası|*.json", FileName = "MetroKafeRegMon-yoksay.json" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                File.WriteAllText(dlg.FileName, RuleSet.ToJson(ctx.Rules.Rules), Encoding.UTF8);
                SetStatus("Kurallar kaydedildi: " + dlg.FileName);
            }
        }

        void ResetBuiltins()
        {
            if (MessageBox.Show(this, "Hazır kurallar varsayılan açık/kapalı durumlarına döndürülsün mü? Kendi eklediğiniz kurallara dokunulmaz.", "Sıfırla",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            ctx.Rules.Rules.RemoveAll(r => r.Builtin);
            ctx.Rules.Rules.AddRange(RuleSet.Builtins());
            ctx.SaveRules();
            ctx.Rules.NotifyChanged();
        }
    }

    class RuleEditForm : Form
    {
        public IgnoreRule Result;

        public RuleEditForm(IgnoreRule rule)
        {
            Text = rule == null ? "Kural ekle" : "Kuralı düzenle";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            Font = Theme.Ui(9.5f);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            ClientSize = new Size(640, 250);
            Theme.DarkTitleBar(this);

            var kind = Theme.Combo(220);
            foreach (RuleKind k in Enum.GetValues(typeof(RuleKind))) kind.Items.Add(IgnoreRule.KindText(k));
            kind.SelectedIndex = (int)(rule?.Kind ?? RuleKind.Key);
            var pattern = Theme.TextBox(608);
            pattern.Text = rule?.Pattern ?? "";
            pattern.Font = Theme.Mono(10f);
            var note = Theme.TextBox(608);
            note.Text = rule?.Note ?? "";
            var enabled = new ToggleSwitch("Açık") { Checked = rule?.Enabled ?? true };
            var help = Theme.Label("", 8.75f, Theme.TextDim);
            void UpdateHelp() => help.Text = kind.SelectedIndex == 0
                ? "Örn. HKLM\\SOFTWARE\\Microsoft\\Windows Defender  ·  HKEY_… uzun adları da olur  ·  * joker"
                : kind.SelectedIndex == 1 ? "Örn. MsMpEng.exe  ·  *Updater*.exe" : "Örn. LastUpdateTime  ·  *Timestamp*";
            kind.SelectedIndexChanged += (s, e) => UpdateHelp();
            UpdateHelp();

            int y = 14;
            Place(Theme.Label("Tür:"), 16, y + 4); Place(kind, 120, y); Place(enabled, 360, y); y += 40;
            Place(Theme.Label("Desen:"), 16, y); y += 22;
            Place(pattern, 16, y); y += 30;
            Place(help, 16, y); y += 26;
            Place(Theme.Label("Not:"), 16, y); y += 22;
            Place(note, 16, y);

            var ok = Theme.Button("Kaydet", true, 100);
            var cancel = Theme.Button("Vazgeç", false, 100);
            cancel.DialogResult = DialogResult.Cancel;
            Place(ok, 416, 206); Place(cancel, 524, 206);
            AcceptButton = ok;
            CancelButton = cancel;
            ok.Click += (s, e) =>
            {
                if (string.IsNullOrWhiteSpace(pattern.Text)) { pattern.Focus(); return; }
                Result = new IgnoreRule
                {
                    Kind = (RuleKind)kind.SelectedIndex,
                    Pattern = kind.SelectedIndex == 0 ? RegNative.ToShort(pattern.Text.Trim().TrimEnd('\\')) : pattern.Text.Trim(),
                    Note = note.Text.Trim(),
                    Enabled = enabled.Checked,
                    Builtin = rule?.Builtin ?? false,
                };
                DialogResult = DialogResult.OK;
            };

            void Place(Control c, int x, int yy) { c.Location = new Point(x, yy); Controls.Add(c); }
        }
    }
}
