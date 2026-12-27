using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ModemHotspot
{
    // ---------------- theme ----------------
    // Drop-down lists are drawn entirely by the app: Windows draws a flat combo box (and its arrow
    // button, on every mouse-over) in light system colours first, which flashes white in the dark theme.
    class ComboArrow : NativeWindow
    {
        readonly ComboBox box;

        [StructLayout(LayoutKind.Sequential)]
        struct PAINTSTRUCT
        {
            public IntPtr hdc; public int fErase; public int left, top, right, bottom; public int fRestore, fIncUpdate;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] reserved;
        }
        [DllImport("user32.dll")] static extern IntPtr BeginPaint(IntPtr hwnd, out PAINTSTRUCT ps);
        [DllImport("user32.dll")] static extern bool EndPaint(IntPtr hwnd, ref PAINTSTRUCT ps);

        ComboArrow(ComboBox box)
        {
            this.box = box;
            AssignHandle(box.Handle);
            box.HandleDestroyed += delegate { ReleaseHandle(); };
            box.DropDownClosed += delegate { box.Invalidate(); };
            box.GotFocus += delegate { box.Invalidate(); };
            box.LostFocus += delegate { box.Invalidate(); };
        }

        public static void Attach(ComboBox box)
        {
            if ("arrow".Equals(box.AccessibleDefaultActionDescription)) return;   // once per box
            box.AccessibleDefaultActionDescription = "arrow";
            if (box.IsHandleCreated) new ComboArrow(box);
            else box.HandleCreated += delegate { new ComboArrow(box); };
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x000F)   // WM_PAINT: all of it here, nothing from Windows
            {
                PAINTSTRUCT ps;
                IntPtr hdc = BeginPaint(m.HWnd, out ps);
                try { using (Graphics g = Graphics.FromHdc(hdc)) Draw(g); } catch { }
                EndPaint(m.HWnd, ref ps);
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == 0x0014) { m.Result = (IntPtr)1; return; }   // WM_ERASEBKGND: painted above
            base.WndProc(ref m);
        }

        void Draw(Graphics g)
        {
            int w = box.Width, h = box.Height;
            bool on = box.Enabled;
            using (SolidBrush b = new SolidBrush(on ? Pal.Input : Pal.Card)) g.FillRectangle(b, 0, 0, w, h);
            using (Pen p = new Pen(box.Focused || box.DroppedDown ? Pal.Accent : Pal.Border)) g.DrawRectangle(p, 0, 0, w - 1, h - 1);
            int bw = SystemInformation.VerticalScrollBarWidth + 2;
            Rectangle tr = new Rectangle(Ui.S(6), 0, w - bw - Ui.S(8), h);
            TextRenderer.DrawText(g, box.Text, box.Font, tr, on ? Pal.Text : Pal.Sub,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = w - bw / 2f - 1, cy = h / 2f, a = Ui.S(4);
            using (Pen p = new Pen(on ? Pal.Sub : Pal.Border, Ui.S(2) * 0.8f))
            {
                p.StartCap = p.EndCap = LineCap.Round;
                g.DrawLines(p, new PointF[] { new PointF(cx - a, cy - a / 2), new PointF(cx, cy + a / 2), new PointF(cx + a, cy - a / 2) });
            }
        }
    }

    static class Pal
    {
        public static bool Dark;
        public static Color Bg, Card, Input, Border, Text, Sub, Accent, Head, HeadText, HeadSub, Ok, Err, Hover, Chip, ChipText, Select, ListSelect, Grid;

        static Pal() { Set(false); }

        public static void Set(bool dark)
        {
            Dark = dark;
            if (dark)
            {
                Bg = Color.FromArgb(22, 24, 29);
                Card = Color.FromArgb(32, 35, 42);
                Input = Color.FromArgb(40, 44, 53);
                Border = Color.FromArgb(52, 56, 66);
                Text = Color.FromArgb(235, 237, 242);
                Sub = Color.FromArgb(150, 156, 170);
                Accent = Color.FromArgb(96, 150, 250);
                Head = Color.FromArgb(30, 64, 175);
                Ok = Color.FromArgb(70, 200, 130);
                Err = Color.FromArgb(240, 110, 110);
                Hover = Color.FromArgb(42, 46, 56);
                Chip = Color.FromArgb(35, 55, 100);
                ChipText = Color.FromArgb(160, 195, 255);
                Select = Color.FromArgb(52, 60, 80);
                ListSelect = Color.FromArgb(44, 78, 145);
                Grid = Color.FromArgb(72, 78, 92);
            }
            else
            {
                Bg = Color.FromArgb(240, 243, 248);
                Card = Color.White;
                Input = Color.FromArgb(246, 248, 251);
                Border = Color.FromArgb(226, 230, 237);
                Text = Color.FromArgb(28, 31, 38);
                Sub = Color.FromArgb(104, 110, 124);
                Accent = Color.FromArgb(37, 99, 235);
                Head = Color.FromArgb(37, 99, 235);
                Ok = Color.FromArgb(22, 150, 80);
                Err = Color.FromArgb(205, 50, 50);
                Hover = Color.FromArgb(241, 244, 249);
                Chip = Color.FromArgb(225, 234, 253);
                ChipText = Color.FromArgb(29, 78, 186);
                Select = Color.FromArgb(214, 226, 248);
                ListSelect = Color.FromArgb(184, 208, 250);
                Grid = Color.FromArgb(212, 217, 226);
            }
            HeadText = Color.White;
            HeadSub = Color.FromArgb(220, 232, 255);
        }

        public static bool SystemDark()
        {
            try
            {
                object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
                return v is int && (int)v == 0;
            }
            catch { return false; }
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        public static void DarkTitleBar(IntPtr handle, bool dark)
        {
            try
            {
                int v = dark ? 1 : 0;
                DwmSetWindowAttribute(handle, 20, ref v, 4);
                DwmSetWindowAttribute(handle, 19, ref v, 4);
            }
            catch { }
        }

        public static void Cloak(IntPtr handle, bool on)
        {
            try { int v = on ? 1 : 0; DwmSetWindowAttribute(handle, 13, ref v, 4); } catch { }   // DWMWA_CLOAK
        }

        // Windows 11: small rounded corners for menus (DWMWCP_ROUNDSMALL; ignored on Windows 10).
        public static void RoundMenu(IntPtr handle)
        {
            try { int v = 3; DwmSetWindowAttribute(handle, 33, ref v, 4); } catch { }
        }

        // Windows 11: rounded window corners (ignored on Windows 10).
        public static void RoundCorners(IntPtr handle)
        {
            try { int v = 2; DwmSetWindowAttribute(handle, 33, ref v, 4); } catch { }
        }
    }

    static class Glyph
    {
        public const string FontName = "Segoe MDL2 Assets";
        public const string Gear = "\uE713", Min = "\uE921", Close = "\uE8BB", Power = "\uE7E8", Eye = "\uE7B3",
            Phone = "\uE8EA", Laptop = "\uE7F8", Chevron = "\uE70D", Wifi = "\uE701", Edit = "\uE70F";
    }

    static class Ui
    {
        public static float K = 1f;   // DPI scale
        public static int S(float v) { return (int)Math.Round(v * K); }

        public static string Speed(double bps)
        {
            if (bps < 1000) return "0 Kbps";
            if (bps < 1000000) return (bps / 1000).ToString("0") + " Kbps";
            return (bps / 1000000).ToString(bps < 10000000 ? "0.0" : "0") + " Mbps";
        }

        public static string Limit(int kbps)
        {
            if (kbps <= 0) return "No limit";
            if (kbps < 1000) return kbps + " Kbps";
            double m = kbps / 1000.0;
            return m.ToString(m == Math.Floor(m) ? "0" : "0.#") + " Mbps";
        }

        public static string Bytes(long b)
        {
            if (b < 1024 * 1024) return (b / 1024) + " KB";
            if (b < 1024L * 1024 * 1024) return (b / 1024.0 / 1024).ToString("0.#") + " MB";
            return (b / 1024.0 / 1024 / 1024).ToString("0.00") + " GB";
        }

        public static readonly int[] LimitPresets = { 256, 512, 1000, 2000, 3000, 5000, 10000, 20000 };

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = rad * 2;
            if (d > r.Height) d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // A tick mark inside a square.
        public static void Tick(Graphics g, RectangleF r, Color c)
        {
            float w = r.Width;
            using (Pen p = new Pen(c, Math.Max(1.6f, w * 0.13f)))
            {
                p.StartCap = p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
                g.DrawLines(p, new PointF[] {
                    new PointF(r.X + w * 0.24f, r.Y + w * 0.52f),
                    new PointF(r.X + w * 0.42f, r.Y + w * 0.70f),
                    new PointF(r.X + w * 0.76f, r.Y + w * 0.32f) });
            }
        }

        public static void GlyphText(Graphics g, string glyph, float pt, Color c, Rectangle r)
        {
            using (Font f = new Font(Glyph.FontName, pt))
                TextRenderer.DrawText(g, glyph, f, r, c, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        public static void ThemeMenu(ToolStrip m)
        {
            Round(m);
            m.Renderer = new MenuRenderer();
            m.BackColor = Pal.Card;
            m.ForeColor = Pal.Text;
            foreach (ToolStripItem it in m.Items) ThemeItem(it);
        }

        // Windows 11: small round corners on menus, like the other apps (ignored on Windows 10)
        static void Round(ToolStrip m)
        {
            if (!(m is ToolStripDropDown)) return;
            if (m.IsHandleCreated) Pal.RoundMenu(m.Handle);
            else m.HandleCreated += delegate { Pal.RoundMenu(m.Handle); };
        }

        static void ThemeItem(ToolStripItem it)
        {
            it.ForeColor = it.Enabled ? Pal.Text : Pal.Sub;
            it.BackColor = Pal.Card;
            ToolStripMenuItem mi = it as ToolStripMenuItem;
            if (mi != null && mi.HasDropDownItems)
            {
                Round(mi.DropDown);
                mi.DropDown.Renderer = new MenuRenderer();
                mi.DropDown.BackColor = Pal.Card;
                foreach (ToolStripItem c in mi.DropDownItems) ThemeItem(c);
            }
        }
    }

    class MenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Pal.Card; } }
        public override Color ImageMarginGradientBegin { get { return Pal.Card; } }
        public override Color ImageMarginGradientMiddle { get { return Pal.Card; } }
        public override Color ImageMarginGradientEnd { get { return Pal.Card; } }
        public override Color MenuItemSelected { get { return Pal.Select; } }
        public override Color MenuItemSelectedGradientBegin { get { return Pal.Select; } }
        public override Color MenuItemSelectedGradientEnd { get { return Pal.Select; } }
        public override Color MenuItemBorder { get { return Pal.Select; } }
        public override Color MenuBorder { get { return Pal.Border; } }
        public override Color SeparatorDark { get { return Pal.Border; } }
        public override Color SeparatorLight { get { return Pal.Border; } }
        public override Color CheckBackground { get { return Pal.Chip; } }
        public override Color CheckSelectedBackground { get { return Pal.Chip; } }
        public override Color CheckPressedBackground { get { return Pal.Chip; } }
    }

    // Menus in the app's colours, with a tick and arrows that can be seen in the dark theme
    // (the standard renderer draws them black).
    class MenuRenderer : ToolStripProfessionalRenderer
    {
        public MenuRenderer() : base(new MenuColors()) { RoundedEdges = false; }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = e.ImageRectangle;
            int s = Math.Min(r.Width, r.Height);
            RectangleF box = new RectangleF(r.X + (r.Width - s) / 2f, r.Y + (r.Height - s) / 2f, s, s);
            using (SolidBrush b = new SolidBrush(Pal.Accent)) using (GraphicsPath gp = Ui.Round(box, Ui.S(4))) g.FillPath(b, gp);
            Ui.Tick(g, box, Color.White);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item != null && !e.Item.Enabled ? Pal.Border : Pal.Sub;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Pal.Text : Pal.Sub;
            base.OnRenderItemText(e);
        }
    }

    // Check box drawn by the app: an accent box with a white tick when on, a clear outline when off,
    // and plainly dimmed when it cannot be used.
    class FlatCheck : CheckBox
    {
        bool hover;

        public FlatCheck()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Cursor = Cursors.Hand;
        }

        public static Color DisabledText { get { return Pal.Dark ? Color.FromArgb(92, 97, 110) : Color.FromArgb(170, 175, 186); } }

        public override Size GetPreferredSize(Size proposed)
        {
            Size t = TextRenderer.MeasureText(Text, Font);
            return new Size(t.Width + Ui.S(26), Math.Max(Ui.S(22), t.Height + Ui.S(4)));
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Pal.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int s = Ui.S(16);
            RectangleF box = new RectangleF(1, (Height - s) / 2f, s, s);
            using (GraphicsPath gp = Ui.Round(box, Ui.S(3.5f)))
            {
                if (Checked)
                {
                    Color c = Enabled ? Pal.Accent : Color.FromArgb(Pal.Dark ? 70 : 110, Pal.Accent);
                    using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, gp);
                    Ui.Tick(g, box, Enabled ? Color.White : Color.FromArgb(Pal.Dark ? 140 : 230, Color.White));
                }
                else
                {
                    using (SolidBrush b = new SolidBrush(Enabled ? Pal.Input : Pal.Bg)) g.FillPath(b, gp);
                    Color bc = !Enabled ? Pal.Border : (hover || Focused ? Pal.Accent : Pal.Sub);
                    using (Pen p = new Pen(bc, Ui.S(1.3f))) g.DrawPath(p, gp);
                }
            }
            Rectangle tr = new Rectangle(s + Ui.S(8), 0, Width - s - Ui.S(8), Height);
            TextRenderer.DrawText(g, Text, Font, tr, Enabled ? Pal.Text : DisabledText,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    // Base for the owner-drawn parts: double buffered, no flicker.
    class Painted : Control
    {
        public Painted()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
    }

    // ---------------- header: title bar, power button, status ----------------
    class Header : Painted
    {
        public string Status = "Hotspot is off", Sub = "";
        public bool Busy;
        public bool Reverse;                 // spin backwards (turning off)
        bool on;
        float pulse;                         // 0..1, the waves around the power button while on
        readonly Timer waves = new Timer();

        public bool On
        {
            get { return on; }
            set { on = value; UpdateWaves(); }
        }

        void UpdateWaves()
        {
            bool run = on && !Busy;
            if (run && !waves.Enabled) waves.Start();
            else if (!run && waves.Enabled) { waves.Stop(); Invalidate(); }
        }
        public event EventHandler PowerClick, GearClick, MinClick, CloseClick;

        Rectangle rPower, rGear, rMin, rClose;
        int hover = -1;
        float spin;
        readonly Timer anim = new Timer();
        readonly Font fTitle = new Font("Segoe UI Semibold", 11f);
        readonly Font fStatus = new Font("Segoe UI Semibold", 15f);
        readonly Font fSub = new Font("Segoe UI", 9.5f);

        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        public Header()
        {
            anim.Interval = 40;
            anim.Tick += delegate { spin = (spin + (Reverse ? 348 : 12)) % 360; Invalidate(rPower); };
            waves.Interval = 40;
            waves.Tick += delegate
            {
                Form f = FindForm();
                if (f == null || !f.Visible || f.WindowState == FormWindowState.Minimized) return;
                pulse = (pulse + 0.016f) % 1f;   // one wave every 2.5 s
                Rectangle r = rPower; r.Inflate(Ui.S(20), Ui.S(20));
                Invalidate(r);
            };
        }

        public void SetBusy(bool b)
        {
            Busy = b;
            hover = -1; Cursor = Cursors.Default;   // the hand of the power button must not stay on while busy
            if (b) anim.Start(); else anim.Stop();
            UpdateWaves();
            Invalidate();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int w = Width, b = Ui.S(34);
            rClose = new Rectangle(w - b - Ui.S(6), Ui.S(6), b, b);
            rMin = new Rectangle(rClose.X - b, rClose.Y, b, b);
            rGear = new Rectangle(rMin.X - b, rClose.Y, b, b);
            rPower = new Rectangle(Ui.S(22), Ui.S(56), Ui.S(72), Ui.S(72));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Pal.Head);

            Ui.GlyphText(g, Glyph.Wifi, 12f, Pal.HeadText, new Rectangle(Ui.S(16), Ui.S(8), Ui.S(26), Ui.S(30)));
            TextRenderer.DrawText(g, AppInfo.Name, fTitle, new Point(Ui.S(44), Ui.S(13)), Pal.HeadText, TextFormatFlags.NoPadding);

            DrawButton(g, rGear, Glyph.Gear, 0);
            DrawButton(g, rMin, Glyph.Min, 1);
            DrawButton(g, rClose, Glyph.Close, 2);

            // power button
            Rectangle p = rPower;
            float pw = Ui.S(3);
            if (On && !Busy)
            {
                // two soft waves spreading out from the button: the hotspot is sending
                for (int k = 0; k < 2; k++)
                {
                    float ph = (pulse + k * 0.5f) % 1f;
                    float grow = Ui.S(18) * ph;
                    int alpha = (int)(110 * (1 - ph));
                    using (Pen wp = new Pen(Color.FromArgb(alpha, Pal.HeadText), Ui.S(2)))
                        g.DrawEllipse(wp, Inflate(p, grow - Ui.S(1)));
                }
            }
            using (Pen pen = new Pen(Color.FromArgb(On ? 255 : (hover == 3 ? 255 : 200), Pal.HeadText), pw))
            {
                if (On)
                {
                    // a light fill, not solid white (too bright in the dark theme)
                    int a = hover == 3 ? 70 : 48;
                    using (SolidBrush br = new SolidBrush(Color.FromArgb(a, 255, 255, 255))) g.FillEllipse(br, p);
                }
                else if (hover == 3)
                {
                    using (SolidBrush br = new SolidBrush(Color.FromArgb(40, 255, 255, 255))) g.FillEllipse(br, p);
                }
                if (Busy)
                {
                    using (Pen arc = new Pen(Pal.HeadText, pw)) g.DrawArc(arc, Inflate(p, -pw / 2), spin, 100);
                    using (Pen faint = new Pen(Color.FromArgb(70, 255, 255, 255), pw)) g.DrawEllipse(faint, Inflate(p, -pw / 2));
                }
                else g.DrawEllipse(pen, Inflate(p, -pw / 2));
            }
            Ui.GlyphText(g, Glyph.Power, 22f, Pal.HeadText, p);

            int tx = p.Right + Ui.S(18);
            TextRenderer.DrawText(g, Status, fStatus, new Rectangle(tx, p.Y + Ui.S(8), Width - tx - Ui.S(10), Ui.S(32)),
                Pal.HeadText, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            int twoLines = TextRenderer.MeasureText(g, "Ag\nAg", fSub, new Size(1000, 1000), TextFormatFlags.NoPadding).Height;
            TextRenderer.DrawText(g, Sub, fSub, new Rectangle(tx, p.Y + Ui.S(42), Width - tx - Ui.S(10), twoLines),
                Pal.HeadSub, TextFormatFlags.NoPadding | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
        }

        static RectangleF Inflate(Rectangle r, float d)
        {
            return new RectangleF(r.X - d, r.Y - d, r.Width + 2 * d, r.Height + 2 * d);
        }

        void DrawButton(Graphics g, Rectangle r, string glyph, int idx)
        {
            if (hover == idx)
                using (SolidBrush b = new SolidBrush(idx == 2 ? Color.FromArgb(232, 17, 35) : Color.FromArgb(45, 255, 255, 255)))
                using (GraphicsPath gp = Ui.Round(r, Ui.S(6))) g.FillPath(b, gp);
            Ui.GlyphText(g, glyph, 10f, Pal.HeadText, r);
        }

        int Hit(Point pt)
        {
            if (rGear.Contains(pt)) return 0;
            if (rMin.Contains(pt)) return 1;
            if (rClose.Contains(pt)) return 2;
            int cx = rPower.X + rPower.Width / 2, cy = rPower.Y + rPower.Height / 2, rr = rPower.Width / 2;
            if ((pt.X - cx) * (pt.X - cx) + (pt.Y - cy) * (pt.Y - cy) <= rr * rr) return 3;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = Hit(e.Location);
            if (h != hover) { hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) { hover = -1; Cursor = Cursors.Default; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Hit(e.Location) < 0)
            {
                // drag the borderless window
                ReleaseCapture();
                SendMessage(FindForm().Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            int h = Hit(e.Location);
            EventHandler ev = h == 0 ? GearClick : h == 1 ? MinClick : h == 2 ? CloseClick : h == 3 ? PowerClick : null;
            if (ev != null) ev(this, EventArgs.Empty);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { anim.Dispose(); waves.Dispose(); fTitle.Dispose(); fStatus.Dispose(); fSub.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // ---------------- a value with a chevron that opens a menu ----------------
    class ValueButton : Painted
    {
        bool hover;
        readonly Font fBold = new Font("Segoe UI Semibold", 9.75f);

        public ValueButton() { Cursor = Cursors.Hand; TabStop = true; }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Pal.Card);
            Color c = !Enabled ? Pal.Sub : (hover ? Pal.Accent : Pal.Text);
            int chev = Ui.S(18);
            Rectangle tr = new Rectangle(0, 0, Width - chev - Ui.S(2), Height);
            TextRenderer.DrawText(g, Text, fBold, tr, c, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            if (Enabled) Ui.GlyphText(g, Glyph.Chevron, 8f, hover ? Pal.Accent : Pal.Sub, new Rectangle(Width - chev, 0, chev, Height));
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter || e.KeyCode == Keys.Down) OnClick(EventArgs.Empty);
            base.OnKeyDown(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) fBold.Dispose();
            base.Dispose(disposing);
        }
    }

    // ---------------- connected devices ----------------
    class DevView
    {
        public string Ip, Mac, Name;
        public bool Online, Blocked;
        public string Line, Chip;
        public bool ChipActive;
    }

    class DeviceList : Painted
    {
        public List<DevView> Items = new List<DevView>();
        public string Empty = "";
        public event Action<DevView, Point> ChipClick, MenuClick;
        public event Action<DevView> BlockClick;

        int offset, hoverRow = -1, hoverPart = -1;   // part: 0 row, 1 chip, 2 block
        readonly Font fName = new Font("Segoe UI Semibold", 10f);
        readonly Font fLine = new Font("Segoe UI", 8.75f);
        readonly Font fChip = new Font("Segoe UI Semibold", 8.25f);
        readonly ToolTip tip = new ToolTip();

        int RowH { get { return Ui.S(60); } }

        public void SetItems(List<DevView> items)
        {
            Items = items;
            int max = Math.Max(0, Items.Count * RowH - Height);
            if (offset > max) offset = max;
            Invalidate();
        }

        Rectangle ChipRect(int i, Graphics g, string text)
        {
            Size sz = TextRenderer.MeasureText(g, text, fChip);
            int w = sz.Width + Ui.S(16), h = Ui.S(24);
            int y = i * RowH - offset + (RowH - h) / 2;
            return new Rectangle(Width - Ui.S(52) - w, y, w, h);
        }

        Rectangle BlockRect(int i)
        {
            int s = Ui.S(32);
            return new Rectangle(Width - Ui.S(46), i * RowH - offset + (RowH - s) / 2, s, s);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Pal.Card);
            if (Items.Count == 0)
            {
                TextRenderer.DrawText(g, Empty, fLine, new Rectangle(Ui.S(24), 0, Width - Ui.S(48), Height), Pal.Sub,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }
            for (int i = 0; i < Items.Count; i++)
            {
                int y = i * RowH - offset;
                if (y + RowH < 0 || y > Height) continue;
                DevView d = Items[i];
                Rectangle row = new Rectangle(Ui.S(8), y + Ui.S(2), Width - Ui.S(16), RowH - Ui.S(4));
                if (i == hoverRow)
                    using (SolidBrush b = new SolidBrush(Pal.Hover)) using (GraphicsPath gp = Ui.Round(row, Ui.S(10))) g.FillPath(b, gp);

                Rectangle ic = new Rectangle(Ui.S(18), y + (RowH - Ui.S(38)) / 2, Ui.S(38), Ui.S(38));
                using (SolidBrush b = new SolidBrush(d.Blocked ? Pal.Hover : Pal.Chip)) g.FillEllipse(b, ic);
                string lower = (d.Name ?? "").ToLowerInvariant();
                bool pc = lower.Contains("pc") || lower.Contains("laptop") || lower.Contains("desktop") || lower.Contains("book") || lower.Contains("win");
                Ui.GlyphText(g, pc ? Glyph.Laptop : Glyph.Phone, 12f, d.Blocked ? Pal.Sub : Pal.ChipText, ic);

                int tx = ic.Right + Ui.S(12);
                Rectangle chip = ChipRect(i, g, d.Chip);
                int tw = chip.X - tx - Ui.S(8);
                TextRenderer.DrawText(g, d.Name, fName, new Rectangle(tx, y + Ui.S(11), tw, Ui.S(20)),
                    d.Blocked ? Pal.Sub : Pal.Text, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, d.Line, fLine, new Rectangle(tx, y + Ui.S(32), tw, Ui.S(18)),
                    d.Online ? Pal.Sub : Color.FromArgb(150, Pal.Sub), TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

                Color cb = d.Blocked ? Color.FromArgb(Pal.Dark ? 70 : 30, Pal.Err) : (d.ChipActive ? Pal.Chip : Pal.Hover);
                Color ct = d.Blocked ? Pal.Err : (d.ChipActive ? Pal.ChipText : Pal.Sub);
                if (i == hoverRow && hoverPart == 1) cb = ControlPaint.Dark(cb, 0.02f);
                using (SolidBrush b = new SolidBrush(cb)) using (GraphicsPath gp = Ui.Round(chip, Ui.S(8))) g.FillPath(b, gp);
                if (i == hoverRow && hoverPart == 1)
                    using (Pen p = new Pen(ct)) using (GraphicsPath gp = Ui.Round(chip, Ui.S(8))) g.DrawPath(p, gp);
                TextRenderer.DrawText(g, d.Chip, fChip, chip, ct, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

                Rectangle br = BlockRect(i);
                if (i == hoverRow && hoverPart == 2)
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(Pal.Dark ? 70 : 30, Pal.Err))) g.FillEllipse(b, br);
                DrawBan(g, br, d.Blocked || (i == hoverRow && hoverPart == 2) ? Pal.Err : Pal.Sub);
            }
            int total = Items.Count * RowH;
            if (total > Height)
            {
                int bh = Math.Max(Ui.S(30), Height * Height / total);
                int by = (Height - bh) * offset / (total - Height);
                using (SolidBrush b = new SolidBrush(Pal.Border))
                using (GraphicsPath gp = Ui.Round(new Rectangle(Width - Ui.S(5), by, Ui.S(3), bh), Ui.S(1.5f))) g.FillPath(b, gp);
            }
        }

        // "no entry" sign, drawn (icon fonts differ between Windows versions)
        static void DrawBan(Graphics g, Rectangle r, Color c)
        {
            float d = Ui.S(16), x = r.X + (r.Width - d) / 2f, y = r.Y + (r.Height - d) / 2f;
            using (Pen p = new Pen(c, Ui.S(1.6f)))
            {
                g.DrawEllipse(p, x, y, d, d);
                float o = d * 0.1464f;   // 45 degrees on the circle
                g.DrawLine(p, x + o, y + o, x + d - o, y + d - o);
            }
        }

        void HitTest(Point pt, out int row, out int part)
        {
            row = -1; part = -1;
            if (Items.Count == 0) return;
            int i = (pt.Y + offset) / RowH;
            if (i < 0 || i >= Items.Count) return;
            row = i; part = 0;
            using (Graphics g = CreateGraphics())
                if (ChipRect(i, g, Items[i].Chip).Contains(pt)) part = 1;
            if (BlockRect(i).Contains(pt)) part = 2;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int r, p;
            HitTest(e.Location, out r, out p);
            if (r != hoverRow || p != hoverPart)
            {
                hoverRow = r; hoverPart = p;
                Cursor = p == 1 || p == 2 ? Cursors.Hand : Cursors.Default;
                string t = p == 1 ? "Speed limit for this device" : p == 2 ? (Items[r].Blocked ? "Unblock" : "Block internet for this device") : "";
                tip.SetToolTip(this, t);
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e) { hoverRow = -1; hoverPart = -1; Invalidate(); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            int r, p;
            HitTest(e.Location, out r, out p);
            if (r < 0) return;
            DevView d = Items[r];
            Point screen = PointToScreen(e.Location);
            if (e.Button == MouseButtons.Right) { if (MenuClick != null) MenuClick(d, screen); return; }
            if (p == 1 && ChipClick != null) ChipClick(d, screen);
            else if (p == 2 && BlockClick != null) BlockClick(d);
            else if (p == 0 && MenuClick != null) MenuClick(d, screen);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int max = Math.Max(0, Items.Count * RowH - Height);
            offset = Math.Max(0, Math.Min(max, offset - e.Delta / 3));
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { fName.Dispose(); fLine.Dispose(); fChip.Dispose(); tip.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // ---------------- small dialogs ----------------
    class ThemedForm : Form
    {
        public ThemedForm()
        {
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Segoe UI", 9.5f);
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Pal.Bg; ForeColor = Pal.Text;
            DoubleBuffered = true;
        }

        // Hidden from the screen (DWM "cloak") until painted: no white flash in the dark theme. Opacity did
        // the same but sometimes showed a rectangle at the top left while the window was being made.
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Pal.DarkTitleBar(Handle, Pal.Dark);
            Pal.Cloak(Handle, true);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Update();
            Pal.Cloak(Handle, false);
        }

        public static void Style(Control root)
        {
            foreach (Control c in root.Controls)
            {
                if (c is Button)
                {
                    Button b = (Button)c;
                    b.FlatStyle = FlatStyle.Flat; b.UseVisualStyleBackColor = false; b.Cursor = Cursors.Hand;
                    bool primary = "primary".Equals(b.Tag);
                    b.BackColor = primary ? Pal.Accent : Pal.Input;
                    b.ForeColor = primary ? Color.White : Pal.Text;
                    b.FlatAppearance.BorderColor = primary ? Pal.Accent : Pal.Border;
                }
                else if (c is TextBox) { ((TextBox)c).BorderStyle = BorderStyle.FixedSingle; c.BackColor = Pal.Input; c.ForeColor = Pal.Text; }
                else if (c is ComboBox) { ((ComboBox)c).FlatStyle = FlatStyle.Flat; c.BackColor = Pal.Input; c.ForeColor = Pal.Text; ComboArrow.Attach((ComboBox)c); }
                else if (c is ListBox) { ((ListBox)c).BorderStyle = BorderStyle.FixedSingle; c.BackColor = Pal.Input; c.ForeColor = Pal.Text; }
                else if (c is CheckBox) { ((CheckBox)c).FlatStyle = FlatStyle.Flat; c.ForeColor = Pal.Text; c.BackColor = root.BackColor; }
                else if (c is LinkLabel) { LinkLabel l = (LinkLabel)c; l.LinkColor = l.ActiveLinkColor = l.VisitedLinkColor = Pal.Accent; l.BackColor = root.BackColor; }
                else if (c is Label) { c.BackColor = root.BackColor; c.ForeColor = "sub".Equals(c.Tag) ? Pal.Sub : ("head".Equals(c.Tag) ? Pal.Accent : Pal.Text); }
                else if (c is Panel) { Style(c); }
            }
        }
    }

    // Question or message in the app's theme (instead of MessageBox, which is always light).
    class MessageForm : ThemedForm
    {
        MessageForm(string text, string yes, string no)
        {
            Text = AppInfo.Name;
            int w = Ui.S(380), x = Ui.S(18);
            Label l = new Label(); l.Text = text; l.Location = new Point(x, Ui.S(18));
            l.MaximumSize = new Size(w - 2 * x, 0); l.AutoSize = true;
            Controls.Add(l);
            Size need = l.GetPreferredSize(new Size(w - 2 * x, 0));
            int by = Ui.S(18) + need.Height + Ui.S(22);
            ClientSize = new Size(w, by + Ui.S(48));
            Button ok = new Button(); ok.Text = yes; ok.Tag = "primary"; ok.DialogResult = DialogResult.OK;
            Controls.Add(ok);
            if (no != null)
            {
                Button cancel = new Button(); cancel.Text = no; cancel.DialogResult = DialogResult.Cancel;
                cancel.SetBounds(w - x - Ui.S(84), by, Ui.S(84), Ui.S(30));
                ok.SetBounds(w - x - Ui.S(84) - Ui.S(92), by, Ui.S(84), Ui.S(30));
                Controls.Add(cancel); CancelButton = cancel;
            }
            else { ok.SetBounds(w - x - Ui.S(84), by, Ui.S(84), Ui.S(30)); CancelButton = ok; }
            AcceptButton = ok;
            Style(this);
        }

        public static bool Ask(IWin32Window owner, string text, string yes)
        {
            using (MessageForm f = new MessageForm(text, yes, "Cancel")) return f.ShowDialog(owner) == DialogResult.OK;
        }

        public static void Tell(IWin32Window owner, string text)
        {
            using (MessageForm f = new MessageForm(text, "OK", null)) f.ShowDialog(owner);
        }
    }

    class PromptForm : ThemedForm
    {
        readonly TextBox box;

        PromptForm(string title, string label, string value)
        {
            Text = title;
            ClientSize = new Size(Ui.S(340), Ui.S(140));
            Label l = new Label(); l.Text = label; l.AutoSize = true; l.Location = new Point(Ui.S(16), Ui.S(16));
            box = new TextBox(); box.Text = value; box.Location = new Point(Ui.S(16), Ui.S(42)); box.Width = Ui.S(308);
            Button ok = new Button(); ok.Text = "OK"; ok.Tag = "primary"; ok.DialogResult = DialogResult.OK;
            ok.SetBounds(Ui.S(158), Ui.S(92), Ui.S(80), Ui.S(30));
            Button cancel = new Button(); cancel.Text = "Cancel"; cancel.DialogResult = DialogResult.Cancel;
            cancel.SetBounds(Ui.S(244), Ui.S(92), Ui.S(80), Ui.S(30));
            Controls.AddRange(new Control[] { l, box, ok, cancel });
            AcceptButton = ok; CancelButton = cancel;
            Style(this);
        }

        public static string Ask(IWin32Window owner, string title, string label, string value)
        {
            using (PromptForm f = new PromptForm(title, label, value))
                return f.ShowDialog(owner) == DialogResult.OK ? f.box.Text.Trim() : null;
        }
    }

    class AboutForm : ThemedForm
    {
        public AboutForm(Icon icon)
        {
            Text = "About " + AppInfo.Name;
            ClientSize = new Size(Ui.S(400), Ui.S(250));
            StartPosition = FormStartPosition.CenterScreen;   // opened from the tray, without the main window
            if (icon != null)
            {
                Icon = icon;
                PictureBox pb = new PictureBox();
                pb.SetBounds(Ui.S(24), Ui.S(22), Ui.S(52), Ui.S(52));
                pb.SizeMode = PictureBoxSizeMode.Zoom;
                pb.Image = new Icon(icon, 48, 48).ToBitmap();
                Controls.Add(pb);
            }
            Label t = new Label(); t.Text = AppInfo.Name; t.Font = new Font("Segoe UI Semibold", 15f);
            t.AutoSize = true; t.Location = new Point(Ui.S(90), Ui.S(20));
            Label v = new Label(); v.Text = "Version " + AppInfo.Version; v.Tag = "sub"; v.AutoSize = true; v.Location = new Point(Ui.S(92), Ui.S(54));
            Label d = new Label();
            d.Text = "Share your USB modem, mobile broadband or LAN internet as a WiFi hotspot. " +
                     "Shows connected devices with their speed and data, with speed limits and blocking per device.";
            d.SetBounds(Ui.S(24), Ui.S(92), Ui.S(352), Ui.S(60));
            Label dev = new Label(); dev.Text = "Developed by " + AppInfo.Developer; dev.Tag = "head";
            dev.Font = new Font("Segoe UI Semibold", 10.5f); dev.AutoSize = true; dev.Location = new Point(Ui.S(24), Ui.S(160));
            Label w = new Label(); w.Text = "Speed limits use WinDivert (LGPL v3)."; w.Tag = "sub";
            w.SetBounds(Ui.S(24), Ui.S(186), Ui.S(260), Ui.S(20));
            Button ok = new Button(); ok.Text = "OK"; ok.Tag = "primary"; ok.DialogResult = DialogResult.OK;
            ok.SetBounds(Ui.S(296), Ui.S(206), Ui.S(80), Ui.S(30));
            Controls.AddRange(new Control[] { t, v, d, dev, w, ok });
            AcceptButton = ok; CancelButton = ok;
            Style(this);
        }
    }
}
