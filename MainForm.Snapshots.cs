using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MetroKafe.RegMon
{
    partial class MainForm
    {
        DarkListView snapList;
        List<SnapshotInfo> snapshots = new List<SnapshotInfo>();
        TextBox snapRoots;
        Button snapBefore, snapAfter, snapCompare, snapDelete, snapCancel;
        Label snapProgress, snapTarget;
        CancellationTokenSource snapshotCts;

        Control BuildSnapshotPage()
        {
            var page = new Panel { BackColor = Theme.Back };

            var intro = Theme.Label(
                "Kurulumdan önce bir görüntü alın, oyunu/kurulumu çalıştırın, sonra ikinci görüntüyü alın: aradaki tüm eklenen, değişen ve silinen\n" +
                "anahtar ve değerler listelenir. Canlı izlemeden farklı olarak hiçbir değişikliği kaçırmaz ve eski değerleri kesin olarak bilir.", 9.5f, Theme.TextDim);
            intro.Dock = DockStyle.Top;
            intro.Padding = new Padding(0, 0, 0, 8);

            var row1 = Theme.Row(44);
            snapBefore = Theme.Button("1)  Önce görüntüsü al", true, 200);
            snapBefore.Click += (s, e) => TakeSnapshot("Önce", compareAfter: false);
            snapAfter = Theme.Button("2)  Sonra görüntüsü al ve karşılaştır", true, 290);
            snapAfter.Click += (s, e) => TakeSnapshot("Sonra", compareAfter: true);
            snapCancel = Theme.Button("İptal", false, 80);
            snapCancel.Visible = false;
            snapCancel.Click += (s, e) => snapshotCts?.Cancel();
            snapTarget = Theme.RowLabel("", Theme.TextDim);
            row1.Controls.AddRange(new Control[] { snapBefore, snapAfter, snapCancel, snapTarget });

            var row2 = Theme.Row(28);
            snapProgress = Theme.RowLabel("", Theme.Accent);
            snapProgress.Margin = new Padding(0, 4, 0, 0);
            row2.Controls.Add(snapProgress);

            // Sağ: taranacak kökler
            var right = new Panel { Dock = DockStyle.Right, Width = 300, Padding = new Padding(16, 0, 0, 0), BackColor = Theme.Back };
            var rootsLabel = Theme.Label("Taranacak kökler (her satıra bir tane):", 9.5f, Theme.TextDim);
            rootsLabel.Dock = DockStyle.Top;
            snapRoots = Theme.TextBox(260, multiline: true);
            snapRoots.Dock = DockStyle.Top;
            snapRoots.Height = 110;
            snapRoots.Font = Theme.Mono(9.5f);
            snapRoots.ScrollBars = ScrollBars.Vertical;
            Theme.DarkScroll(snapRoots);
            snapRoots.Text = ctx.Config.SnapshotRoots;
            snapRoots.TextChanged += (s, e) => { ctx.Config.SnapshotRoots = snapRoots.Text; ctx.SaveConfig(); };
            var rootsHelp = Theme.Label(
                "Varsayılan: HKLM\\SOFTWARE, HKLM\\SYSTEM, HKCU, HKU.\n" +
                "Tam tarama 30-60 sn sürer ve ~25 MB yer kaplar.\n" +
                "Karşılaştırma yalnızca iki görüntüde de taranan\nyerleri kapsar.\n\n" +
                "Yoksayma kuralları karşılaştırmada uygulanır ama\nsatırlar silinmez: listede \"Yoksayılanları gizle\"\nkapatılarak görülebilir.", 9f, Theme.TextDim);
            rootsHelp.AutoSize = true;
            rootsHelp.MaximumSize = new System.Drawing.Size(280, 0);
            rootsHelp.Dock = DockStyle.Top;
            rootsHelp.Padding = new Padding(0, 8, 0, 0);
            right.Controls.Add(rootsHelp);
            right.Controls.Add(snapRoots);
            right.Controls.Add(rootsLabel);

            // Görüntü listesi
            var listTitle = Theme.Label("Alınmış görüntüler", 10f, Theme.Text, System.Drawing.FontStyle.Bold);
            listTitle.Dock = DockStyle.Top;
            listTitle.Padding = new Padding(0, 6, 0, 4);
            snapList = new DarkListView { Dock = DockStyle.Fill, MultiSelect = true };
            snapList.Columns.Add("Ad", 260);
            snapList.Columns.Add("Tarih", 150);
            snapList.Columns.Add("Anahtar", 100);
            snapList.Columns.Add("Değer", 100);
            snapList.Columns.Add("Erişilemeyen", 100);
            snapList.Columns.Add("Süre", 70);
            snapList.Columns.Add("Boyut", 80);
            snapList.Columns.Add("Kökler", 300);
            snapList.SelectedIndexChanged += (s, e) => UpdateSnapButtons();

            var row3 = Theme.Row(42);
            row3.Dock = DockStyle.Bottom;
            row3.Padding = new Padding(0, 8, 0, 0);
            snapCompare = Theme.Button("Seçili iki görüntüyü karşılaştır", false, 240);
            snapCompare.Click += (s, e) =>
            {
                var sel = snapList.SelectedIndices.Cast<int>().Select(i => snapshots[i]).OrderBy(x => x.Created).ToList();
                if (sel.Count == 2) RunDiff(sel[0], sel[1]);
            };
            snapDelete = Theme.Button("Sil", false, 80);
            snapDelete.Click += (s, e) => DeleteSnapshots();
            var openDir = Theme.Button("Klasörü aç", false, 110);
            openDir.Click += (s, e) => Process.Start("explorer.exe", "\"" + ctx.SnapshotsDir + "\"");
            row3.Controls.AddRange(new Control[] { snapCompare, snapDelete, openDir });

            var left = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Back };
            left.Controls.Add(snapList);
            left.Controls.Add(row3);
            left.Controls.Add(listTitle);

            page.Controls.Add(left);
            page.Controls.Add(right);
            page.Controls.Add(row2);
            page.Controls.Add(row1);
            page.Controls.Add(intro);
            return page;
        }

        void RefreshSnapshots()
        {
            snapshots = Snapshot.List(ctx.SnapshotsDir);
            snapList.BeginUpdate();
            snapList.Items.Clear();
            foreach (var s in snapshots)
            {
                long size = File.Exists(s.File) ? new FileInfo(s.File).Length : 0;
                snapList.Items.Add(new ListViewItem(new[]
                {
                    s.Name, s.Created.ToString("yyyy-MM-dd HH:mm:ss"), s.Keys.ToString("N0"), s.Values.ToString("N0"), s.Denied.ToString("N0"),
                    s.Seconds.ToString("0.0") + " sn", (size / 1024.0 / 1024.0).ToString("0.0") + " MB", string.Join(", ", s.Roots ?? new string[0])
                }));
            }
            snapList.EndUpdate();
            snapList.FillLastColumn();
            UpdateSnapButtons();
        }

        SnapshotInfo CompareBase()
        {
            if (snapList.SelectedIndices.Count == 1) return snapshots[snapList.SelectedIndices[0]];
            return snapshots.FirstOrDefault();
        }

        void UpdateSnapButtons()
        {
            bool busy = snapshotCts != null;
            snapBefore.Enabled = !busy;
            var b = CompareBase();
            snapAfter.Enabled = !busy && b != null;
            snapCompare.Enabled = !busy && snapList.SelectedIndices.Count == 2;
            snapDelete.Enabled = !busy && snapList.SelectedIndices.Count > 0;
            snapTarget.Text = b == null ? "Önce bir görüntü alın." : $"2. adımda karşılaştırılacak görüntü: {b.Name}  ({b.Created:dd.MM HH:mm})";
        }

        string[] Roots() => snapRoots.Text.Split(new[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(r => r.Trim()).Where(r => r.Length > 0).ToArray();

        void TakeSnapshot(string label, bool compareAfter)
        {
            var roots = Roots();
            if (roots.Length == 0) { MessageBox.Show(this, "En az bir kök girin (ör. HKLM\\SOFTWARE).", "Görüntü"); return; }
            var bad = roots.Where(r => !RegNative.Exists(RegNative.ToShort(r))).ToList();
            if (bad.Count > 0) { MessageBox.Show(this, "Açılamayan kök: " + string.Join(", ", bad), "Görüntü", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            var compareWith = compareAfter ? CompareBase() : null;

            string name = $"{label} {DateTime.Now:yyyy-MM-dd HH.mm.ss}";
            string file = Path.Combine(ctx.SnapshotsDir, name.Replace(' ', '_').Replace(':', '.') + Snapshot.Ext);
            var progress = new Snapshot.Progress();
            snapshotCts = new CancellationTokenSource();
            var ct = snapshotCts.Token;
            snapCancel.Visible = true;
            UpdateSnapButtons();
            var tick = new System.Windows.Forms.Timer { Interval = 250 };
            var sw = Stopwatch.StartNew();
            tick.Tick += (s, e) => snapProgress.Text = $"Görüntü alınıyor… {progress.Keys:N0} anahtar, {progress.Values:N0} değer  ({sw.Elapsed.TotalSeconds:0} sn)   {Trim(progress.Current, 90)}";
            tick.Start();
            ctx.Log("Görüntü alınıyor: " + file);

            Task.Run(() => Snapshot.Capture(file, name, roots, progress, ct)).ContinueWith(t =>
            {
                tick.Stop();
                tick.Dispose();
                snapshotCts = null;
                snapCancel.Visible = false;
                if (t.IsCanceled || (t.IsFaulted && t.Exception.InnerException is OperationCanceledException))
                {
                    snapProgress.Text = "Görüntü iptal edildi.";
                    UpdateSnapButtons();
                    return;
                }
                if (t.IsFaulted)
                {
                    var ex = t.Exception.InnerException ?? t.Exception;
                    ctx.Log("Görüntü hatası: " + ex);
                    snapProgress.Text = "Hata: " + ex.Message;
                    UpdateSnapButtons();
                    return;
                }
                var info = t.Result;
                snapProgress.Text = $"Görüntü alındı: {info.Name} — {info.Keys:N0} anahtar, {info.Values:N0} değer, {info.Seconds:0.0} sn";
                SetStatus(snapProgress.Text);
                RefreshSnapshots();
                if (compareWith != null) RunDiff(compareWith, info);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        static string Trim(string s, int max) => s == null ? "" : s.Length <= max ? s : "…" + s.Substring(s.Length - max);

        void RunDiff(SnapshotInfo before, SnapshotInfo after)
        {
            if (snapshotCts != null) return;
            snapshotCts = new CancellationTokenSource();
            var ct = snapshotCts.Token;
            snapCancel.Visible = true;
            UpdateSnapButtons();
            long compared = 0;
            var tick = new System.Windows.Forms.Timer { Interval = 250 };
            tick.Tick += (s, e) => snapProgress.Text = $"Karşılaştırılıyor… {Interlocked.Read(ref compared):N0} anahtar";
            tick.Start();
            string name = $"Fark: {before.Name} → {after.Name}";
            var store = SessionStore.Create(ctx.SessionsDir, SessionInfo.Diff, name);

            Task.Run(() =>
            {
                var st = Snapshot.Diff(before.File, after.File, ctx.Rules, store, n => Interlocked.Exchange(ref compared, n), ct);
                store.Info.Note = st.ToString();
                store.Finish();
                return st;
            }).ContinueWith(t =>
            {
                tick.Stop();
                tick.Dispose();
                snapshotCts = null;
                snapCancel.Visible = false;
                string dir = store.Dir;
                store.Dispose();
                UpdateSnapButtons();
                if (t.IsFaulted || t.IsCanceled)
                {
                    var ex = t.Exception?.InnerException;
                    try { Directory.Delete(dir, true); } catch { }
                    snapProgress.Text = ex is OperationCanceledException || t.IsCanceled ? "Karşılaştırma iptal edildi." : "Hata: " + ex?.Message;
                    if (ex != null && !(ex is OperationCanceledException)) ctx.Log("Karşılaştırma hatası: " + ex);
                    return;
                }
                snapProgress.Text = "Karşılaştırma bitti: " + t.Result;
                ctx.Log(name + ": " + t.Result);
                SetStatus(snapProgress.Text);
                OpenSession(dir);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void DeleteSnapshots()
        {
            var sel = snapList.SelectedIndices.Cast<int>().Select(i => snapshots[i]).ToList();
            if (sel.Count == 0) return;
            if (MessageBox.Show(this, $"{sel.Count} görüntü kalıcı olarak silinsin mi?\n\n" + string.Join("\n", sel.Select(s => s.Name)), "Sil",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            foreach (var s in sel)
            {
                try { File.Delete(s.File); File.Delete(Path.ChangeExtension(s.File, ".json")); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "Sil"); }
            }
            RefreshSnapshots();
        }
    }
}
