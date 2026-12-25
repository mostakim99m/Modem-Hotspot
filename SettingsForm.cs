using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace ModemHotspot
{
    class SettingsForm : ThemedForm
    {
        readonly Settings cfg;
        readonly CheckBox chkWindows, chkMinimized, chkAuto, chkTray, chkNotify;
        readonly CheckBox chkAds, chkSocial, chkUsage, chkSites;
        readonly ComboBox cmbTheme, cmbDown, cmbUp, cmbOff, cmbMode, cmbMax;
        readonly ListBox lstDevices;
        readonly List<string> deviceKeys = new List<string>();
        readonly Dictionary<string, string> knownNames;
        static readonly int[] OffMinutes = { 0, 5, 10, 15, 30, 60 };
        static readonly int[] MaxDevices = { 0, 1, 2, 3, 4, 5, 6, 8, 10, 15, 20 };

        public bool ThemeChanged;

        Control host;   // where the helpers below put their controls (the page being built)
        readonly List<Panel> pages = new List<Panel>();
        readonly List<Label> tabs = new List<Label>();
        Panel tabBar;

        public SettingsForm(Settings cfg, string limiterStatus, Dictionary<string, string> knownNames, Icon icon, UsageStore usage, SiteLog sites)
        {
            this.cfg = cfg;
            this.knownNames = knownNames;
            Text = "Settings";
            if (icon != null) Icon = icon;
            int w = Ui.S(440), x = Ui.S(20), cw = w - 2 * x;
            int top = Ui.S(52);
            string[] tabNames = { "General", "Hotspot", "Protection", "Devices", "About" };

            // tab strip: page names, the selected one in the accent colour with a bar under it
            int tx = x;
            for (int i = 0; i < tabNames.Length; i++)
            {
                Label t = new Label(); t.Text = tabNames[i]; t.AutoSize = true; t.Cursor = Cursors.Hand;
                t.Font = new Font("Segoe UI Semibold", 10f);
                t.Location = new Point(tx, Ui.S(16));
                int idx = i;
                t.Click += delegate { ShowPage(idx); };
                Controls.Add(t); tabs.Add(t);
                tx += TextRenderer.MeasureText(tabNames[i], t.Font).Width + Ui.S(14);
            }
            tabBar = new Panel(); tabBar.Height = Ui.S(3);
            Controls.Add(tabBar);
            Panel line = new Panel(); line.SetBounds(0, top - Ui.S(8), w, 1); line.Tag = "line";
            Controls.Add(line);

            int[] heights = new int[tabNames.Length];
            int y;

            // ----- General -----
            host = NewPage(top, w);
            y = Ui.S(4);
            y = Head("Startup", x, y);
            chkWindows = Check("Start with Windows", cfg.StartWithWindows, x, ref y);
            chkMinimized = Check("Start hidden in the tray", cfg.StartMinimized, x + Ui.S(20), ref y);
            chkAuto = Check("Turn on the hotspot when the app opens", cfg.AutoStart, x, ref y);
            chkWindows.CheckedChanged += delegate { chkMinimized.Enabled = chkWindows.Checked; };
            chkMinimized.Enabled = chkWindows.Checked;
            y = Head("Window", x, y + Ui.S(8));
            chkTray = Check("Keep running in the tray when closed", cfg.CloseToTray, x, ref y);
            chkNotify = Check("Show a message when a device connects", cfg.Notify, x, ref y);
            cmbTheme = Combo("Theme", new string[] { "Follow Windows", "Light", "Dark" }, cfg.Theme, x, ref y, cw);
            y = Head("Power saving", x, y + Ui.S(8));
            string[] offs = new string[OffMinutes.Length];
            int offIdx = 0;
            for (int i = 0; i < OffMinutes.Length; i++)
            {
                offs[i] = OffMinutes[i] == 0 ? "Never" : "After " + OffMinutes[i] + " minutes";
                if (OffMinutes[i] == cfg.AutoOffMin) offIdx = i;
            }
            cmbOff = Combo("Turn off with no devices", offs, offIdx, x, ref y, cw);
            heights[0] = y;

            // ----- Hotspot -----
            host = NewPage(top, w);
            y = Ui.S(4);
            y = Head("Hotspot", x, y);
            cmbMode = Combo("Hotspot type", new string[] { "Wi-Fi Direct", "Mobile Hotspot" }, cfg.Mode, x, ref y, cw);
            Note("Wi-Fi Direct also works with USB modems. Mobile Hotspot is Windows' own (up to 8 devices).", x, ref y, cw);
            string[] maxNames = new string[MaxDevices.Length];
            int maxIdx = 0;
            for (int i = 0; i < MaxDevices.Length; i++)
            {
                maxNames[i] = MaxDevices[i] == 0 ? "No limit" : MaxDevices[i] + (MaxDevices[i] == 1 ? " device" : " devices");
                if (MaxDevices[i] == cfg.MaxClients) maxIdx = i;
            }
            cmbMax = Combo("Maximum devices", maxNames, maxIdx, x, ref y, cw);
            y = Head("Speed limit for each device", x, y + Ui.S(8));
            cmbDown = LimitCombo("Download", cfg.DownKbps, x, ref y, cw);
            cmbUp = LimitCombo("Upload", cfg.UpKbps, x, ref y, cw);
            Note(limiterStatus, x, ref y, cw);
            heights[1] = y;

            // ----- Protection -----
            host = NewPage(top, w);
            y = Ui.S(4);
            y = Head("Protection", x, y);
            chkAds = Check("Block ads on every device", cfg.AdBlock, x, ref y);
            chkSocial = Check("Block social networks (Facebook, TikTok...)", cfg.BlockSocial, x, ref y);
            y = Head("Statistics and logs", x, y + Ui.S(8));
            chkUsage = Check("Count the data each device uses", cfg.CountUsage, x, ref y);
            chkSites = Check("Keep a list of sites visited", cfg.LogSites, x, ref y);
            Button bStats = new Button(); bStats.Text = "Usage statistics"; bStats.SetBounds(x, y + Ui.S(4), Ui.S(140), Ui.S(30));
            Button bSites = new Button(); bSites.Text = "Sites visited"; bSites.SetBounds(x + Ui.S(148), y + Ui.S(4), Ui.S(120), Ui.S(30));
            bStats.Click += delegate { using (StatsForm f = new StatsForm(usage, cfg, knownNames)) f.ShowDialog(this); };
            bSites.Click += delegate { sites.Flush(true); using (SitesForm f = new SitesForm(cfg, knownNames)) f.ShowDialog(this); };
            host.Controls.Add(bStats); host.Controls.Add(bSites);
            y += Ui.S(42);
            heights[2] = y;

            // ----- Devices -----
            host = NewPage(top, w);
            y = Ui.S(4);
            y = Head("Saved devices", x, y);
            Note("Devices you blocked, renamed or gave their own limit.", x, ref y, cw);
            lstDevices = new ListBox();
            lstDevices.SetBounds(x, y, cw, Ui.S(150));
            lstDevices.IntegralHeight = false;
            host.Controls.Add(lstDevices);
            y += Ui.S(158);
            Button unblock = new Button(); unblock.Text = "Unblock"; unblock.SetBounds(x, y, Ui.S(96), Ui.S(30));
            Button forget = new Button(); forget.Text = "Forget"; forget.SetBounds(x + Ui.S(104), y, Ui.S(96), Ui.S(30));
            unblock.Click += delegate { EditSelected(false); };
            forget.Click += delegate { EditSelected(true); };
            host.Controls.Add(unblock); host.Controls.Add(forget);
            y += Ui.S(38);
            heights[3] = y;
            FillDevices();

            // ----- About -----
            host = NewPage(top, w);
            y = Ui.S(8);
            if (icon != null)
            {
                PictureBox pb = new PictureBox();
                pb.SetBounds(x, y, Ui.S(48), Ui.S(48));
                pb.SizeMode = PictureBoxSizeMode.Zoom;
                pb.Image = new Icon(icon, 48, 48).ToBitmap();
                host.Controls.Add(pb);
            }
            Label an = new Label(); an.Text = AppInfo.Name; an.Font = new Font("Segoe UI Semibold", 14f);
            an.AutoSize = true; an.Location = new Point(x + Ui.S(62), y - Ui.S(2));
            Label av = new Label(); av.Text = "Version " + AppInfo.Version; av.Tag = "sub"; av.AutoSize = true;
            av.Location = new Point(x + Ui.S(64), y + Ui.S(28));
            host.Controls.Add(an); host.Controls.Add(av);
            y += Ui.S(64);
            Label ad = new Label();
            ad.Text = "Share your USB modem, mobile broadband or LAN internet as a WiFi hotspot. " +
                      "Shows connected devices with their speed and data, with speed limits and blocking per device.";
            ad.SetBounds(x, y, cw, Ui.S(58));
            host.Controls.Add(ad);
            y += Ui.S(62);
            Label adev = new Label(); adev.Text = "Developed by " + AppInfo.Developer; adev.Tag = "head";
            adev.Font = new Font("Segoe UI Semibold", 10.5f); adev.AutoSize = true; adev.Location = new Point(x, y);
            host.Controls.Add(adev);
            y += Ui.S(28);
            Note("Speed limits use WinDivert (LGPL v3).", x, ref y, cw);
            // the log of the last hotspot session, for finding problems
            LinkLabel diag = new LinkLabel(); diag.Text = "Diagnostics log"; diag.AutoSize = true;
            diag.Location = new Point(x, y);
            diag.LinkClicked += delegate
            {
                if (System.IO.File.Exists(HotspotEngine.LogPath)) System.Diagnostics.Process.Start("notepad.exe", "\"" + HotspotEngine.LogPath + "\"");
                else MessageForm.Tell(this, "No log yet. Turn the hotspot on once.");
            };
            host.Controls.Add(diag);
            y += Ui.S(26);
            heights[4] = y;

            int pageH = 0;
            foreach (int h in heights) pageH = Math.Max(pageH, h);
            foreach (Panel pg in pages) pg.Height = pageH;
            host = this;
            ClientSize = new Size(w, top + pageH + Ui.S(64));


            Button save = new Button(); save.Text = "Save"; save.Tag = "primary";
            save.SetBounds(w - x - Ui.S(168), ClientSize.Height - Ui.S(46), Ui.S(80), Ui.S(32));
            save.Click += delegate { SaveAndClose(); };
            Button cancel = new Button(); cancel.Text = "Cancel"; cancel.DialogResult = DialogResult.Cancel;
            cancel.SetBounds(w - x - Ui.S(80), ClientSize.Height - Ui.S(46), Ui.S(80), Ui.S(32));
            Controls.Add(save); Controls.Add(cancel);
            AcceptButton = save; CancelButton = cancel;
            Style(this);
            line.BackColor = Pal.Border;
            tabBar.BackColor = Pal.Accent;
            ShowPage(0);
        }

        Panel NewPage(int top, int w)
        {
            Panel p = new Panel(); p.SetBounds(0, top, w, Ui.S(400));
            Controls.Add(p); pages.Add(p);
            return p;
        }

        void ShowPage(int i)
        {
            for (int k = 0; k < pages.Count; k++)
            {
                pages[k].Visible = k == i;
                tabs[k].ForeColor = k == i ? Pal.Accent : Pal.Sub;
            }
            Label t = tabs[i];
            tabBar.SetBounds(t.Left, t.Bottom + Ui.S(4), t.Width, Ui.S(3));
            tabBar.BringToFront();
        }

        int Head(string text, int x, int y)
        {
            Label l = new Label(); l.Text = text; l.Tag = "head"; l.AutoSize = true;
            l.Font = new Font("Segoe UI Semibold", 9.75f);
            l.Location = new Point(x, y);
            host.Controls.Add(l);
            return y + Ui.S(26);
        }

        CheckBox Check(string text, bool value, int x, ref int y)
        {
            CheckBox c = new FlatCheck(); c.Text = text; c.Checked = value; c.AutoSize = true;
            c.Location = new Point(x, y);
            host.Controls.Add(c);
            y += Ui.S(26);
            return c;
        }

        ComboBox Combo(string label, string[] items, int index, int x, ref int y, int cw)
        {
            Label l = new Label(); l.Text = label; l.AutoSize = true; l.Location = new Point(x, y + Ui.S(4));
            host.Controls.Add(l);
            ComboBox c = new ComboBox(); c.DropDownStyle = ComboBoxStyle.DropDownList;
            c.Items.AddRange(items);
            c.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, index));
            c.SetBounds(x + cw - Ui.S(170), y, Ui.S(170), Ui.S(26));
            host.Controls.Add(c);
            y += Ui.S(32);
            return c;
        }

        ComboBox LimitCombo(string label, int kbps, int x, ref int y, int cw)
        {
            List<int> vals = new List<int>();
            vals.Add(0);
            vals.AddRange(Ui.LimitPresets);
            if (kbps > 0 && !vals.Contains(kbps)) { vals.Add(kbps); vals.Sort(); }
            string[] names = new string[vals.Count + 1];
            for (int i = 0; i < vals.Count; i++) names[i] = Ui.Limit(vals[i]);
            names[vals.Count] = "Custom...";
            ComboBox c = Combo(label, names, vals.IndexOf(Math.Max(0, kbps)), x, ref y, cw);
            c.Tag = vals;
            int last = c.SelectedIndex;
            bool busy = false;
            c.SelectedIndexChanged += delegate
            {
                if (busy) return;
                if (c.SelectedIndex != vals.Count) { last = c.SelectedIndex; return; }
                busy = true;
                int now = last >= 0 && last < vals.Count ? vals[last] : 0;
                string sv = PromptForm.Ask(this, "Speed limit", label + " limit in Mbps (for example 1.5):", now > 0 ? (now / 1000.0).ToString("0.###") : "");
                double mb;
                int pick = last;
                if (sv != null && double.TryParse(sv.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out mb) && mb >= 0 && mb <= 1000)
                {
                    int k = (int)Math.Round(mb * 1000);
                    if (!vals.Contains(k))
                    {
                        vals.Add(k); vals.Sort();
                        c.Items.Insert(vals.IndexOf(k), Ui.Limit(k));
                    }
                    pick = vals.IndexOf(k);
                }
                c.SelectedIndex = pick;
                last = pick;
                busy = false;
            };
            return c;
        }

        static int LimitOf(ComboBox c)
        {
            List<int> vals = (List<int>)c.Tag;
            return c.SelectedIndex < 0 || c.SelectedIndex >= vals.Count ? 0 : vals[c.SelectedIndex];
        }

        void Note(string text, int x, ref int y, int cw)
        {
            if (string.IsNullOrEmpty(text)) return;
            Label l = new Label(); l.Text = text; l.Tag = "sub";
            l.SetBounds(x, y, cw, Ui.S(34));
            host.Controls.Add(l);
            y += Ui.S(36);
        }

        void FillDevices()
        {
            lstDevices.Items.Clear(); deviceKeys.Clear();
            foreach (KeyValuePair<string, DeviceRule> kv in cfg.Devices)
            {
                DeviceRule r = kv.Value;
                if (r.DownKbps < 0 && r.UpKbps < 0 && !r.Blocked && r.Name.Length == 0) continue;
                string name = r.Name;
                string known;
                if (name.Length == 0 && knownNames.TryGetValue(kv.Key, out known)) name = known;
                if (name.Length == 0) name = "Device";
                List<string> parts = new List<string>();
                if (r.Blocked) parts.Add("blocked");
                if (r.DownKbps >= 0) parts.Add("down " + Ui.Limit(r.DownKbps));
                if (r.UpKbps >= 0) parts.Add("up " + Ui.Limit(r.UpKbps));
                lstDevices.Items.Add(name + "  (" + kv.Key + ")" + (parts.Count > 0 ? "  -  " + string.Join(", ", parts.ToArray()) : ""));
                deviceKeys.Add(kv.Key);
            }
            if (lstDevices.Items.Count == 0) lstDevices.Items.Add("No saved devices.");
        }

        void EditSelected(bool forget)
        {
            int i = lstDevices.SelectedIndex;
            if (i < 0 || i >= deviceKeys.Count) return;
            if (forget) cfg.Devices.Remove(deviceKeys[i]);
            else cfg.Rule(deviceKeys[i]).Blocked = false;
            FillDevices();
        }

        void SaveAndClose()
        {
            cfg.StartWithWindows = chkWindows.Checked;
            cfg.StartMinimized = chkMinimized.Checked;
            cfg.AutoStart = chkAuto.Checked;
            cfg.CloseToTray = chkTray.Checked;
            cfg.Notify = chkNotify.Checked;
            ThemeChanged = cfg.Theme != cmbTheme.SelectedIndex;
            cfg.Theme = cmbTheme.SelectedIndex;
            cfg.DownKbps = LimitOf(cmbDown);
            cfg.UpKbps = LimitOf(cmbUp);
            cfg.AutoOffMin = OffMinutes[Math.Max(0, cmbOff.SelectedIndex)];
            cfg.Mode = cmbMode.SelectedIndex == 1 ? 1 : 0;
            cfg.AdBlock = chkAds.Checked;
            cfg.BlockSocial = chkSocial.Checked;
            cfg.MaxClients = MaxDevices[Math.Max(0, cmbMax.SelectedIndex)];
            cfg.CountUsage = chkUsage.Checked;
            cfg.LogSites = chkSites.Checked;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
