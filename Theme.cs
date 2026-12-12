using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MetroKafe.RegMon
{
    /// <summary>MetroKafe koyu tema (Generals launcher ile aynı renkler).</summary>
    static class Theme
    {
        public static readonly Color Back = Color.FromArgb(16, 19, 24);
        public static readonly Color Panel = Color.FromArgb(24, 28, 35);
        public static readonly Color PanelLight = Color.FromArgb(34, 39, 48);
        public static readonly Color Border = Color.FromArgb(58, 64, 76);
        public static readonly Color Text = Color.FromArgb(226, 230, 236);
        public static readonly Color TextDim = Color.FromArgb(140, 148, 160);
        public static readonly Color Accent = Color.FromArgb(244, 156, 42);
        public static readonly Color AccentDark = Color.FromArgb(150, 88, 18);
        public static readonly Color Ok = Color.FromArgb(110, 210, 80);
        public static readonly Color Bad = Color.FromArgb(240, 80, 60);
        public static readonly Color Warn = Color.FromArgb(236, 200, 70);
        public static readonly Color Info = Color.FromArgb(100, 170, 240);
        public static readonly Color RowAlt = Color.FromArgb(20, 23, 29);
        public static readonly Color Selection = Color.FromArgb(70, 50, 24);

        public static Font Ui(float size, FontStyle style = FontStyle.Regular) => new Font("Segoe UI", size, style);
        public static Font Head(float size) => new Font("Bahnschrift SemiBold", size);
        public static Font Mono(float size) => new Font("Consolas", size);

        public static Color KindColor(ChangeKind k)
        {
            switch (k)
            {
                case ChangeKind.KeyCreated: case ChangeKind.ValueAdded: return Ok;
                case ChangeKind.KeyDeleted: case ChangeKind.ValueDeleted: return Bad;
                case ChangeKind.ValueChanged: return Warn;
                default: return Info;
            }
        }

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Max(1, radius * 2);
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static Label Label(string text, float size = 9.5f, Color? color = null, FontStyle style = FontStyle.Regular) =>
            new Label { Text = text, AutoSize = true, UseMnemonic = false, ForeColor = color ?? Text, BackColor = Color.Transparent, Font = Ui(size, style) };

        public static ComboBox Combo(int width)
        {
            var cb = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                DrawMode = DrawMode.OwnerDrawFixed,
                BackColor = PanelLight,
                ForeColor = Text,
                Font = Ui(9.75f),
                Width = width
            };
            cb.ItemHeight = (int)(cb.Font.Height * 1.4f);
            cb.DrawItem += (s, e) =>
            {
                bool selected = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
                using (var b = new SolidBrush(selected ? AccentDark : PanelLight)) e.Graphics.FillRectangle(b, e.Bounds);
                if (e.Index >= 0)
                    TextRenderer.DrawText(e.Graphics, cb.Items[e.Index].ToString(), cb.Font,
                        Rectangle.Inflate(e.Bounds, -6, 0), selected ? Color.White : Text,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
            return cb;
        }

        public static TextBox TextBox(int width = 200, bool multiline = false)
        {
            return new TextBox
            {
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = PanelLight,
                ForeColor = Text,
                Font = Ui(9.75f),
                Width = width,
                Multiline = multiline,
            };
        }

        public static Button Button(string text, bool primary = false, int width = 130)
        {
            var b = new Button
            {
                Text = text,
                FlatStyle = FlatStyle.Flat,
                BackColor = primary ? Accent : PanelLight,
                ForeColor = primary ? Color.FromArgb(20, 14, 6) : Text,
                Font = Ui(9.5f, primary ? FontStyle.Bold : FontStyle.Regular),
                Cursor = Cursors.Hand,
                Height = 32,
                Width = width,
                UseVisualStyleBackColor = false,
                UseMnemonic = false,
                Margin = new Padding(0, 0, 8, 0),
            };
            b.FlatAppearance.BorderColor = primary ? Accent : Border;
            b.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(255, 180, 70) : Color.FromArgb(48, 54, 66);
            b.FlatAppearance.MouseDownBackColor = primary ? AccentDark : Color.FromArgb(28, 32, 40);
            if (primary)
                b.EnabledChanged += (s, e) =>
                {
                    b.BackColor = b.Enabled ? Accent : PanelLight;
                    b.ForeColor = b.Enabled ? Color.FromArgb(20, 14, 6) : TextDim;
                    b.FlatAppearance.BorderColor = b.Enabled ? Accent : Border;
                };
            return b;
        }

        /// <summary>Soldan sağa akan araç çubuğu satırı.</summary>
        public static FlowLayoutPanel Row(int height = 40)
        {
            return new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = height,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                BackColor = Color.Transparent,
                Padding = new Padding(0, 4, 0, 4),
            };
        }

        /// <summary>Satır içinde dikey ortalanmış etiket.</summary>
        public static Label RowLabel(string text, Color? color = null)
        {
            var l = Label(text, 9.5f, color);
            l.Margin = new Padding(0, 7, 8, 0);
            return l;
        }

        public static ContextMenuStrip Menu()
        {
            return new ContextMenuStrip { Renderer = new DarkMenuRenderer(), BackColor = Panel, ForeColor = Text, Font = Ui(9.5f), ShowImageMargin = false, ShowCheckMargin = false };
        }

        /// <summary>Koyu kaydırma çubukları (Win10 1809+).</summary>
        public static T DarkScroll<T>(T c) where T : Control
        {
            c.HandleCreated += (s, e) => SetWindowTheme(c.Handle, "DarkMode_Explorer", null);
            return c;
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

        /// <summary>Windows 10 1809+ koyu başlık çubuğu.</summary>
        public static void DarkTitleBar(Form f)
        {
            f.HandleCreated += (s, e) =>
            {
                int on = 1;
                if (DwmSetWindowAttribute(f.Handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(f.Handle, 19, ref on, 4);
            };
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        class DarkMenuRenderer : ToolStripProfessionalRenderer
        {
            public DarkMenuRenderer() : base(new DarkColors()) { }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled ? Text : TextDim;
                base.OnRenderItemText(e);
            }
            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                var r = e.ImageRectangle;
                using (var b = new SolidBrush(Accent)) e.Graphics.FillRectangle(b, r.X + r.Width / 4, r.Y + r.Height / 4, r.Width / 2, r.Height / 2);
            }
        }

        class DarkColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground => Panel;
            public override Color MenuBorder => Border;
            public override Color MenuItemBorder => AccentDark;
            public override Color MenuItemSelected => Color.FromArgb(60, 44, 22);
            public override Color ImageMarginGradientBegin => Panel;
            public override Color ImageMarginGradientMiddle => Panel;
            public override Color ImageMarginGradientEnd => Panel;
            public override Color SeparatorDark => Border;
            public override Color SeparatorLight => Border;
            public override Color CheckBackground => Panel;
            public override Color CheckSelectedBackground => Panel;
            public override Color CheckPressedBackground => Panel;
        }
    }

    /// <summary>Açık/kapalı anahtar + etiket (CheckBox yerine).</summary>
    class ToggleSwitch : Control
    {
        bool isChecked;
        bool hover;
        public event EventHandler CheckedChanged;

        [DefaultValue(false)]
        public bool Checked
        {
            get => isChecked;
            set { if (isChecked == value) return; isChecked = value; Invalidate(); CheckedChanged?.Invoke(this, EventArgs.Empty); }
        }

        public ToggleSwitch(string text, int width = 0)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            Text = text;
            BackColor = Color.Transparent;
            ForeColor = Theme.Text;
            Font = Theme.Ui(9.5f);
            Height = 30;
            Width = width > 0 ? width : TextRenderer.MeasureText(text, Font).Width + 52;
            Cursor = Cursors.Hand;
            TabStop = true;
            Margin = new Padding(0, 1, 14, 0);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float h = Math.Min(Height - 10, Font.Height * 1.0f), w = h * 1.9f, y = (Height - h) / 2f;
            var track = new RectangleF(1, y, w, h);
            using (var p = Theme.RoundRect(track, h / 2))
            {
                using (var b = new SolidBrush(isChecked ? Theme.Accent : Theme.PanelLight)) g.FillPath(b, p);
                using (var pen = new Pen(isChecked ? Theme.Accent : (hover || Focused ? Theme.TextDim : Theme.Border), 1.2f)) g.DrawPath(pen, p);
            }
            float k = h - 6;
            float kx = isChecked ? track.Right - k - 3 : track.X + 3;
            using (var b = new SolidBrush(isChecked ? Color.FromArgb(25, 18, 8) : Theme.TextDim)) g.FillEllipse(b, kx, y + 3, k, k);

            var textRect = new Rectangle((int)(w + 9), 0, Width - (int)w - 9, Height);
            TextRenderer.DrawText(g, Text, Font, textRect, Enabled ? ForeColor : Theme.TextDim,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected override void OnClick(EventArgs e) { Focus(); Checked = !Checked; base.OnClick(e); }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space) Checked = !Checked;
            base.OnKeyDown(e);
        }
    }

    /// <summary>Koyu, titremesiz, başlığı ve satırları elle çizilen ListView.</summary>
    class DarkListView : ListView
    {
        /// <summary>Satır metin rengi (sütun bazında); null = varsayılan.</summary>
        public Func<int, int, Color?> CellColor;
        static readonly Font HeaderFont = Theme.Ui(9f, FontStyle.Bold);

        public DarkListView()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            View = View.Details;
            FullRowSelect = true;
            HideSelection = false;
            OwnerDraw = true;
            BorderStyle = BorderStyle.None;
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            Font = Theme.Ui(9f);
            HeaderStyle = ColumnHeaderStyle.Nonclickable;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SetWindowTheme(Handle, "DarkMode_Explorer", null); // koyu kaydırma çubukları (Win10 1809+)
        }

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            using (var b = new SolidBrush(Theme.Panel)) e.Graphics.FillRectangle(b, e.Bounds);
            using (var p = new Pen(Theme.Border)) e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            using (var p = new Pen(Theme.Border)) e.Graphics.DrawLine(p, e.Bounds.Right - 1, e.Bounds.Top + 4, e.Bounds.Right - 1, e.Bounds.Bottom - 5);
            TextRenderer.DrawText(e.Graphics, e.Header.Text, HeaderFont, Rectangle.Inflate(e.Bounds, -6, 0), Theme.TextDim,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected override void OnDrawItem(DrawListViewItemEventArgs e) { }

        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            bool sel = e.Item.Selected;
            var back = sel ? Theme.Selection : (e.ItemIndex % 2 == 1 ? Theme.RowAlt : Theme.Back);
            using (var b = new SolidBrush(back)) e.Graphics.FillRectangle(b, e.Bounds);
            var color = CellColor?.Invoke(e.ItemIndex, e.ColumnIndex) ?? (e.Item.ForeColor.IsEmpty ? Theme.Text : e.Item.ForeColor);
            string text = e.SubItem?.Text ?? "";
            if (e.ColumnIndex == 0 && CheckBoxes)
            {
                var box = new Rectangle(e.Bounds.X + 6, e.Bounds.Y + (e.Bounds.Height - 12) / 2, 12, 12);
                using (var p = new Pen(Theme.TextDim)) e.Graphics.DrawRectangle(p, box);
                if (e.Item.Checked) using (var b = new SolidBrush(Theme.Accent)) e.Graphics.FillRectangle(b, Rectangle.Inflate(box, -2, -2));
                var r = e.Bounds; r.X += 24; r.Width -= 24;
                TextRenderer.DrawText(e.Graphics, text, Font, r, color, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                return;
            }
            TextRenderer.DrawText(e.Graphics, text, Font, Rectangle.Inflate(e.Bounds, -5, 0), color,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            // Sahibi çizilen onay kutusu: ilk sütunun sol 24 pikseline tıklayınca değiştir
            if (CheckBoxes && e.X < 24)
            {
                var hit = HitTest(e.Location);
                if (hit.Item != null) hit.Item.Checked = !hit.Item.Checked;
            }
            base.OnMouseClick(e);
        }

        /// <summary>Son sütunu kalan genişliğe yayar (başlığın sağında açık renkli boşluk kalmasın).</summary>
        public void FillLastColumn()
        {
            if (Columns.Count == 0) return;
            int used = 0;
            for (int i = 0; i < Columns.Count - 1; i++) used += Columns[i].Width;
            int w = ClientSize.Width - used;
            if (w > 60) Columns[Columns.Count - 1].Width = w;
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); FillLastColumn(); }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);
    }
}
