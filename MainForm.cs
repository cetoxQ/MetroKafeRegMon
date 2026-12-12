using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MetroKafe.RegMon
{
    partial class MainForm : Form
    {
        readonly AppCtx ctx;
        readonly TabStrip tabs;
        readonly Panel content;
        readonly Label statusLabel;
        readonly Button updateButton;
        readonly List<Control> pages = new List<Control>();
        static readonly Font TitleFont = Theme.Head(17f), SubFont = Theme.Ui(9f);

        /// <summary>Ekran görüntüsü modunda açılış denetimi yapılmasın.</summary>
        public static bool SkipStartupUpdateCheck;

        public enum Page { Live, Snapshots, Sessions, Rules, Settings }

        public MainForm(AppCtx ctx)
        {
            this.ctx = ctx;
            Text = "MetroKafe RegMon";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            Font = Theme.Ui(9.5f);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            ClientSize = new Size(1360, 820);
            MinimumSize = new Size(980, 600);
            StartPosition = FormStartPosition.CenterScreen;
            Theme.DarkTitleBar(this);
            SuspendLayout();

            // ---- başlık
            var header = new Panel { Dock = DockStyle.Top, Height = 58, BackColor = Theme.Panel, Padding = new Padding(18, 0, 14, 0) };
            header.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                int x = 16;
                var size = TextRenderer.MeasureText(g, "MetroKafe", TitleFont, Size.Empty, TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, "MetroKafe", TitleFont, new Point(x, 15), Theme.Accent, TextFormatFlags.NoPadding);
                x += size.Width + 2;
                var size2 = TextRenderer.MeasureText(g, "RegMon", TitleFont, Size.Empty, TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, "RegMon", TitleFont, new Point(x, 15), Theme.Text, TextFormatFlags.NoPadding);
                x += size2.Width + 12;
                TextRenderer.DrawText(g, $"v{AppCtx.AppVersion}  ·  Kayıt defteri izleyici", SubFont, new Point(x, 15 + size.Height - SubFont.Height - 2), Theme.TextDim, TextFormatFlags.NoPadding);
                using (var p = new Pen(Theme.Border)) g.DrawLine(p, 0, header.Height - 1, header.Width, header.Height - 1);
            };
            updateButton = Theme.Button("Güncelle", false, 120);
            updateButton.Dock = DockStyle.Right;
            updateButton.Margin = Padding.Empty;
            var updateHolder = new Panel { Dock = DockStyle.Right, Width = 130, Padding = new Padding(0, 13, 0, 13), BackColor = Color.Transparent };
            updateHolder.Controls.Add(updateButton);
            updateButton.Click += (s, e) => CheckUpdate(interactive: true);
            header.Controls.Add(updateHolder);

            // ---- sekmeler
            tabs = new TabStrip { Dock = DockStyle.Top };
            tabs.Add("Canlı İzleme");
            tabs.Add("Görüntü / Fark");
            tabs.Add("Kayıtlar");
            tabs.Add("Yoksay");
            tabs.Add("Ayarlar");
            tabs.SelectedChanged += i => ShowPage((Page)i);

            content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 10, 14, 6), BackColor = Theme.Back };

            // ---- durum çubuğu
            var statusBar = new Panel { Dock = DockStyle.Bottom, Height = 26, BackColor = Theme.Panel, Padding = new Padding(12, 0, 12, 0) };
            statusLabel = new Label { Dock = DockStyle.Fill, ForeColor = Theme.TextDim, TextAlign = ContentAlignment.MiddleLeft, Font = Theme.Ui(9f), UseMnemonic = false, AutoEllipsis = true };
            statusBar.Controls.Add(statusLabel);

            pages.Add(BuildLivePage());
            pages.Add(BuildSnapshotPage());
            pages.Add(BuildSessionsPage());
            pages.Add(BuildRulesPage());
            pages.Add(BuildSettingsPage());
            foreach (var p in pages) { p.Dock = DockStyle.Fill; p.Visible = false; content.Controls.Add(p); }

            Controls.Add(content);
            Controls.Add(statusBar);
            Controls.Add(tabs);
            Controls.Add(header);
            ResumeLayout();

            ShowPage(Page.Live);
            SetStatus("Hazır. Veri klasörü: " + ctx.DataDir);

            Shown += (s, e) =>
            {
                if (ctx.Config.CheckUpdatesOnStart && !SkipStartupUpdateCheck) CheckUpdate(interactive: false);
            };
            FormClosing += OnClosingForm;
        }

        public void ShowPage(Page p)
        {
            for (int i = 0; i < pages.Count; i++) pages[i].Visible = i == (int)p;
            tabs.Selected = (int)p;
            if (p == Page.Sessions) RefreshSessions();
            if (p == Page.Snapshots) RefreshSnapshots();
        }

        public void SetStatus(string text)
        {
            if (InvokeRequired) { BeginInvoke((Action)(() => SetStatus(text))); return; }
            statusLabel.Text = text;
        }

        void OnClosingForm(object sender, FormClosingEventArgs e)
        {
            if (monitor != null && monitor.Running)
            {
                if (MessageBox.Show(this, "Canlı izleme sürüyor. Durdurup çıkılsın mı?", "MetroKafeRegMon", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
                StopLive();
            }
            snapshotCts?.Cancel();
            if (viewerStore != liveStore) viewerStore?.Dispose();
            liveStore?.Dispose();
        }

        // ------------------------------------------------------------ güncelleme

        bool updating;

        void CheckUpdate(bool interactive)
        {
            if (updating) return;
            updating = true;
            updateButton.Enabled = false;
            updateButton.Text = "Denetleniyor…";
            var up = new Updater(ctx);
            Task.Run(() => up.GetLatest()).ContinueWith(t =>
            {
                updating = false;
                updateButton.Enabled = true;
                updateButton.Text = "Güncelle";
                if (t.IsFaulted)
                {
                    var ex = t.Exception.InnerException ?? t.Exception;
                    ctx.Log("Güncelleme denetimi: " + ex.Message);
                    if (interactive) MessageBox.Show(this, "Güncelleme denetlenemedi:\n" + ex.Message, "Güncelle", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    else SetStatus("Güncelleme denetlenemedi: " + ex.Message);
                    return;
                }
                var rel = t.Result;
                if (!rel.IsNewer)
                {
                    SetStatus($"Güncel sürümü kullanıyorsunuz (v{AppCtx.AppVersion}).");
                    if (interactive) MessageBox.Show(this, $"Güncel sürümü kullanıyorsunuz (v{AppCtx.AppVersion}).", "Güncelle", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                updateButton.Text = $"v{rel.Version} hazır";
                updateButton.BackColor = Theme.AccentDark;
                string notes = (rel.Notes ?? "").Trim();
                if (notes.Length > 1200) notes = notes.Substring(0, 1200) + "…";
                if (MessageBox.Show(this, $"Yeni sürüm: v{rel.Version} (şu an v{AppCtx.AppVersion})\n\n{notes}\n\nŞimdi indirilip kurulsun mu? Program yeniden başlar.",
                        "Güncelleme var", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return;
                Install(up, rel);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void Install(Updater up, Updater.Release rel)
        {
            if (monitor != null && monitor.Running) StopLive();
            updateButton.Enabled = false;
            Task.Run(() => up.DownloadAndInstall(rel, pct => BeginInvoke((Action)(() => updateButton.Text = $"İndiriliyor %{pct}"))))
                .ContinueWith(t =>
                {
                    if (t.IsFaulted)
                    {
                        var ex = t.Exception.InnerException ?? t.Exception;
                        if (ex is AggregateException ae && ae.InnerException != null) ex = ae.InnerException;
                        updateButton.Enabled = true;
                        updateButton.Text = "Güncelle";
                        MessageBox.Show(this, "Güncelleme kurulamadı:\n" + ex.Message, "Güncelle", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }
                    Updater.Restart(t.Result);
                }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }

    /// <summary>Düz, altı çizgili sekme çubuğu.</summary>
    class TabStrip : Control
    {
        readonly List<string> items = new List<string>();
        int selected, hover = -1;
        public event Action<int> SelectedChanged;

        public TabStrip()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = 42;
            BackColor = Theme.Panel;
            Font = Theme.Ui(10f, FontStyle.Bold);
            Cursor = Cursors.Hand;
        }

        public void Add(string text) { items.Add(text); Invalidate(); }

        public int Selected
        {
            get => selected;
            set { if (selected == value) return; selected = value; Invalidate(); }
        }

        Rectangle ItemRect(int i)
        {
            int x = 14;
            for (int j = 0; j < i; j++) x += TextRenderer.MeasureText(items[j], Font).Width + 30;
            return new Rectangle(x, 0, TextRenderer.MeasureText(items[i], Font).Width + 30, Height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var p = new Pen(Theme.Border)) g.DrawLine(p, 0, Height - 1, Width, Height - 1);
            for (int i = 0; i < items.Count; i++)
            {
                var r = ItemRect(i);
                var color = i == selected ? Theme.Accent : i == hover ? Theme.Text : Theme.TextDim;
                TextRenderer.DrawText(g, items[i], Font, r, color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                if (i == selected) using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, r.X + 10, Height - 3, r.Width - 20, 3);
            }
        }

        int Hit(Point p)
        {
            for (int i = 0; i < items.Count; i++) if (ItemRect(i).Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e) { int h = Hit(e.Location); if (h != hover) { hover = h; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            int h = Hit(e.Location);
            if (h >= 0 && h != selected) { selected = h; Invalidate(); SelectedChanged?.Invoke(h); }
            base.OnMouseDown(e);
        }
    }
}
