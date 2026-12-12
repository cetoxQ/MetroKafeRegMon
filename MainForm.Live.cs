using System;
using System.Drawing;
using System.Windows.Forms;

namespace MetroKafe.RegMon
{
    partial class MainForm
    {
        LiveMonitor monitor;
        SessionStore liveStore;
        RecordView liveView;
        Button liveStart;
        TextBox liveProcs;
        ToggleSwitch liveChildren, liveSame;
        Label liveStats;
        Timer liveTimer;
        DateTime liveStarted;

        Control BuildLivePage()
        {
            var page = new Panel { BackColor = Theme.Back };

            var row1 = Theme.Row(42);
            liveStart = Theme.Button("▶  İzlemeyi başlat", true, 170);
            liveStart.Click += (s, e) => { if (monitor != null && monitor.Running) StopLive(); else StartLive(); };
            liveProcs = Theme.TextBox(330);
            liveProcs.Margin = new Padding(0, 4, 8, 0);
            liveProcs.Text = ctx.Config.Live.Processes;
            liveProcs.TextChanged += (s, e) => { ctx.Config.Live.Processes = liveProcs.Text; ctx.SaveConfig(); };
            new ToolTip().SetToolTip(liveProcs,
                "Boş bırakırsanız tüm süreçler izlenir (önerilen).\n" +
                "Örnek: GTA5.exe, PlayGTAV.exe, *Setup*.exe\n\n" +
                "Dikkat: servis ve sürücü kayıtlarını oyunun kendisi değil services.exe yazar.\n" +
                "Süreç filtresi kullanıyorsanız services.exe'yi de ekleyin.");
            liveChildren = new ToggleSwitch("Alt süreçler dahil") { Checked = ctx.Config.Live.IncludeChildren };
            liveChildren.CheckedChanged += (s, e) => { ctx.Config.Live.IncludeChildren = liveChildren.Checked; ctx.SaveConfig(); };
            liveSame = new ToggleSwitch("Aynı değerin tekrar yazılmasını gizle") { Checked = ctx.Config.Live.HideSameValue };
            liveSame.CheckedChanged += (s, e) => { ctx.Config.Live.HideSameValue = liveSame.Checked; ctx.SaveConfig(); };
            row1.Controls.AddRange(new Control[] { liveStart, Theme.RowLabel("Yalnızca bu süreçler:"), liveProcs, liveChildren, liveSame });

            var row2 = Theme.Row(30);
            liveStats = Theme.RowLabel("İzleme kapalı. Başlatınca kayıt defterine yapılan her yazma, silme ve anahtar ekleme anında listelenir ve diske kaydedilir.", Theme.TextDim);
            liveStats.Margin = new Padding(0, 4, 0, 0);
            row2.Controls.Add(liveStats);

            liveView = new RecordView(ctx, live: true);
            liveView.Status += SetStatus;

            page.Controls.Add(liveView);
            page.Controls.Add(row2);
            page.Controls.Add(row1);

            liveTimer = new Timer { Interval = 1000 };
            liveTimer.Tick += (s, e) => UpdateLiveStats();
            return page;
        }

        void StartLive()
        {
            try
            {
                string name = "Canlı izleme " + DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                if (!string.IsNullOrWhiteSpace(ctx.Config.Live.Processes)) name += " (" + ctx.Config.Live.Processes.Trim() + ")";
                liveView.SetStore(null);
                if (viewerStore != null && viewerStore == liveStore) { sessionView.SetStore(null); viewerStore = null; sessionTitle.Text = ""; }
                liveStore?.Dispose();
                liveStore = SessionStore.Create(ctx.SessionsDir, SessionInfo.Live, name);
                var opts = new LiveOptions
                {
                    Processes = ctx.Config.Live.Processes,
                    IncludeChildren = ctx.Config.Live.IncludeChildren,
                    HideSameValue = ctx.Config.Live.HideSameValue,
                };
                monitor = new LiveMonitor(ctx.Rules, opts, liveStore);
                monitor.Failed += ex => BeginInvoke((Action)(() =>
                {
                    ctx.Log("Canlı izleme durdu: " + ex);
                    StopLive();
                    MessageBox.Show(this, "Canlı izleme beklenmedik şekilde durdu:\n" + ex.Message, "MetroKafeRegMon", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }));
                Cursor = Cursors.WaitCursor;
                monitor.Start();
                liveStarted = DateTime.Now;
                liveView.SetStore(liveStore);
                liveStart.Text = "■  Durdur";
                liveStart.BackColor = Theme.Bad;
                liveStart.FlatAppearance.BorderColor = Theme.Bad;
                liveProcs.Enabled = liveChildren.Enabled = liveSame.Enabled = false;
                liveTimer.Start();
                ctx.Log("Canlı izleme başladı: " + liveStore.Dir);
                SetStatus("Canlı izleme başladı. Kayıtlar: " + liveStore.Dir);
            }
            catch (Exception ex)
            {
                ctx.Log("Canlı izleme başlatılamadı: " + ex);
                monitor = null;
                liveStore?.Dispose();
                liveStore = null;
                MessageBox.Show(this, "Canlı izleme başlatılamadı:\n" + ex.Message +
                    "\n\nProgram yönetici olarak çalışmalı. Process Monitor gibi başka bir izleme aracı 8'den fazla çekirdek oturumu açmışsa kapatıp yeniden deneyin.",
                    "MetroKafeRegMon", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { Cursor = Cursors.Default; }
        }

        void StopLive()
        {
            liveTimer.Stop();
            try { monitor?.Stop(); } catch (Exception ex) { ctx.Log("Durdurma: " + ex.Message); }
            UpdateLiveStats();
            monitor = null;
            liveStart.Text = "▶  İzlemeyi başlat";
            liveStart.BackColor = Theme.Accent;
            liveStart.FlatAppearance.BorderColor = Theme.Accent;
            liveProcs.Enabled = liveChildren.Enabled = liveSame.Enabled = true;
            if (liveStore != null)
            {
                SetStatus($"İzleme durdu. {liveStore.Count:N0} kayıt \"Kayıtlar\" sekmesinde: {liveStore.Info.Name}");
                ctx.Log($"Canlı izleme durdu: {liveStore.Count} kayıt");
            }
            // Mağaza açık kalır: liste görüntülenmeye devam eder (yeni izleme başlatılınca kapanır)
        }

        /// <summary>Ekran görüntüsü için: canlı sekmesinde örnek oturumu göster.</summary>
        public void PreviewLive(string dir)
        {
            liveView.SetStore(SessionStore.Open(dir));
            liveStart.Text = "■  Durdur";
            liveStart.BackColor = Theme.Bad;
            liveStart.FlatAppearance.BorderColor = Theme.Bad;
            liveStats.Text = "● İzleniyor  00:02:41   ·   kaydedilen 25   ·   yoksayılan 1.842   ·   aynı değer 311   ·   bilinen anahtar 6.204   ·   olay 412.977";
            liveStats.ForeColor = Theme.Ok;
        }

        void UpdateLiveStats()
        {
            if (monitor == null) return;
            var st = monitor.GetStats();
            var dur = DateTime.Now - liveStarted;
            string text = $"{(monitor.Running ? "● İzleniyor" : "Durdu")}  {dur:hh\\:mm\\:ss}   ·   kaydedilen {st.Recorded:N0}   ·   yoksayılan {st.Ignored:N0}" +
                          (st.Filtered > 0 ? $"   ·   süreç filtresi dışı {st.Filtered:N0}" : "") +
                          (st.SameValue > 0 ? $"   ·   aynı değer {st.SameValue:N0}" : "") +
                          $"   ·   bilinen anahtar {st.KnownKeys:N0}   ·   olay {st.Received:N0}" +
                          (st.Pending > 0 ? $"   ·   çözülmeyi bekleyen {st.Pending:N0}" : "") +
                          (st.Unresolved > 0 ? $"   ·   çözülemeyen {st.Unresolved:N0}" : "") +
                          (st.Lost > 0 ? $"   ·   KAYBOLAN OLAY {st.Lost:N0}" : "");
            liveStats.Text = text;
            liveStats.ForeColor = st.Lost > 0 ? Theme.Warn : monitor.Running ? Theme.Ok : Theme.TextDim;
        }
    }
}
