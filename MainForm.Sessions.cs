using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace MetroKafe.RegMon
{
    partial class MainForm
    {
        DarkListView sessionList;
        List<(string dir, SessionInfo info)> sessions = new List<(string, SessionInfo)>();
        RecordView sessionView;
        SessionStore viewerStore;
        Label sessionTitle, sessionTotals;

        Control BuildSessionsPage()
        {
            var page = new Panel { BackColor = Theme.Back };

            var row = Theme.Row(42);
            var open = Theme.Button("Aç", true, 80);
            open.Click += (s, e) => { var d = SelectedSessionDirs().FirstOrDefault(); if (d != null) OpenSession(d); };
            var rename = Theme.Button("Yeniden adlandır", false, 140);
            rename.Click += (s, e) => RenameSession();
            var delete = Theme.Button("Sil", false, 70);
            delete.Click += (s, e) => DeleteSessions();
            var folder = Theme.Button("Klasörü aç", false, 110);
            folder.Click += (s, e) => Process.Start("explorer.exe", "\"" + (SelectedSessionDirs().FirstOrDefault() ?? ctx.SessionsDir) + "\"");
            var refresh = Theme.Button("Yenile", false, 80);
            refresh.Click += (s, e) => RefreshSessions();
            sessionTotals = Theme.RowLabel("", Theme.TextDim);
            row.Controls.AddRange(new Control[] { open, rename, delete, folder, refresh, sessionTotals });

            sessionList = new DarkListView { Dock = DockStyle.Top, Height = 190, MultiSelect = true };
            sessionList.Columns.Add("Ad", 420);
            sessionList.Columns.Add("Tür", 70);
            sessionList.Columns.Add("Başlangıç", 140);
            sessionList.Columns.Add("Süre", 80);
            sessionList.Columns.Add("Kayıt", 100);
            sessionList.Columns.Add("Boyut", 80);
            sessionList.Columns.Add("Özet", 300);
            sessionList.DoubleClick += (s, e) => { var d = SelectedSessionDirs().FirstOrDefault(); if (d != null) OpenSession(d); };
            sessionList.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) DeleteSessions(); if (e.KeyCode == Keys.Enter) { var d = SelectedSessionDirs().FirstOrDefault(); if (d != null) OpenSession(d); } };

            var splitter = new Splitter { Dock = DockStyle.Top, Height = 5, BackColor = Theme.Border };
            sessionTitle = Theme.Label("Bir oturum açın (çift tıklayın).", 10f, Theme.Accent, System.Drawing.FontStyle.Bold);
            sessionTitle.AutoSize = false;
            sessionTitle.Dock = DockStyle.Top;
            sessionTitle.Height = 30;
            sessionTitle.TextAlign = System.Drawing.ContentAlignment.MiddleLeft;
            sessionTitle.AutoEllipsis = true;

            sessionView = new RecordView(ctx, live: false);
            sessionView.Status += SetStatus;

            page.Controls.Add(sessionView);
            page.Controls.Add(sessionTitle);
            page.Controls.Add(splitter);
            page.Controls.Add(sessionList);
            page.Controls.Add(row);
            return page;
        }

        IEnumerable<string> SelectedSessionDirs() => sessionList.SelectedIndices.Cast<int>().Select(i => sessions[i].dir);

        void RefreshSessions()
        {
            sessions = SessionStore.List(ctx.SessionsDir);
            sessionList.BeginUpdate();
            sessionList.Items.Clear();
            long total = 0;
            foreach (var (dir, info) in sessions)
            {
                long size = SessionStore.DirSize(dir);
                total += size;
                bool active = liveStore != null && monitor != null && monitor.Running && dir.Equals(liveStore.Dir, StringComparison.OrdinalIgnoreCase);
                string dur = info.Ended.HasValue ? (info.Ended.Value - info.Started).ToString(@"hh\:mm\:ss") : active ? "sürüyor" : "";
                var it = new ListViewItem(new[]
                {
                    info.Name, info.Type, info.Started.ToString("yyyy-MM-dd HH:mm:ss"), dur,
                    (active ? liveStore.Count : info.Count).ToString("N0"), SizeText(size), info.Note ?? ""
                });
                if (active) it.ForeColor = Theme.Ok;
                sessionList.Items.Add(it);
            }
            sessionList.EndUpdate();
            sessionList.FillLastColumn();
            sessionTotals.Text = $"{sessions.Count} oturum, toplam {SizeText(total)}";
        }

        static string SizeText(long b) => b < 1024 * 1024 ? (b / 1024.0).ToString("0") + " KB" : b < 1024L * 1024 * 1024 ? (b / 1024.0 / 1024).ToString("0.0") + " MB" : (b / 1024.0 / 1024 / 1024).ToString("0.00") + " GB";

        /// <summary>Oturumu "Kayıtlar" sekmesinde açar.</summary>
        public void OpenSession(string dir)
        {
            try
            {
                SessionStore s;
                // Sürmekte olan canlı oturum: yazan nesnenin kendisini kullan
                if (liveStore != null && dir.Equals(liveStore.Dir, StringComparison.OrdinalIgnoreCase)) s = liveStore;
                else s = SessionStore.Open(dir);
                if (viewerStore != null && viewerStore != liveStore) viewerStore.Dispose();
                viewerStore = s;
                sessionView.SetStore(s);
                sessionTitle.Text = $"{s.Info.Name}   ·   {s.Info.Type}   ·   {s.Count:N0} kayıt" + (string.IsNullOrEmpty(s.Info.Note) ? "" : "   ·   " + s.Info.Note);
                ShowPage(Page.Sessions);
                int idx = sessions.FindIndex(x => x.dir.Equals(dir, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0) { sessionList.SelectedIndices.Clear(); sessionList.SelectedIndices.Add(idx); sessionList.EnsureVisible(idx); }
            }
            catch (Exception ex)
            {
                ctx.Log("Oturum açılamadı: " + ex);
                MessageBox.Show(this, "Oturum açılamadı:\n" + ex.Message, "Kayıtlar", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        void RenameSession()
        {
            var dir = SelectedSessionDirs().FirstOrDefault();
            if (dir == null) return;
            var info = SessionStore.LoadInfo(dir);
            if (info == null) return;
            string name = InputBox.Show(this, "Yeniden adlandır", "Oturum adı:", info.Name);
            if (string.IsNullOrWhiteSpace(name)) return;
            info.Name = name.Trim();
            if (liveStore != null && dir.Equals(liveStore.Dir, StringComparison.OrdinalIgnoreCase)) { liveStore.Info.Name = info.Name; liveStore.SaveInfo(); }
            else if (viewerStore != null && dir.Equals(viewerStore.Dir, StringComparison.OrdinalIgnoreCase)) { viewerStore.Info.Name = info.Name; viewerStore.SaveInfo(); }
            else File.WriteAllText(Path.Combine(dir, "info.json"), new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(info), System.Text.Encoding.UTF8);
            RefreshSessions();
        }

        void DeleteSessions()
        {
            var dirs = SelectedSessionDirs().ToList();
            if (dirs.Count == 0) return;
            if (monitor != null && monitor.Running && dirs.Any(d => d.Equals(liveStore.Dir, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(this, "Sürmekte olan canlı oturum silinemez. Önce izlemeyi durdurun.", "Sil", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show(this, $"{dirs.Count} oturum ve tüm kayıtları kalıcı olarak silinsin mi? Bu geri alınamaz.", "Sil",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            foreach (var d in dirs)
            {
                if (viewerStore != null && d.Equals(viewerStore.Dir, StringComparison.OrdinalIgnoreCase))
                {
                    sessionView.SetStore(null);
                    if (viewerStore != liveStore) viewerStore.Dispose();
                    viewerStore = null;
                    sessionTitle.Text = "Bir oturum açın (çift tıklayın).";
                }
                if (liveStore != null && d.Equals(liveStore.Dir, StringComparison.OrdinalIgnoreCase))
                {
                    liveView.SetStore(null);
                    liveStore.Dispose();
                    liveStore = null;
                }
                try { Directory.Delete(d, true); }
                catch (Exception ex) { MessageBox.Show(this, "Silinemedi: " + d + "\n" + ex.Message, "Sil"); }
            }
            RefreshSessions();
        }
    }

    /// <summary>Basit metin giriş penceresi.</summary>
    static class InputBox
    {
        public static string Show(IWin32Window owner, string title, string prompt, string value)
        {
            using (var f = new Form
            {
                Text = title,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false,
                MaximizeBox = false,
                ShowInTaskbar = false,
                BackColor = Theme.Panel,
                ForeColor = Theme.Text,
                Font = Theme.Ui(9.5f),
                AutoScaleMode = AutoScaleMode.Dpi,
                AutoScaleDimensions = new System.Drawing.SizeF(96, 96),
                ClientSize = new System.Drawing.Size(520, 130),
            })
            {
                Theme.DarkTitleBar(f);
                var l = Theme.Label(prompt); l.Location = new System.Drawing.Point(16, 14);
                var t = Theme.TextBox(488); t.Location = new System.Drawing.Point(16, 40); t.Text = value;
                var ok = Theme.Button("Tamam", true, 100); ok.Location = new System.Drawing.Point(296, 82); ok.DialogResult = DialogResult.OK;
                var cancel = Theme.Button("Vazgeç", false, 100); cancel.Location = new System.Drawing.Point(404, 82); cancel.DialogResult = DialogResult.Cancel;
                f.Controls.AddRange(new Control[] { l, t, ok, cancel });
                f.AcceptButton = ok;
                f.CancelButton = cancel;
                return f.ShowDialog(owner) == DialogResult.OK ? t.Text : null;
            }
        }
    }
}
