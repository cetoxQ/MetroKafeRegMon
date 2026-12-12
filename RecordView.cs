using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MetroKafe.RegMon
{
    /// <summary>
    /// Bir oturumun kayıtlarını gösteren sanal liste: arama, tür filtresi, yoksayma kuralları,
    /// dışa aktarma (CSV/HTML/.reg) ve geri alma. Yazılmakta olan (canlı) oturumu da izler.
    /// </summary>
    class RecordView : UserControl
    {
        readonly AppCtx ctx;
        readonly bool live;
        SessionStore store;

        readonly DarkListView list;
        readonly TextBox search, detail;
        readonly Button kindsButton, exportButton, undoButton;
        readonly ToggleSwitch hideIgnored, autoScroll;
        readonly Label countLabel;
        readonly ContextMenuStrip kindsMenu, rowMenu, exportMenu;
        readonly System.Windows.Forms.Timer timer;

        // Görünen satırlar (oturum içindeki kayıt numaraları)
        List<int> view = new List<int>();
        readonly object viewLock = new object();
        int scanned;               // filtreden geçirilen kayıt sayısı
        CancellationTokenSource scanCts;
        Task scanTask;
        bool busy;
        readonly HashSet<ChangeKind> kinds = new HashSet<ChangeKind>((ChangeKind[])Enum.GetValues(typeof(ChangeKind)));

        public event Action<string> Status;

        public RecordView(AppCtx ctx, bool live)
        {
            this.ctx = ctx;
            this.live = live;
            BackColor = Theme.Back;
            Dock = DockStyle.Fill;

            // ---- araç çubuğu
            var bar = Theme.Row(42);
            search = Theme.TextBox(260);
            search.Margin = new Padding(0, 4, 8, 0);
            SetCue(search, "Ara: anahtar, değer, süreç, veri…");
            var debounce = new System.Windows.Forms.Timer { Interval = 350 };
            debounce.Tick += (s, e) => { debounce.Stop(); Refilter(); };
            search.TextChanged += (s, e) => { debounce.Stop(); debounce.Start(); };

            kindsMenu = Theme.Menu();
            kindsMenu.ShowCheckMargin = true;
            foreach (ChangeKind k in Enum.GetValues(typeof(ChangeKind)))
            {
                var kk = k;
                var it = new ToolStripMenuItem(RegFormat.KindText(k)) { Checked = true, CheckOnClick = true, ForeColor = Theme.KindColor(k) };
                it.CheckedChanged += (s, e) => { if (it.Checked) kinds.Add(kk); else kinds.Remove(kk); UpdateKindsButton(); Refilter(); };
                kindsMenu.Items.Add(it);
            }
            kindsMenu.Closing += (s, e) => { if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) e.Cancel = true; };
            kindsButton = Theme.Button("Türler: tümü ▾", false, 150);
            kindsButton.Click += (s, e) => kindsMenu.Show(kindsButton, new Point(0, kindsButton.Height));

            hideIgnored = new ToggleSwitch("Yoksayılanları gizle") { Checked = ctx.Config.HideIgnored };
            hideIgnored.CheckedChanged += (s, e) => { ctx.Config.HideIgnored = hideIgnored.Checked; ctx.SaveConfig(); Refilter(); };
            autoScroll = new ToggleSwitch("Otomatik kaydır") { Checked = ctx.Config.AutoScroll, Visible = live };
            autoScroll.CheckedChanged += (s, e) => { ctx.Config.AutoScroll = autoScroll.Checked; ctx.SaveConfig(); };

            exportMenu = Theme.Menu();
            exportButton = Theme.Button("Dışa aktar ▾", false, 120);
            exportButton.Click += (s, e) => { BuildExportMenu(); exportMenu.Show(exportButton, new Point(0, exportButton.Height)); };
            undoButton = Theme.Button("Geri al…", false, 90);
            undoButton.Click += (s, e) => UndoDirect();

            countLabel = Theme.RowLabel("", Theme.TextDim);

            bar.Controls.AddRange(new Control[] { search, kindsButton, hideIgnored, autoScroll, exportButton, undoButton, countLabel });

            // ---- liste
            list = new DarkListView { Dock = DockStyle.Fill, VirtualMode = true, MultiSelect = true };
            list.Columns.Add("Zaman", 96);
            list.Columns.Add("İşlem", 118);
            list.Columns.Add("Süreç", 150);
            list.Columns.Add("Anahtar", 460);
            list.Columns.Add("Değer", 150);
            list.Columns.Add("Tür", 96);
            list.Columns.Add("Yeni veri", 230);
            list.Columns.Add("Eski veri", 200);
            list.RetrieveVirtualItem += (s, e) => e.Item = MakeItem(e.ItemIndex);
            list.CellColor = (row, col) =>
            {
                if (col == 1) { var r = RecordAt(row); return r == null ? (Color?)null : Theme.KindColor(r.Kind); }
                if (col == 0 || col == 2 || col == 5 || col == 7) return Theme.TextDim;
                return null;
            };
            list.SelectedIndexChanged += (s, e) => ShowDetail();
            list.VirtualItemsSelectionRangeChanged += (s, e) => ShowDetail();
            list.DoubleClick += (s, e) => { var r = SelectedRecords(false).FirstOrDefault(); if (r != null) OpenInRegedit(r.Key); };
            list.KeyDown += (s, e) =>
            {
                if (e.Control && e.KeyCode == Keys.C) CopyRows();
                if (e.Control && e.KeyCode == Keys.A) SelectAll();
            };

            rowMenu = Theme.Menu();
            list.MouseUp += (s, e) => { if (e.Button == MouseButtons.Right && list.SelectedIndices.Count > 0) { BuildRowMenu(); rowMenu.Show(list, e.Location); } };

            // ---- ayrıntı
            detail = new TextBox
            {
                Dock = DockStyle.Bottom,
                Height = 150,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Panel,
                ForeColor = Theme.Text,
                Font = Theme.Mono(9f),
            };
            Theme.DarkScroll(detail);
            var splitter = new Splitter { Dock = DockStyle.Bottom, Height = 5, BackColor = Theme.Border };

            Controls.Add(list);
            Controls.Add(splitter);
            Controls.Add(detail);
            Controls.Add(bar);

            timer = new System.Windows.Forms.Timer { Interval = 300 };
            timer.Tick += (s, e) => OnTick();
            timer.Start();

            ctx.Rules.Changed += OnRulesChanged;
            Disposed += (s, e) => { ctx.Rules.Changed -= OnRulesChanged; timer.Stop(); scanCts?.Cancel(); };
            UpdateCount();
        }

        void OnRulesChanged()
        {
            if (IsHandleCreated) BeginInvoke((Action)(() => { if (hideIgnored.Checked) Refilter(); }));
        }

        public SessionStore Store => store;

        public void SetStore(SessionStore s)
        {
            store = s;
            Refilter();
            detail.Text = "";
        }

        static void SetCue(TextBox tb, string text)
        {
            tb.HandleCreated += (s, e) => SendMessage(tb.Handle, 0x1501 /*EM_SETCUEBANNER*/, (IntPtr)1, text);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);

        void UpdateKindsButton()
        {
            int all = Enum.GetValues(typeof(ChangeKind)).Length;
            kindsButton.Text = kinds.Count == all ? "Türler: tümü ▾" : $"Türler: {kinds.Count}/{all} ▾";
        }

        // ------------------------------------------------------------ filtre

        Func<ChangeRecord, bool> BuildFilter()
        {
            string q = search.Text.Trim();
            var ks = new HashSet<ChangeKind>(kinds);
            bool hide = hideIgnored.Checked;
            var rules = ctx.Rules;
            return r =>
            {
                if (!ks.Contains(r.Kind)) return false;
                if (hide && rules.Ignored(r)) return false;
                if (q.Length == 0) return true;
                return Has(r.Key, q) || Has(r.Value, q) || Has(r.Process, q) ||
                       Has(RegFormat.Data(r.NewType, r.NewData, 2000), q) || Has(RegFormat.Data(r.OldType, r.OldData, 2000), q);
            };
        }

        static bool Has(string s, string q) => s != null && s.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>Filtre değişti: baştan tara.</summary>
        public void Refilter()
        {
            scanCts?.Cancel();
            lock (viewLock) { view = new List<int>(); scanned = 0; }
            list.VirtualListSize = 0;
            list.SelectedIndices.Clear();
            StartScan();
        }

        void StartScan()
        {
            if (store == null || (scanTask != null && !scanTask.IsCompleted)) return;
            int from;
            lock (viewLock) from = scanned;
            if (from >= store.Count) return;
            var cts = new CancellationTokenSource();
            scanCts = cts;
            var filter = BuildFilter();
            var target = view;
            var st = store;
            scanTask = Task.Run(() =>
            {
                var chunk = new List<int>();
                int last = from;
                try
                {
                    foreach (var (i, r) in st.Scan(cts.Token, from))
                    {
                        if (filter(r)) chunk.Add(i);
                        last = i + 1;
                        if (chunk.Count >= 4096 || (i & 16383) == 0) Commit();
                    }
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { ctx.Log("Tarama: " + ex.Message); }
                Commit();

                void Commit()
                {
                    lock (viewLock)
                    {
                        if (cts.IsCancellationRequested || target != view) return;
                        view.AddRange(chunk);
                        scanned = last;
                    }
                    chunk.Clear();
                }
            });
        }

        void OnTick()
        {
            if (store == null) return;
            int n;
            lock (viewLock) n = view.Count;
            bool grew = n != list.VirtualListSize;
            if (grew)
            {
                bool atEnd = list.VirtualListSize == 0 || IsLastVisible();
                list.VirtualListSize = n;
                if (live && autoScroll.Checked && atEnd && n > 0 && list.SelectedIndices.Count <= 1) list.EnsureVisible(n - 1);
            }
            if (scanTask == null || scanTask.IsCompleted) StartScan(); // canlı oturumda yeni kayıtlar
            UpdateCount();
        }

        bool IsLastVisible()
        {
            if (list.VirtualListSize == 0) return true;
            try
            {
                var r = list.GetItemRect(list.VirtualListSize - 1);
                return r.Top <= list.ClientSize.Height + r.Height * 3;
            }
            catch { return true; }
        }

        void UpdateCount()
        {
            if (store == null) { countLabel.Text = "Oturum yok"; return; }
            int total = store.Count, shown;
            bool scanning;
            lock (viewLock) { shown = view.Count; scanning = scanned < total; }
            string t = shown == total ? $"{total:N0} kayıt" : $"{shown:N0} / {total:N0} kayıt";
            if (scanning && !live) t += " (taranıyor…)";
            if (list.SelectedIndices.Count > 1) t += $" · {list.SelectedIndices.Count:N0} seçili";
            countLabel.Text = t;
        }

        // ------------------------------------------------------------ satırlar

        ChangeRecord RecordAt(int row)
        {
            int idx;
            lock (viewLock) { if (row < 0 || row >= view.Count) return null; idx = view[row]; }
            return store?.Get(idx);
        }

        ListViewItem MakeItem(int row)
        {
            var r = RecordAt(row);
            if (r == null) return new ListViewItem(new[] { "", "", "", "", "", "", "", "" });
            return new ListViewItem(new[]
            {
                r.Time.ToString("HH:mm:ss.fff"),
                RegFormat.KindText(r.Kind),
                r.Pid > 0 ? $"{r.Process} ({r.Pid})" : r.Process,
                r.Key,
                RegFormat.ValueLabel(r.Value),
                RegFormat.TypeName(r.NewType >= 0 ? r.NewType : r.OldType),
                RegFormat.Data(r.NewType, r.NewData, 200),
                RegFormat.Data(r.OldType, r.OldData, 200),
            });
        }

        void SelectAll()
        {
            if (list.VirtualListSize == 0) return;
            // Sanal listede hepsini seçmek için LVM_SETITEMSTATE(-1)
            var item = new LVITEM { mask = 8, state = 2, stateMask = 2 };
            SendMessageItem(list.Handle, 0x1000 + 43, (IntPtr)(-1), ref item);
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct LVITEM { public int mask, iItem, iSubItem, state, stateMask; public IntPtr pszText; public int cchTextMax, iImage; public IntPtr lParam; }

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessage")]
        static extern IntPtr SendMessageItem(IntPtr h, int msg, IntPtr w, ref LVITEM l);

        /// <summary>Seçili kayıtlar; <paramref name="allIfNone"/> ve seçim 1'den azsa görünen tüm kayıtlar.</summary>
        List<ChangeRecord> SelectedRecords(bool allIfSingle)
        {
            var res = new List<ChangeRecord>();
            if (store == null) return res;
            var sel = list.SelectedIndices.Cast<int>().OrderBy(i => i).ToList();
            if (allIfSingle && sel.Count <= 1)
            {
                int[] all;
                lock (viewLock) all = view.ToArray();
                foreach (var i in all) { var r = store.Get(i); if (r != null) res.Add(r); }
                return res;
            }
            foreach (var row in sel) { var r = RecordAt(row); if (r != null) res.Add(r); }
            return res;
        }

        string ScopeText => list.SelectedIndices.Count > 1 ? $"seçili {list.SelectedIndices.Count:N0} satır" : $"görünen {list.VirtualListSize:N0} satır";

        void ShowDetail()
        {
            if (list.SelectedIndices.Count != 1) { detail.Text = list.SelectedIndices.Count > 1 ? $"{list.SelectedIndices.Count:N0} satır seçili." : ""; UpdateCount(); return; }
            var r = RecordAt(list.SelectedIndices[0]);
            if (r == null) return;
            var sb = new StringBuilder();
            sb.AppendLine($"{RegFormat.KindText(r.Kind)}   {r.Time:yyyy-MM-dd HH:mm:ss.fff}   {(r.Pid > 0 ? r.Process + " (PID " + r.Pid + ")" : r.Process)}");
            sb.AppendLine("Anahtar: " + RegNative.ToLong(r.Key));
            if (r.Value != null) sb.AppendLine("Değer:   " + RegFormat.ValueLabel(r.Value));
            if (r.NewData != null) { sb.AppendLine(); sb.AppendLine("── Yeni ──"); sb.Append(RegFormat.Detail(r.NewType, r.NewData)); }
            if (r.OldData != null) { sb.AppendLine(); sb.AppendLine("── Eski ──"); sb.Append(RegFormat.Detail(r.OldType, r.OldData)); }
            if (r.Kind == ChangeKind.ValueSet) { sb.AppendLine(); sb.AppendLine("Not: değerin izleme başlamadan önceki hali bilinmiyor (yeni mi eklendi, değişti mi belli değil)."); }
            detail.Text = sb.ToString().Replace("\n", "\r\n").Replace("\r\r\n", "\r\n");
            UpdateCount();
        }

        // ------------------------------------------------------------ sağ tık

        void BuildRowMenu()
        {
            rowMenu.Items.Clear();
            var sel = SelectedRecords(false);
            if (sel.Count == 0) return;
            var r = sel[0];

            void Add(string text, Action a, bool enabled = true) => rowMenu.Items.Add(new ToolStripMenuItem(text, null, (s, e) => a()) { Enabled = enabled });

            Add($"Bu anahtarı yoksay (alt ağaç dahil): {Short(r.Key)}", () => AddRule(RuleKind.Key, r.Key, ""));
            string parent = RegNative.Parent(r.Key);
            if (parent != null && parent.Contains('\\')) Add($"Üst anahtarı yoksay: {Short(parent)}", () => AddRule(RuleKind.Key, parent, ""));
            if (!string.IsNullOrEmpty(r.Process) && !r.Process.StartsWith("PID ")) Add($"Bu süreci yoksay: {r.Process}", () => AddRule(RuleKind.Process, r.Process, ""));
            if (!string.IsNullOrEmpty(r.Value)) Add($"Bu değer adını her yerde yoksay: {Short(r.Value, 40)}", () => AddRule(RuleKind.Value, r.Value, ""));
            rowMenu.Items.Add(new ToolStripSeparator());
            Add("Regedit'te aç", () => OpenInRegedit(r.Key));
            Add("Anahtar yolunu kopyala", () => Clipboard.SetText(RegNative.ToLong(r.Key)));
            Add("Satırları kopyala\tCtrl+C", CopyRows);
            rowMenu.Items.Add(new ToolStripSeparator());
            Add($"Geri alma .reg dosyası kaydet ({sel.Count:N0} satır)…", () => SaveReg(sel, undo: true));
            Add($"İleri .reg dosyası kaydet ({sel.Count:N0} satır)…", () => SaveReg(sel, undo: false));
            Add($"Seçilileri geri al ({sel.Count:N0} satır)…", () => UndoDirect(sel));
        }

        static string Short(string s, int max = 70) => s.Length <= max ? s : "…" + s.Substring(s.Length - max);

        void AddRule(RuleKind kind, string pattern, string note)
        {
            if (ctx.Rules.Rules.Any(x => x.Kind == kind && x.Pattern.Equals(pattern, StringComparison.OrdinalIgnoreCase)))
            {
                var ex = ctx.Rules.Rules.First(x => x.Kind == kind && x.Pattern.Equals(pattern, StringComparison.OrdinalIgnoreCase));
                ex.Enabled = true;
            }
            else ctx.Rules.Rules.Add(new IgnoreRule { Kind = kind, Pattern = pattern, Note = note.Length > 0 ? note : "Listeden eklendi " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") });
            ctx.SaveRules();
            ctx.Rules.NotifyChanged();
            Status?.Invoke($"Yoksayma kuralı eklendi: {IgnoreRule.KindText(kind)} → {pattern}");
            if (!hideIgnored.Checked) hideIgnored.Checked = true;
        }

        public static void OpenInRegedit(string key)
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Applets\Regedit"))
                {
                    // Anahtar silinmişse var olan en yakın üst anahtarı aç
                    string p = key;
                    while (p != null && p.Contains('\\') && !RegNative.Exists(p)) p = RegNative.Parent(p);
                    k.SetValue("LastKey", RegNative.ToLong(p ?? key));
                }
                Process.Start(new ProcessStartInfo("regedit.exe", "-m") { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show("Regedit açılamadı: " + ex.Message, "MetroKafeRegMon", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        void CopyRows()
        {
            var sel = SelectedRecords(false);
            if (sel.Count == 0) return;
            var sb = new StringBuilder();
            foreach (var r in sel.Take(100000))
                sb.Append(r.Time.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append('\t').Append(RegFormat.KindText(r.Kind)).Append('\t')
                  .Append(r.Process).Append('\t').Append(RegNative.ToLong(r.Key)).Append('\t').Append(RegFormat.ValueLabel(r.Value)).Append('\t')
                  .Append(RegFormat.TypeName(r.NewType >= 0 ? r.NewType : r.OldType)).Append('\t')
                  .Append(RegFormat.Data(r.NewType, r.NewData, 4000)).Append('\t').Append(RegFormat.Data(r.OldType, r.OldData, 4000)).Append("\r\n");
            Clipboard.SetText(sb.ToString());
            Status?.Invoke($"{sel.Count:N0} satır panoya kopyalandı.");
        }

        // ------------------------------------------------------------ dışa aktarma

        void BuildExportMenu()
        {
            exportMenu.Items.Clear();
            string scope = ScopeText;
            exportMenu.Items.Add(new ToolStripMenuItem($"CSV (Excel) — {scope}", null, (s, e) => Export("csv")));
            exportMenu.Items.Add(new ToolStripMenuItem($"HTML rapor — {scope}", null, (s, e) => Export("html")));
            exportMenu.Items.Add(new ToolStripSeparator());
            exportMenu.Items.Add(new ToolStripMenuItem($"Geri alma .reg — {scope}", null, (s, e) => SaveReg(SelectedRecords(true), true)));
            exportMenu.Items.Add(new ToolStripMenuItem($"İleri .reg (değişiklikleri uygula) — {scope}", null, (s, e) => SaveReg(SelectedRecords(true), false)));
            exportMenu.Items.Add(new ToolStripSeparator());
            exportMenu.Items.Add(new ToolStripMenuItem("Oturum klasörünü aç", null, (s, e) => { if (store != null) Process.Start("explorer.exe", "\"" + store.Dir + "\""); }) { Enabled = store != null });
        }

        string SuggestName(string ext) => (store?.Info?.Name ?? "kayitlar").Replace(':', '-').Replace('\\', '-').Replace('/', '-') + "." + ext;

        void Export(string kind)
        {
            if (store == null || busy) return;
            using (var dlg = new SaveFileDialog
            {
                Filter = kind == "csv" ? "CSV dosyası|*.csv" : "HTML dosyası|*.html",
                FileName = SuggestName(kind),
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                var recs = SelectedRecords(true);
                string file = dlg.FileName;
                RunBusy($"{recs.Count:N0} satır dışa aktarılıyor…", () =>
                {
                    if (kind == "csv") WriteCsv(file, recs); else WriteHtml(file, recs, store.Info);
                    return $"Kaydedildi: {file}";
                });
            }
        }

        void RunBusy(string msg, Func<string> work)
        {
            busy = true;
            exportButton.Enabled = undoButton.Enabled = false;
            Status?.Invoke(msg);
            Cursor = Cursors.WaitCursor;
            Task.Run(work).ContinueWith(t =>
            {
                busy = false;
                exportButton.Enabled = undoButton.Enabled = true;
                Cursor = Cursors.Default;
                if (t.IsFaulted)
                {
                    var ex = t.Exception.InnerException ?? t.Exception;
                    ctx.Log("Dışa aktarma: " + ex);
                    MessageBox.Show(this, ex.Message, "MetroKafeRegMon", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    Status?.Invoke("Hata: " + ex.Message);
                }
                else Status?.Invoke(t.Result);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        static string Csv(string s) => s == null ? "" : (s.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s);

        static void WriteCsv(string file, List<ChangeRecord> recs)
        {
            using (var w = new StreamWriter(file, false, new UTF8Encoding(true)))
            {
                w.WriteLine("Zaman;İşlem;Süreç;PID;Anahtar;Değer;Tür;Yeni veri;Eski tür;Eski veri");
                foreach (var r in recs)
                    w.WriteLine(string.Join(";", new[]
                    {
                        r.Time.ToString("yyyy-MM-dd HH:mm:ss.fff"), RegFormat.KindText(r.Kind), r.Process, r.Pid.ToString(),
                        RegNative.ToLong(r.Key), RegFormat.ValueLabel(r.Value), RegFormat.TypeName(r.NewType),
                        RegFormat.Data(r.NewType, r.NewData, 32000), RegFormat.TypeName(r.OldType), RegFormat.Data(r.OldType, r.OldData, 32000)
                    }.Select(Csv)));
            }
        }

        static void WriteHtml(string file, List<ChangeRecord> recs, SessionInfo info)
        {
            string H(string s) => WebUtility.HtmlEncode(s ?? "");
            using (var w = new StreamWriter(file, false, new UTF8Encoding(false)))
            {
                w.WriteLine("<!doctype html><html lang=\"tr\"><head><meta charset=\"utf-8\"><title>" + H(info?.Name) + " - MetroKafeRegMon</title><style>");
                w.WriteLine("body{background:#101318;color:#e2e6ec;font:13px Segoe UI,sans-serif;margin:20px}h1{color:#f49c2a;font:600 22px Bahnschrift,Segoe UI}");
                w.WriteLine(".m{color:#8c94a0;margin-bottom:14px}table{border-collapse:collapse;width:100%}th{position:sticky;top:0;background:#181c23;color:#8c94a0;text-align:left;padding:6px;border-bottom:1px solid #3a404c}");
                w.WriteLine("td{padding:4px 6px;border-bottom:1px solid #1c2028;vertical-align:top;word-break:break-all}tr:nth-child(even){background:#14171d}.d{font-family:Consolas,monospace;font-size:12px}");
                w.WriteLine(".k1,.k3{color:#6ed250}.k2,.k6{color:#f0503c}.k4{color:#ecc846}.k5{color:#64aaf0}.t{color:#8c94a0;white-space:nowrap}</style></head><body>");
                w.WriteLine($"<h1>{H(info?.Name)}</h1><div class=\"m\">{H(info?.Type)} oturumu · {info?.Started:yyyy-MM-dd HH:mm:ss} · {recs.Count:N0} kayıt · MetroKafeRegMon v{AppCtx.AppVersion}</div>");
                var counts = recs.GroupBy(r => r.Kind).OrderBy(g => g.Key).Select(g => $"<span class=\"k{(int)g.Key}\">{H(RegFormat.KindText(g.Key))}: {g.Count():N0}</span>");
                w.WriteLine("<div class=\"m\">" + string.Join(" · ", counts) + "</div>");
                w.WriteLine("<table><tr><th>Zaman</th><th>İşlem</th><th>Süreç</th><th>Anahtar</th><th>Değer</th><th>Tür</th><th>Yeni veri</th><th>Eski veri</th></tr>");
                foreach (var r in recs)
                    w.WriteLine($"<tr><td class=\"t\">{r.Time:HH:mm:ss.fff}</td><td class=\"k{(int)r.Kind} t\">{H(RegFormat.KindText(r.Kind))}</td><td class=\"t\">{H(r.Process)}{(r.Pid > 0 ? " (" + r.Pid + ")" : "")}</td>" +
                                $"<td>{H(r.Key)}</td><td>{H(RegFormat.ValueLabel(r.Value))}</td><td class=\"t\">{H(RegFormat.TypeName(r.NewType >= 0 ? r.NewType : r.OldType))}</td>" +
                                $"<td class=\"d\">{H(RegFormat.Data(r.NewType, r.NewData, 1000))}</td><td class=\"d\">{H(RegFormat.Data(r.OldType, r.OldData, 1000))}</td></tr>");
                w.WriteLine("</table></body></html>");
            }
        }

        void SaveReg(List<ChangeRecord> recs, bool undo)
        {
            if (recs.Count == 0) return;
            using (var dlg = new SaveFileDialog { Filter = "Kayıt dosyası|*.reg", FileName = SuggestName(undo ? "geri-al.reg" : "ileri.reg") })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                var res = undo ? RegFile.Undo(recs) : RegFile.Forward(recs);
                RegFile.Save(dlg.FileName, res.Text);
                Status?.Invoke($"Kaydedildi: {dlg.FileName} ({res.Lines:N0} satır{(res.Skipped > 0 ? $", {res.Skipped:N0} uygulanamaz satır dosyada not olarak" : "")})");
            }
        }

        /// <summary>Seçili (ya da görünen) değişiklikleri doğrudan geri alır; önce yedek .reg yazar.</summary>
        void UndoDirect(List<ChangeRecord> recs = null)
        {
            if (store == null || busy) return;
            string scope = ScopeText;
            recs = recs ?? SelectedRecords(true);
            if (recs.Count == 0) return;
            var res = RegFile.Undo(recs);
            string msg = $"{recs.Count:N0} değişiklik ({(recs.Count == list.SelectedIndices.Count ? "seçili satırlar" : scope)}) geri alınacak.\n\n" +
                         $"• Eklenen anahtarlar ve değerler silinir\n• Değişen/silinen değerler eski haline döner\n" +
                         (res.Skipped > 0 ? $"• {res.Skipped:N0} satır geri alınamaz (önceki veri bilinmiyor), atlanır\n" : "") +
                         "\nÖnce oturum klasörüne bir yedek ve geri alma dosyası yazılır. Devam edilsin mi?";
            if (MessageBox.Show(this, msg, "Geri al", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string undoFile = Path.Combine(store.Dir, $"geri-al-{stamp}.reg");
            string backup = Path.Combine(store.Dir, $"yedek-{stamp}.reg");
            RunBusy("Geri alınıyor…", () =>
            {
                RegFile.Save(backup, BackupOf(recs));
                RegFile.Save(undoFile, res.Text);
                var (ok, output) = RegFile.Import(undoFile);
                ctx.Log($"Geri alma: {undoFile} → {(ok ? "tamam" : "HATA")} {output}");
                if (!ok) throw new Exception("reg.exe içe aktarma başarısız: " + output + "\n\nDosya: " + undoFile);
                return $"Geri alındı ({recs.Count:N0} satır). Yedek: {backup}";
            });
        }

        /// <summary>Etkilenen değerlerin şu anki hali (geri almayı da geri almak için).</summary>
        static string BackupOf(List<ChangeRecord> recs)
        {
            var now = new List<ChangeRecord>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in recs)
            {
                if (r.Value == null)
                {
                    if (seen.Add(r.Key + "\\") && RegNative.Exists(r.Key)) now.Add(new ChangeRecord { Kind = ChangeKind.KeyCreated, Key = r.Key });
                    continue;
                }
                if (!seen.Add(r.Key + "\0" + r.Value)) continue;
                if (RegNative.TryRead(r.Key, r.Value, out var v))
                    now.Add(new ChangeRecord { Kind = ChangeKind.ValueSet, Key = r.Key, Value = r.Value, NewType = v.Type, NewData = v.Data });
                else
                    now.Add(new ChangeRecord { Kind = ChangeKind.ValueDeleted, Key = r.Key, Value = r.Value });
            }
            return RegFile.Forward(now).Text;
        }
    }
}
