using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace ModemHotspot
{
    class MainForm : Form
    {
        readonly HotspotEngine engine = new HotspotEngine();
        readonly Settings cfg;
        readonly bool autostart, demo;

        Header header;
        Panel rows;
        TextBox txtSsid, txtPass;
        Label eye;
        ValueButton btnSource, btnLimit;
        Label lblDevices;
        DeviceList list;
        NotifyIcon tray;
        ContextMenuStrip trayMenu;
        ToolStripMenuItem miOpen, miToggle, miSettings, miAbout, miExit;
        bool aboutOpen;
        System.Windows.Forms.Timer scanTimer, rateTimer;
        Icon appIcon;
        EventWaitHandle showEvent;

        bool exiting, busy, scanBusy, trayHint, showPass, autoDone, lastLocked;
        string lastError;
        List<ClientInfo> clients = new List<ClientInfo>();
        Dictionary<string, DeviceStats> stats = new Dictionary<string, DeviceStats>();
        readonly HashSet<string> onlineSet = new HashSet<string>();
        readonly Dictionary<string, string> knownNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        DateTime lastActive = DateTime.Now;
        long lastBytes;

        // statistics, sites log, maximum devices, ad list
        readonly UsageStore usage = new UsageStore();
        readonly SiteLog sites = new SiteLog();
        readonly Dictionary<string, long[]> lastSnap = new Dictionary<string, long[]>();   // ip -> {down, up} already counted
        volatile Dictionary<string, string> ipToMac = new Dictionary<string, string>();
        readonly List<string> admitted = new List<string>();                              // MACs let in (maximum devices)
        readonly HashSet<string> overLimit = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> overNotified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, DateTime> lastSeen = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> socialSet = Blocklists.Set(Blocklists.Social);
        HashSet<string> adsSet;
        bool adsLoading;
        int saveTick;

        const int RowH = 46;
        public bool DemoSettings;   // README picture of the settings window
        public int DemoReport;      // CI picture: 1 = usage statistics, 2 = sites visited

        public MainForm(bool autostart, bool demo)
        {
            this.autostart = autostart;
            this.demo = demo;
            cfg = Settings.Load();
            sites.MacOf = delegate(string ip) { string m; return ipToMac.TryGetValue(ip, out m) ? m : ""; };
            ApplyPalette();

            using (Graphics g = CreateGraphics()) Ui.K = g.DpiX / 96f;
            Text = AppInfo.Name;
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9.75f);
            ClientSize = new Size(Ui.S(380), Ui.S(610));
            KeyPreview = true;

            try { appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            if (appIcon != null) Icon = appIcon;

            BuildUi();
            BuildTray();

            scanTimer = new System.Windows.Forms.Timer(); scanTimer.Interval = 3000;
            scanTimer.Tick += delegate { ScanTick(); };
            rateTimer = new System.Windows.Forms.Timer(); rateTimer.Interval = 1000;
            rateTimer.Tick += delegate { RateTick(); };

            LoadSources();
            ApplyTheme();
            RefreshState();

            // a second launch asks this one to show itself
            try
            {
                showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowEventName);
                Thread t = new Thread(delegate()
                {
                    while (true)
                    {
                        try { showEvent.WaitOne(); BeginInvoke(new Action(ShowMain)); } catch { return; }
                    }
                });
                t.IsBackground = true; t.Start();
            }
            catch { }
            try
            {
                EventWaitHandle exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ExitEventName);
                Thread t = new Thread(delegate()
                {
                    try { exitEvent.WaitOne(); BeginInvoke(new Action(delegate { exiting = true; Close(); })); } catch { }
                });
                t.IsBackground = true; t.Start();
            }
            catch { }

            if (cfg.StartWithWindows) Startup.Set(true);   // keeps the task pointing at this exe

            Shown += delegate
            {
                if (demo) { Demo(); if (DemoSettings) BeginInvoke(new Action(OpenSettings)); if (DemoReport > 0) BeginInvoke(new Action(DemoReportWindow)); }
                else AutoStartOnce();
            };
        }

        // "Turn on the hotspot when the app opens", once per run.
        void AutoStartOnce()
        {
            if (autoDone) return;
            autoDone = true;
            if (cfg.AutoStart) Toggle();
        }

        void ApplyPalette()
        {
            Pal.Set(cfg.Theme == 2 || (cfg.Theme == 0 && Pal.SystemDark()));
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000;   // CS_DROPSHADOW
                cp.Style |= 0x20000;        // WS_MINIMIZEBOX: minimise from the taskbar
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Pal.RoundCorners(Handle);
        }

        protected override void SetVisibleCore(bool value)
        {
            // started with Windows "hidden in the tray": never flash the window
            if (!IsHandleCreated && autostart && cfg.StartMinimized && !demo)
            {
                CreateHandle();
                value = false;
                BeginInvoke(new Action(AutoStartOnce));
            }
            base.SetVisibleCore(value);
        }

        // ---------- UI ----------
        void BuildUi()
        {
            int w = ClientSize.Width;
            header = new Header();
            header.SetBounds(0, 0, w, Ui.S(150));
            header.PowerClick += delegate { Toggle(); };
            header.GearClick += delegate { OpenSettings(); };
            header.MinClick += delegate { WindowState = FormWindowState.Minimized; };
            header.CloseClick += delegate { Close(); };
            Controls.Add(header);

            rows = new BufferedPanel();
            rows.SetBounds(0, header.Bottom, w, Ui.S(RowH * 4 + 8));
            rows.Paint += delegate(object s, PaintEventArgs e) { PaintRows(e.Graphics); };
            Controls.Add(rows);

            int vx = Ui.S(170), vw = w - vx - Ui.S(18);
            txtSsid = new TextBox();
            txtSsid.BorderStyle = BorderStyle.None; txtSsid.TextAlign = HorizontalAlignment.Right;
            txtSsid.Font = new Font("Segoe UI Semibold", 9.75f);
            txtSsid.MaxLength = 32; txtSsid.Text = cfg.Ssid;
            int tw = w - Ui.S(52) - vx;   // inside the drawn input box (see PaintRows)
            txtSsid.SetBounds(vx, RowY(0) + Ui.S(13), tw, Ui.S(20));
            txtSsid.Enter += delegate { rows.Invalidate(); };
            txtSsid.Leave += delegate { SaveFields(); rows.Invalidate(); };
            rows.Controls.Add(txtSsid);

            txtPass = new TextBox();
            txtPass.BorderStyle = BorderStyle.None; txtPass.TextAlign = HorizontalAlignment.Right;
            txtPass.Font = txtSsid.Font; txtPass.MaxLength = 63; txtPass.Text = cfg.Pass;
            txtPass.UseSystemPasswordChar = true;
            txtPass.SetBounds(vx, RowY(1) + Ui.S(13), tw, Ui.S(20));
            txtPass.Enter += delegate { rows.Invalidate(); };
            txtPass.Leave += delegate { SaveFields(); rows.Invalidate(); };
            rows.Controls.Add(txtPass);

            eye = new Label();
            eye.Font = new Font(Glyph.FontName, 10f); eye.Text = Glyph.Eye; eye.Cursor = Cursors.Hand;
            eye.TextAlign = ContentAlignment.MiddleCenter;
            eye.SetBounds(w - Ui.S(38), RowY(1) + Ui.S(9), Ui.S(26), Ui.S(26));
            eye.Click += delegate { showPass = !showPass; txtPass.UseSystemPasswordChar = !showPass; ApplyTheme(); };
            new ToolTip().SetToolTip(eye, "Show or hide the password");
            rows.Controls.Add(eye);

            btnSource = new ValueButton();
            btnSource.SetBounds(vx - Ui.S(20), RowY(2) + Ui.S(8), vw + Ui.S(20), Ui.S(30));
            btnSource.Click += delegate { SourceMenu(); };
            rows.Controls.Add(btnSource);

            btnLimit = new ValueButton();
            btnLimit.SetBounds(vx - Ui.S(20), RowY(3) + Ui.S(8), vw + Ui.S(20), Ui.S(30));
            btnLimit.Click += delegate { DefaultLimitMenu(); };
            rows.Controls.Add(btnLimit);

            lblDevices = new Label();
            lblDevices.SetBounds(Ui.S(18), rows.Bottom + Ui.S(10), w - Ui.S(36), Ui.S(22));
            lblDevices.Font = new Font("Segoe UI Semibold", 9.5f);
            Controls.Add(lblDevices);

            list = new DeviceList();
            list.SetBounds(0, lblDevices.Bottom + Ui.S(6), w, ClientSize.Height - lblDevices.Bottom - Ui.S(6));
            list.ChipClick += delegate(DevView d, Point p) { DeviceLimitMenu(d).Show(p); };
            list.BlockClick += delegate(DevView d) { ToggleBlock(d); };
            list.MenuClick += delegate(DevView d, Point p) { DeviceMenu(d).Show(p); };
            Controls.Add(list);

            // a click outside the WiFi name and password boxes leaves them (and saves)
            foreach (Control c in new Control[] { this, header, rows, lblDevices, list, btnSource, btnLimit, eye })
                c.MouseDown += delegate { if (txtSsid.Focused || txtPass.Focused) Unfocus(); };
        }

        int RowY(int i) { return Ui.S(4 + i * RowH); }

        void Unfocus()
        {
            ActiveControl = null;
            if (txtSsid.Focused || txtPass.Focused) header.Focus();
            rows.Invalidate();
        }

        void PaintRows(Graphics g)
        {
            g.Clear(Pal.Card);
            string[] labels = { "WiFi name", "Password", "Internet from", "Limit per device" };
            using (Font f = new Font("Segoe UI", 9.75f))
                for (int i = 0; i < labels.Length; i++)
                {
                    Rectangle r = new Rectangle(Ui.S(18), RowY(i), Ui.S(170), Ui.S(RowH));
                    TextRenderer.DrawText(g, labels[i], f, r, Pal.Sub, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    if (i > 0) using (Pen p = new Pen(Pal.Border)) g.DrawLine(p, Ui.S(18), RowY(i), rows.Width - Ui.S(18), RowY(i));
                }
            bool locked = engine.Running || busy;
            // WiFi name and password sit in visible input boxes
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            foreach (TextBox t in new TextBox[] { txtSsid, txtPass })
            {
                Rectangle box = new Rectangle(t.Left - Ui.S(10), t.Top - Ui.S(6), t.Width + Ui.S(18), t.Height + Ui.S(12));
                using (System.Drawing.Drawing2D.GraphicsPath gp = Ui.Round(box, Ui.S(6)))
                {
                    using (SolidBrush b = new SolidBrush(t.Enabled ? Pal.Input : Pal.Card)) g.FillPath(b, gp);
                    using (Pen p = new Pen(t.Focused ? Pal.Accent : Pal.Border)) g.DrawPath(p, gp);
                }
            }
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
            Ui.GlyphText(g, Glyph.Edit, 9f, locked ? Pal.Border : Pal.Sub,
                new Rectangle(rows.Width - Ui.S(38), RowY(0) + Ui.S(9), Ui.S(26), Ui.S(26)));
        }

        void BuildTray()
        {
            trayMenu = new ContextMenuStrip();
            miOpen = new ToolStripMenuItem("Open");
            miOpen.Font = new Font(miOpen.Font, FontStyle.Bold);
            miOpen.Click += delegate { ShowMain(); };
            miToggle = new ToolStripMenuItem("Turn on hotspot");
            miToggle.Click += delegate { Toggle(); };
            miSettings = new ToolStripMenuItem("Settings");
            miSettings.Click += delegate { ShowMain(); OpenSettings(); };
            miAbout = new ToolStripMenuItem("About");
            miAbout.Click += delegate
            {
                if (aboutOpen) return;
                aboutOpen = true;
                try { using (AboutForm f = new AboutForm(appIcon)) { f.ShowInTaskbar = true; f.TopMost = true; f.ShowDialog(); } }
                finally { aboutOpen = false; }
            };
            miExit = new ToolStripMenuItem("Exit");
            miExit.Click += delegate { exiting = true; Close(); };
            trayMenu.Items.AddRange(new ToolStripItem[] { miOpen, miToggle, new ToolStripSeparator(), miSettings, miAbout, miExit });

            tray = new NotifyIcon();
            tray.Icon = appIcon != null ? appIcon : SystemIcons.Application;
            tray.Text = AppInfo.Name;
            tray.ContextMenuStrip = trayMenu;
            tray.Visible = true;
            tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowMain(); };
        }

        void ShowMain()
        {
            bool hidden = !Visible || WindowState == FormWindowState.Minimized;
            if (hidden && IsHandleCreated) Pal.Cloak(Handle, true);   // painted first, then shown (no white flash)
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            if (hidden) { Update(); Refresh(); Pal.Cloak(Handle, false); }
            Activate();
        }

        // Centred on the screen the first time it shows, and whenever it would be off-screen. Started hidden in
        // the tray, Windows placed it at a default spot (seen at the bottom left).
        bool placed;
        protected override void OnVisibleChanged(EventArgs e)
        {
            if (Visible && WindowState == FormWindowState.Normal)
            {
                Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
                bool onScreen = false;
                foreach (Screen sc in Screen.AllScreens) if (sc.WorkingArea.Contains(Bounds)) { onScreen = true; break; }
                if (!placed || !onScreen)
                    Location = new Point(wa.X + (wa.Width - Width) / 2, wa.Y + (wa.Height - Height) / 2);
                placed = true;
            }
            base.OnVisibleChanged(e);
        }

        // Restoring from the taskbar: the same, painted before it is shown.
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0112 && ((int)m.WParam & 0xFFF0) == 0xF120 && WindowState == FormWindowState.Minimized)   // WM_SYSCOMMAND, SC_RESTORE
            {
                Pal.Cloak(Handle, true);
                base.WndProc(ref m);
                Update(); Refresh();
                Pal.Cloak(Handle, false);
                return;
            }
            base.WndProc(ref m);
        }

        void ApplyTheme()
        {
            BackColor = Pal.Bg;
            rows.BackColor = Pal.Card;
            foreach (TextBox t in new TextBox[] { txtSsid, txtPass })
            {
                t.BackColor = t.Enabled ? Pal.Input : Pal.Card;
                t.ForeColor = t.Enabled ? Pal.Text : Pal.Sub;
            }
            eye.BackColor = Pal.Card;
            eye.ForeColor = showPass ? Pal.Accent : Pal.Sub;
            lblDevices.BackColor = Pal.Bg; lblDevices.ForeColor = Pal.Sub;
            Ui.ThemeMenu(trayMenu);
            header.Invalidate(); rows.Invalidate(); btnSource.Invalidate(); btnLimit.Invalidate(); list.Invalidate();
        }

        // ---------- state ----------
        void RefreshState()
        {
            bool run = engine.Running || demo;
            header.On = run;
            txtSsid.Enabled = txtPass.Enabled = btnSource.Enabled = !run && !busy;
            foreach (TextBox tb in new TextBox[] { txtSsid, txtPass })
            {
                Color bc = tb.Enabled ? Pal.Input : Pal.Card;
                if (tb.BackColor != bc) { tb.BackColor = bc; tb.ForeColor = tb.Enabled ? Pal.Text : Pal.Sub; rows.Invalidate(); }
            }
            btnSource.Text = cfg.Modem.Length > 0 ? cfg.Modem : "Choose...";
            btnLimit.Text = cfg.DownKbps > 0 && cfg.DownKbps == cfg.UpKbps ? "\u2193\u2191 " + Ui.Limit(cfg.DownKbps)
                : cfg.DownKbps > 0 || cfg.UpKbps > 0
                ? (cfg.DownKbps > 0 ? "\u2193 " + Ui.Limit(cfg.DownKbps) : "") + (cfg.UpKbps > 0 ? "  \u2191 " + Ui.Limit(cfg.UpKbps) : "")
                : "No limit";
            miToggle.Text = run ? "Turn off hotspot" : "Turn on hotspot";

            if (busy) { }
            else if (run)
            {
                int n = onlineSet.Count;
                double down = 0, up = 0;
                foreach (DeviceStats s in stats.Values) { down += s.RateDown; up += s.RateUp; }
                header.Status = "Hotspot is on";
                bool measured = engine.Shaper.Running || demo;
                header.Sub = n + (n == 1 ? " device" : " devices") +
                    (measured ? "  \u00B7  \u2193 " + Ui.Speed(down) + "  \u2191 " + Ui.Speed(up) : "") +
                    (engine.ShaperError != null && !demo ? "\nSpeed limiter not running" : "");
            }
            else
            {
                header.Status = "Hotspot is off";
                header.Sub = lastError != null ? lastError : "Tap the button to share your internet";
            }

            string t = run ? AppInfo.Name + " - on (" + onlineSet.Count + " devices)" : AppInfo.Name + " - off";
            tray.Text = t.Length > 63 ? t.Substring(0, 63) : t;
            bool locked = run || busy;
            if (locked != lastLocked)
            {
                lastLocked = locked;
                foreach (TextBox tb in new TextBox[] { txtSsid, txtPass }) tb.ForeColor = tb.Enabled ? Pal.Text : Pal.Sub;
                rows.Invalidate();
            }
            header.Invalidate();
            FillList();
        }

        // ---------- internet source ----------
        void LoadSources()
        {
            if (cfg.Modem.Length > 0) return;
            foreach (string n in SourceNames())
                if (n.IndexOf("cellular", StringComparison.OrdinalIgnoreCase) >= 0) { cfg.Modem = n; return; }
        }

        static List<string> SourceNames()
        {
            List<string> res = new List<string>();
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    if (HotspotEngine.IsHotspotAdapterDesc(ni.Description)) continue;
                    if (ni.Description.IndexOf("Wi-Fi Direct", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    res.Add(ni.Name + (ni.OperationalStatus == OperationalStatus.Up ? "" : "\t(not connected)"));
                }
            }
            catch { }
            return res;
        }

        void SourceMenu()
        {
            ContextMenuStrip m = new ContextMenuStrip();
            foreach (string entry in SourceNames())
            {
                string[] p = entry.Split('\t');
                string name = p[0];
                ToolStripMenuItem it = new ToolStripMenuItem(name + (p.Length > 1 ? "   " + p[1] : ""));
                it.Checked = name == cfg.Modem;
                it.Click += delegate { cfg.Modem = name; cfg.Save(); RefreshState(); };
                m.Items.Add(it);
            }
            if (m.Items.Count == 0) m.Items.Add(new ToolStripMenuItem("No network adapters found") { Enabled = false });
            Ui.ThemeMenu(m);
            m.Show(btnSource, new Point(btnSource.Width - m.PreferredSize.Width, btnSource.Height));
        }

        // ---------- speed limits ----------
        // which: 0 = download and upload, 1 = download, 2 = upload (only changes the wording)
        ContextMenuStrip LimitMenu(int current, bool withDefault, int which, Action<int> pick)
        {
            // values: -1 = default, 0 = none, else kbps; -2 = custom
            ContextMenuStrip m = new ContextMenuStrip();
            List<int> vals = new List<int>();
            if (withDefault) vals.Add(-1);
            vals.Add(0);
            vals.AddRange(Ui.LimitPresets);
            if (current > 0 && !vals.Contains(current)) vals.Add(current);
            vals.Sort();
            foreach (int v in vals)
            {
                int vv = v;
                string text = v == -1 ? "Default (" + Ui.Limit(cfg.DownKbps) + ")" : Ui.Limit(v);
                ToolStripMenuItem it = new ToolStripMenuItem(text);
                it.Checked = v == current;
                it.Click += delegate { pick(vv); };
                m.Items.Add(it);
            }
            m.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem custom = new ToolStripMenuItem("Custom...");
            custom.Click += delegate
            {
                string s = PromptForm.Ask(this, "Speed limit",
                    (which == 1 ? "Download limit" : which == 2 ? "Upload limit" : "Download and upload limit") + " in Mbps (for example 1.5):",
                    current > 0 ? (current / 1000.0).ToString("0.###") : "");
                double mb;
                if (s != null && double.TryParse(s.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out mb) && mb >= 0 && mb <= 1000)
                    pick((int)Math.Round(mb * 1000));
            };
            m.Items.Add(custom);
            Ui.ThemeMenu(m);
            return m;
        }

        // The home menu sets the same limit for download and upload; different ones are set in Settings.
        void DefaultLimitMenu()
        {
            ContextMenuStrip m = LimitMenu(cfg.DownKbps == cfg.UpKbps ? cfg.DownKbps : -3, false, 0, delegate(int v)
            {
                cfg.DownKbps = v; cfg.UpKbps = v; cfg.Save(); PushRules(); RefreshState();
            });
            m.Show(btnLimit, new Point(btnLimit.Width - m.PreferredSize.Width, btnLimit.Height));
        }

        // The chip next to a device sets download and upload together.
        ContextMenuStrip DeviceLimitMenu(DevView d)
        {
            DeviceRule r = cfg.Rule(d.Mac);
            return LimitMenu(r.DownKbps == r.UpKbps ? r.DownKbps : -3, true, 0, delegate(int v)
            {
                r.DownKbps = v; r.UpKbps = v;
                cfg.Save(); PushRules(); FillList();
            });
        }

        ContextMenuStrip DeviceMenu(DevView d)
        {
            DeviceRule r = cfg.Rule(d.Mac);
            ContextMenuStrip m = new ContextMenuStrip();
            ToolStripMenuItem title = new ToolStripMenuItem(d.Name + "  " + d.Ip); title.Enabled = false;
            m.Items.Add(title);
            m.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem limit = new ToolStripMenuItem("Download limit");
            ContextMenuStrip lm = LimitMenu(r.DownKbps, true, 1, delegate(int v) { r.DownKbps = v; cfg.Save(); PushRules(); FillList(); });
            while (lm.Items.Count > 0) limit.DropDownItems.Add(lm.Items[0]);
            m.Items.Add(limit);
            ToolStripMenuItem upl = new ToolStripMenuItem("Upload limit");
            ContextMenuStrip um = LimitMenu(r.UpKbps, true, 2, delegate(int v) { r.UpKbps = v; cfg.Save(); PushRules(); FillList(); });
            while (um.Items.Count > 0) upl.DropDownItems.Add(um.Items[0]);
            m.Items.Add(upl);
            ToolStripMenuItem block = new ToolStripMenuItem(r.Blocked ? "Unblock" : "Block internet");
            block.Click += delegate { ToggleBlock(d); };
            m.Items.Add(block);
            ToolStripMenuItem rename = new ToolStripMenuItem("Rename...");
            rename.Click += delegate
            {
                string s = PromptForm.Ask(this, "Rename device", "Name for " + d.Ip + " (empty = automatic):", r.Name);
                if (s != null) { r.Name = s; cfg.Save(); FillList(); }
            };
            m.Items.Add(rename);
            m.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem cip = new ToolStripMenuItem("Copy IP address");
            cip.Click += delegate { try { Clipboard.SetText(d.Ip); } catch { } };
            ToolStripMenuItem cmac = new ToolStripMenuItem("Copy MAC address");
            cmac.Click += delegate { try { Clipboard.SetText(d.Mac ?? ""); } catch { } };
            m.Items.Add(cip); m.Items.Add(cmac);
            Ui.ThemeMenu(m);
            return m;
        }

        void ToggleBlock(DevView d)
        {
            DeviceRule r = cfg.Rule(d.Mac);
            if (!r.Blocked && !MessageForm.Ask(this, "Block internet for " + d.Name + "?\nIt stays connected but cannot use the internet until you unblock it.", "Block")) return;
            r.Blocked = !r.Blocked;
            cfg.Save(); PushRules(); FillList();
        }

        static long Bps(int kbps) { return kbps < 0 ? -1 : kbps * 1000L; }

        // The limiter (WinDivert) runs only while a limit or a block is set: without one the hotspot
        // works exactly like plain Internet Connection Sharing.
        bool NeedShaper()
        {
            if (cfg.CountUsage || overLimit.Count > 0) return true;   // data per device, devices over the maximum
            if (cfg.DownKbps > 0 || cfg.UpKbps > 0) return true;
            foreach (DeviceRule r in cfg.Devices.Values)
                if (r.Blocked || r.DownKbps > 0 || r.UpKbps > 0) return true;
            return false;
        }

        void EnsureShaper()
        {
            if (!engine.Running) return;
            bool need = NeedShaper();
            if (need && !engine.Shaper.Running) engine.StartShaper();
            else if (!need && engine.Shaper.Running)
            {
                engine.Shaper.Stop();
                engine.ShaperError = null;
                stats = new Dictionary<string, DeviceStats>();
                lastSnap.Clear();
            }
            else if (!need) engine.ShaperError = null;
        }

        // Sends the saved limits to the limiter, for every device it knows by IP.
        void PushRules()
        {
            if (busy && !engine.Running) return;
            EnsureGuard();
            EnsureShaper();
            if (!engine.Shaper.Running) return;
            engine.Shaper.SetDefaults(cfg.DownKbps * 1000L, cfg.UpKbps * 1000L);
            foreach (ClientInfo c in clients)
            {
                DeviceRule r = cfg.Rule(c.Mac);
                engine.Shaper.SetDevice(c.Ip, Bps(r.DownKbps), Bps(r.UpKbps), r.Blocked || (c.Mac != null && overLimit.Contains(c.Mac)));
            }
        }

        // Ad blocker, social block and the sites log run while any of them is on.
        void EnsureGuard()
        {
            if (!engine.Running) return;
            bool on = cfg.AdBlock || cfg.BlockSocial || cfg.LogSites;
            engine.SetGuard(on, cfg.AdBlock ? AdsSet() : null, cfg.BlockSocial ? socialSet : null, cfg.LogSites, sites);
        }

        // Built-in ad list at once; the full list (downloaded once a week) when it is ready.
        HashSet<string> AdsSet()
        {
            if (adsSet == null)
            {
                adsSet = Blocklists.Set(Blocklists.AdsBuiltIn);
                if (!adsLoading)
                {
                    adsLoading = true;
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        string err = Blocklists.AdsStale ? Blocklists.DownloadAds() : null;
                        HashSet<string> full = Blocklists.Ads();
                        try
                        {
                            BeginInvoke(new Action(delegate
                            {
                                adsSet = full; adsLoading = false;
                                engine.Log("Ad list: " + full.Count + " names" + (err != null ? " (download failed: " + err + ")" : ""));
                                EnsureGuard();
                            }));
                        }
                        catch { }
                    });
                }
            }
            return adsSet;
        }

        // Maximum devices: the first ones (in the order they came) are let in; the others stay connected
        // to the WiFi without internet until a place is free (a device gone for 90 s frees its place).
        void UpdateAdmission(List<ClientInfo> res)
        {
            DateTime now = DateTime.Now;
            foreach (ClientInfo c in res) if (c.Online && c.Mac != null) lastSeen[c.Mac] = now;
            admitted.RemoveAll(delegate(string mac) { DateTime t; return !lastSeen.TryGetValue(mac, out t) || (now - t).TotalSeconds > 90; });
            overLimit.Clear();
            if (cfg.MaxClients <= 0) return;
            foreach (ClientInfo c in res)
            {
                if (!c.Online || c.Mac == null || admitted.Contains(c.Mac)) continue;
                if (admitted.Count < cfg.MaxClients) admitted.Add(c.Mac);
                else overLimit.Add(c.Mac);
            }
            foreach (ClientInfo c in res)
                if (c.Mac != null && overLimit.Contains(c.Mac) && overNotified.Add(c.Mac) && cfg.Notify)
                    tray.ShowBalloonTip(3000, AppInfo.Name, (cfg.Rule(c.Mac).Name.Length > 0 ? cfg.Rule(c.Mac).Name : c.Name) +
                        " has no internet: the hotspot allows " + cfg.MaxClients + (cfg.MaxClients == 1 ? " device." : " devices."), ToolTipIcon.Info);
        }

        // ---------- device list ----------
        void FillList()
        {
            List<DevView> items = new List<DevView>();
            foreach (ClientInfo c in clients)
            {
                DeviceRule r = cfg.Rule(c.Mac);
                DevView d = new DevView();
                d.Ip = c.Ip; d.Mac = c.Mac; d.Online = c.Online; d.Blocked = r.Blocked;
                d.Name = r.Name.Length > 0 ? r.Name : c.Name;
                DeviceStats s;
                stats.TryGetValue(c.Ip, out s);
                StringBuilder line = new StringBuilder(c.Ip);
                if (!c.Online) line.Append("  \u00B7  idle");
                if (s != null)
                {
                    if (s.RateDown >= 1000 || s.RateUp >= 1000) line.Append("  \u00B7  \u2193 ").Append(Ui.Speed(s.RateDown)).Append("  \u2191 ").Append(Ui.Speed(s.RateUp));
                    line.Append("  \u00B7  ").Append(Ui.Bytes(s.BytesDown + s.BytesUp));
                }
                d.Line = line.ToString();
                int down = r.DownKbps >= 0 ? r.DownKbps : cfg.DownKbps;
                if (r.Blocked) { d.Chip = "Blocked"; d.ChipActive = false; }
                else if (c.Mac != null && overLimit.Contains(c.Mac)) { d.Chip = "Over limit"; d.ChipActive = false; }
                else { d.Chip = Ui.Limit(down); d.ChipActive = down > 0; }
                items.Add(d);
            }
            bool run = engine.Running || demo;
            list.Empty = run
                ? "No devices yet.\nConnect to \u201C" + cfg.Ssid + "\u201D with the password above."
                : "Turn on the hotspot to share your internet.";
            list.SetItems(items);
            int n = items.Count;
            lblDevices.Text = "Connected devices" + (n > 0 ? "  (" + onlineSet.Count + ")" : "");
        }

        void ScanTick()
        {
            if (!engine.Running || scanBusy) return;
            engine.Retry();
            scanBusy = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<ClientInfo> res = null;
                try { res = engine.ScanClients(); } catch { }
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        scanBusy = false;
                        if (res != null && engine.Running) ShowClients(res);
                    }));
                }
                catch { scanBusy = false; }
            });
        }

        // A device counts as connected while it answers a ping OR moves data, and for 45 s after the last of
        // either: phones often ignore pings (sleeping screen, firewall), which made a working device show offline.
        readonly Dictionary<string, DateTime> activeAt = new Dictionary<string, DateTime>();   // by IP
        readonly HashSet<string> onlineNow = new HashSet<string>();

        void ShowClients(List<ClientInfo> res)
        {
            DateTime seenNow = DateTime.Now;
            foreach (ClientInfo c in res)
            {
                DeviceStats st;
                bool moving = stats.TryGetValue(c.Ip, out st) && (st.RateDown > 2000 || st.RateUp > 2000);
                if (c.Online || moving) activeAt[c.Ip] = seenNow;
                DateTime t;
                c.Online = activeAt.TryGetValue(c.Ip, out t) && (seenNow - t).TotalSeconds < 45;
                // in the log, so a phone dropping off can be matched with what happened at that moment
                bool was = onlineNow.Contains(c.Ip);
                if (c.Online && !was) { onlineNow.Add(c.Ip); engine.Log(seenNow.ToString("HH:mm:ss") + " device online: " + c.Ip); }
                else if (!c.Online && was) { onlineNow.Remove(c.Ip); engine.Log(seenNow.ToString("HH:mm:ss") + " device offline: " + c.Ip + " (no answer for 45 s)"); }
            }
            List<ClientInfo> fresh = new List<ClientInfo>();
            HashSet<string> now = new HashSet<string>();
            foreach (ClientInfo c in res)
            {
                if (c.Mac != null && c.Name != null && c.Name != "Resolving..." && c.Name != "Unknown device") knownNames[c.Mac] = c.Name;
                if (c.Online) { now.Add(c.Ip); if (!onlineSet.Contains(c.Ip)) fresh.Add(c); }
            }
            onlineSet.Clear();
            foreach (string ip in now) onlineSet.Add(ip);
            clients = res;
            Dictionary<string, string> map = new Dictionary<string, string>();
            foreach (ClientInfo c in res) if (c.Mac != null) map[c.Ip] = c.Mac;
            ipToMac = map;
            UpdateAdmission(res);
            PushRules();

            if (fresh.Count > 0 && cfg.Notify && (!Visible || WindowState == FormWindowState.Minimized))
            {
                string name = cfg.Rule(fresh[0].Mac).Name.Length > 0 ? cfg.Rule(fresh[0].Mac).Name : fresh[0].Name;
                tray.ShowBalloonTip(2500, AppInfo.Name, name + " connected" + (fresh.Count > 1 ? " and " + (fresh.Count - 1) + " more" : ""), ToolTipIcon.Info);
            }
            if (onlineSet.Count > 0) lastActive = DateTime.Now;
            RefreshState();
        }

        void RateTick()
        {
            if (!engine.Running) return;
            stats = engine.Shaper.Running ? engine.Shaper.Snapshot() : new Dictionary<string, DeviceStats>();
            CountUsage();
            sites.Flush();
            long total = 0;
            foreach (DeviceStats s in stats.Values) total += s.BytesDown + s.BytesUp;
            if (total != lastBytes) { lastBytes = total; lastActive = DateTime.Now; }

            if (cfg.AutoOffMin > 0 && (DateTime.Now - lastActive).TotalMinutes >= cfg.AutoOffMin)
            {
                Toggle();
                tray.ShowBalloonTip(3000, AppInfo.Name, "Hotspot turned off: no device for " + cfg.AutoOffMin + " minutes.", ToolTipIcon.Info);
                return;
            }
            RefreshState();
        }

        // Adds what each device used since the last second to the day's statistics.
        void CountUsage()
        {
            if (cfg.CountUsage)
                foreach (KeyValuePair<string, DeviceStats> kv in stats)
                {
                    string mac;
                    if (!ipToMac.TryGetValue(kv.Key, out mac)) continue;   // counted once the device is known
                    long[] last;
                    long d = kv.Value.BytesDown, u = kv.Value.BytesUp;
                    if (lastSnap.TryGetValue(kv.Key, out last) && d >= last[0] && u >= last[1]) { d -= last[0]; u -= last[1]; }
                    lastSnap[kv.Key] = new long[] { kv.Value.BytesDown, kv.Value.BytesUp };
                    usage.Add(mac, d, u);
                }
            if (++saveTick % 30 == 0) usage.Save();
            // what the limiter does, for the diagnostics log: every minute for the first 10 minutes, when it changed
            if (saveTick % 60 == 0 && saveTick <= 600 && engine.Shaper.Running)
            {
                string pr = engine.Shaper.Probe();
                if (pr != lastProbe) { engine.Log("Limiter: " + pr); lastProbe = pr; }
            }
        }

        // ---------- start / stop ----------
        void SaveFields()
        {
            if (txtSsid.Text.Trim().Length > 0) cfg.Ssid = txtSsid.Text.Trim();
            cfg.Pass = txtPass.Text;
            cfg.Save();
        }

        void Toggle()
        {
            if (busy || demo) return;
            busy = true;
            header.Reverse = engine.Running;   // turning off spins the other way
            header.SetBusy(true);
            miToggle.Enabled = false;
            RefreshState();
            try
            {
                if (engine.Running) DoStop(); else DoStart();
            }
            finally
            {
                busy = false;
                header.SetBusy(false);
                miToggle.Enabled = true;
                RefreshState();
            }
        }

        void DoStart()
        {
            SaveFields();
            lastError = null;
            if (cfg.Ssid.Length == 0) { Fail("Enter a WiFi name."); return; }
            if (cfg.Pass.Length < 8) { Fail("The password needs at least 8 characters."); return; }
            if (cfg.Modem.Length == 0) { Fail("Choose where the internet comes from."); return; }

            header.Status = "Turning on...";
            header.Sub = "Starting the hotspot on '" + cfg.Modem + "'";
            header.Invalidate();
            Application.DoEvents();

            string err = engine.Start(cfg.Ssid, cfg.Pass, cfg.Modem, cfg.Mode == 1, delegate { Application.DoEvents(); });
            if (err != null) { Fail(ShortError(err)); return; }

            engine.ShaperError = null;
            clients = new List<ClientInfo>();
            stats = new Dictionary<string, DeviceStats>();
            onlineSet.Clear();
            lastSnap.Clear(); admitted.Clear(); overLimit.Clear(); overNotified.Clear(); saveTick = 0; lastProbe = null; activeAt.Clear(); onlineNow.Clear();
            lastActive = DateTime.Now; lastBytes = 0;
            PushRules();
            if (!NeedShaper()) engine.Log("Speed limiter: off (no limit or block set)");   // on/failed is logged when it starts
            scanTimer.Start(); rateTimer.Start();
            ScanTick();
            if (!Visible) tray.ShowBalloonTip(2500, AppInfo.Name, "Hotspot '" + cfg.Ssid + "' is on.", ToolTipIcon.Info);
        }

        // At most two lines under the status (the whole message is in the diagnostics log).
        static string ShortError(string err)
        {
            string e = err ?? "";
            if (e.IndexOf("DeviceOff", StringComparison.OrdinalIgnoreCase) >= 0)
                return "Could not turn on: Wi-Fi is off. Turn it on, or use Wi-Fi Direct.";
            if (e.IndexOf("connection profile", StringComparison.OrdinalIgnoreCase) >= 0)
                return "Could not turn on: the internet source is not connected.";
            if (e.IndexOf("Wi-Fi Direct virtual adapter not found", StringComparison.OrdinalIgnoreCase) >= 0)
                return "Could not turn on: no Wi-Fi Direct adapter found.";
            if (e.IndexOf("Mobile Hotspot could not start", StringComparison.OrdinalIgnoreCase) >= 0)
                return "Could not turn on: Mobile Hotspot failed. Try Wi-Fi Direct.";
            int dot = e.IndexOf(". ");
            if (dot > 0) e = e.Substring(0, dot + 1);
            if (e.Length > 56) e = e.Substring(0, 55).TrimEnd() + "\u2026";
            return "Could not turn on: " + e;
        }

        void Fail(string msg)
        {
            lastError = msg;
            if (!Visible) tray.ShowBalloonTip(4000, AppInfo.Name, msg, ToolTipIcon.Warning);
        }

        // Turning off takes a few seconds (sharing is reset); the window stays responsive meanwhile.
        void DoStop()
        {
            scanTimer.Stop(); rateTimer.Stop();
            header.Status = "Turning off...";
            header.Sub = "";
            header.Invalidate();
            CountUsage(); usage.Save(); sites.Flush(true);
            using (ManualResetEvent done = new ManualResetEvent(false))
            {
                ThreadPool.QueueUserWorkItem(delegate { try { engine.Stop(); } catch { } finally { try { done.Set(); } catch { } } });
                while (!done.WaitOne(30)) Application.DoEvents();
            }
            lastSnap.Clear(); admitted.Clear(); overLimit.Clear(); overNotified.Clear();
            clients = new List<ClientInfo>();
            stats = new Dictionary<string, DeviceStats>();
            onlineSet.Clear();
        }

        // ---------- settings ----------
        void OpenSettings()
        {
            string limiter = !File.Exists(Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "WinDivert.dll"))
                ? "WinDivert.dll is missing next to the program: limits and blocking will not work."
                : engine.ShaperError != null ? "Speed limiter is off: " + engine.ShaperError
                : engine.Shaper.Running ? "Speed limiter is active."
                : "The speed limiter starts with the hotspot when a limit, a block or data counting is on.";
            using (SettingsForm f = new SettingsForm(cfg, limiter, knownNames, appIcon, usage, sites))
            {
                if (f.ShowDialog(this) == DialogResult.OK)
                {
                    Startup.Set(cfg.StartWithWindows);
                    if (f.ThemeChanged) { ApplyPalette(); ApplyTheme(); }
                }
                cfg.Save();
                PushRules();
                RefreshState();
            }
        }

        // ---------- demo (README picture) ----------
        void Demo()
        {
            cfg.Ssid = "MyHotspot"; txtSsid.Text = cfg.Ssid; cfg.Modem = "Cellular"; cfg.DownKbps = 2000; cfg.UpKbps = 2000;
            string[][] demoDevs = {
                new string[] { "192.168.137.24", "aa:bb:cc:00:00:01", "Galaxy-A52" },
                new string[] { "192.168.137.51", "aa:bb:cc:00:00:02", "Rahim-PC" },
                new string[] { "192.168.137.88", "aa:bb:cc:00:00:03", "iPhone" },
            };
            double[] rates = { 1950000, 1820000, 410000 };
            long[] bytes = { 182000000, 96500000, 12400000 };
            clients = new List<ClientInfo>();
            stats = new Dictionary<string, DeviceStats>();
            for (int i = 0; i < demoDevs.Length; i++)
            {
                ClientInfo c = new ClientInfo(); c.Ip = demoDevs[i][0]; c.Mac = demoDevs[i][1]; c.Name = demoDevs[i][2]; c.Online = true;
                clients.Add(c); onlineSet.Add(c.Ip);
                DeviceStats s = new DeviceStats(); s.RateDown = rates[i]; s.RateUp = rates[i] / 8; s.BytesDown = bytes[i]; s.BytesUp = bytes[i] / 10;
                stats[c.Ip] = s;
            }
            Settings demoCfg = cfg;
            demoCfg.Devices.Clear();
            demoCfg.Rule("aa:bb:cc:00:00:02").DownKbps = 0;
            RefreshState();
        }

        // Sample data for the CI pictures of the statistics and sites windows.
        void DemoReportWindow()
        {
            string[] macs = { "aa:bb:cc:00:00:01", "aa:bb:cc:00:00:02", "aa:bb:cc:00:00:03" };
            string[] names = { "Galaxy-A52", "Rahim-PC", "iPhone" };
            for (int i = 0; i < macs.Length; i++) knownNames[macs[i]] = names[i];
            if (DemoReport == 1)
            {
                usage.Add(macs[0], 1820000000, 96000000); usage.Add(macs[1], 950000000, 120000000); usage.Add(macs[2], 312000000, 40000000);
                using (StatsForm f = new StatsForm(usage, cfg, knownNames)) f.ShowDialog(this);
            }
            else
            {
                cfg.LogSites = true;
                Dictionary<string, string> map = new Dictionary<string, string>();
                map["192.168.137.24"] = macs[0]; map["192.168.137.51"] = macs[1]; map["192.168.137.88"] = macs[2];
                ipToMac = map;
                string[][] visits = {
                    new string[] { "192.168.137.24", "www.youtube.com", "" }, new string[] { "192.168.137.51", "github.com", "" },
                    new string[] { "192.168.137.88", "www.facebook.com", "b" }, new string[] { "192.168.137.24", "googleads.g.doubleclick.net", "b" },
                    new string[] { "192.168.137.51", "www.prothomalo.com", "" }, new string[] { "192.168.137.88", "web.whatsapp.com", "" },
                };
                foreach (string[] v in visits) sites.Add(v[0], v[1], v[2] == "b");
                sites.Flush();
                using (SitesForm f = new SitesForm(cfg, knownNames)) f.ShowDialog(this);
            }
        }

        // ---------- closing ----------
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting && cfg.CloseToTray && e.CloseReason == CloseReason.UserClosing && !demo)
            {
                e.Cancel = true;
                Hide();
                if (!trayHint)
                {
                    trayHint = true;
                    tray.ShowBalloonTip(2500, AppInfo.Name, "Still running in the system tray. Right-click the icon to exit.", ToolTipIcon.Info);
                }
                return;
            }
            // Exit while the hotspot is on: show it turning off (same as the power button), then close.
            if (engine.Running && !demo)
            {
                if (stopping) { e.Cancel = true; return; }   // a second Exit while turning off
                stopping = true;
                busy = true;
                header.Reverse = true;
                header.SetBusy(true);
                miToggle.Enabled = miExit.Enabled = false;
                try { tray.Text = AppInfo.Name + " - turning off..."; } catch { }
                try { DoStop(); } catch { }
                header.SetBusy(false);
                busy = false;
            }
            base.OnFormClosing(e);
        }

        bool stopping;
        string lastProbe;

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (!demo) { try { SaveFields(); } catch { } }
            try { scanTimer.Stop(); rateTimer.Stop(); } catch { }
            try { usage.Save(); sites.Flush(true); } catch { }
            try { if (engine.Running) engine.Stop(); } catch { }
            try { tray.Visible = false; tray.Dispose(); } catch { }
            base.OnFormClosed(e);
        }
    }

    class BufferedPanel : Panel
    {
        public BufferedPanel() { DoubleBuffered = true; ResizeRedraw = true; }
    }

    // Start with Windows through a scheduled task: runs elevated at sign-in without a UAC prompt,
    // also on battery and without the 72-hour limit of a plain "schtasks /Create".
    static class Startup
    {
        const string TaskName = "ModemHotspot";

        static int Run(string args, out string output)
        {
            output = "";
            try
            {
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo("schtasks.exe", args);
                psi.UseShellExecute = false; psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
                using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi))
                {
                    output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                    p.WaitForExit(15000);
                    return p.ExitCode;
                }
            }
            catch (Exception ex) { output = ex.Message; return -1; }
        }

        public static void Set(bool on)
        {
            string o;
            if (!on) { Run("/Delete /TN " + TaskName + " /F", out o); return; }
            string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
            string esc = System.Security.SecurityElement.Escape(user);
            string xml = "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n"
                + "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n"
                + "  <RegistrationInfo><Description>Starts Modem Hotspot at sign-in</Description></RegistrationInfo>\r\n"
                + "  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + esc + "</UserId></LogonTrigger></Triggers>\r\n"
                + "  <Principals><Principal id=\"Author\"><UserId>" + esc + "</UserId>"
                + "<LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n"
                + "  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>"
                + "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>"
                + "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>7</Priority></Settings>\r\n"
                + "  <Actions Context=\"Author\"><Exec><Command>" + System.Security.SecurityElement.Escape(Application.ExecutablePath)
                + "</Command><Arguments>--autostart</Arguments></Exec></Actions>\r\n"
                + "</Task>\r\n";
            string file = Path.Combine(Path.GetTempPath(), "ModemHotspot-task.xml");
            try
            {
                File.WriteAllText(file, xml, Encoding.Unicode);
                Run("/Create /TN " + TaskName + " /XML \"" + file + "\" /F", out o);
            }
            catch { }
            finally { try { File.Delete(file); } catch { } }
        }
    }
}
