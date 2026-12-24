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

        public SettingsForm(Settings cfg, string limiterStatus, Dictionary<string, string> knownNames, Icon icon, UsageStore usage, SiteLog sites)
        {
            this.cfg = cfg;
            this.knownNames = knownNames;
            Text = "Settings";
            if (icon != null) Icon = icon;
            int w = Ui.S(780);
            ClientSize = new Size(w, Ui.S(600));
            int x = Ui.S(20), cw = Ui.S(350), y = Ui.S(14);
            int x2 = x + cw + Ui.S(40), y2 = Ui.S(14);

            // ----- left column -----
            y = Head("Startup", x, y);
            chkWindows = Check("Start with Windows", cfg.StartWithWindows, x, ref y);
            chkMinimized = Check("Start hidden in the tray when Windows starts", cfg.StartMinimized, x + Ui.S(20), ref y);
            chkAuto = Check("Turn on the hotspot when the app opens", cfg.AutoStart, x, ref y);
            chkWindows.CheckedChanged += delegate { chkMinimized.Enabled = chkWindows.Checked; };
            chkMinimized.Enabled = chkWindows.Checked;

            y = Head("Window", x, y + Ui.S(8));
            chkTray = Check("Keep running in the tray when the window is closed", cfg.CloseToTray, x, ref y);
            chkNotify = Check("Show a message when a device connects", cfg.Notify, x, ref y);
            cmbTheme = Combo("Theme", new string[] { "Follow Windows", "Light", "Dark" }, cfg.Theme, x, ref y, cw);

            y = Head("Hotspot", x, y + Ui.S(8));
            cmbMode = Combo("Hotspot type", new string[] { "Wi-Fi Direct", "Mobile Hotspot" }, cfg.Mode, x, ref y, cw);
            Note("Wi-Fi Direct also works with USB modems. Mobile Hotspot is Windows' own (up to 8 devices).", x, ref y, cw);

            y = Head("Speed limit for each device", x, y + Ui.S(4));
            cmbDown = LimitCombo("Download", cfg.DownKbps, x, ref y, cw);
            cmbUp = LimitCombo("Upload", cfg.UpKbps, x, ref y, cw);
            Note(limiterStatus, x, ref y, cw);

            y = Head("Power saving", x, y + Ui.S(4));
            string[] offs = new string[OffMinutes.Length];
            int offIdx = 0;
            for (int i = 0; i < OffMinutes.Length; i++)
            {
                offs[i] = OffMinutes[i] == 0 ? "Never" : "After " + OffMinutes[i] + " minutes";
                if (OffMinutes[i] == cfg.AutoOffMin) offIdx = i;
            }
            cmbOff = Combo("Turn off when no device is connected", offs, offIdx, x, ref y, cw);

            // ----- right column -----
            y2 = Head("Protection", x2, y2);
            chkAds = Check("Block ads (on every connected device)", cfg.AdBlock, x2, ref y2);
            chkSocial = Check("Block social networks (Facebook, TikTok, Instagram...)", cfg.BlockSocial, x2, ref y2);
            string[] maxNames = new string[MaxDevices.Length];
            int maxIdx = 0;
            for (int i = 0; i < MaxDevices.Length; i++)
            {
                maxNames[i] = MaxDevices[i] == 0 ? "No limit" : MaxDevices[i] + (MaxDevices[i] == 1 ? " device" : " devices");
                if (MaxDevices[i] == cfg.MaxClients) maxIdx = i;
            }
            cmbMax = Combo("Maximum devices with internet", maxNames, maxIdx, x2, ref y2, cw);

            y2 = Head("Statistics and logs", x2, y2 + Ui.S(8));
            chkUsage = Check("Count the data each device uses", cfg.CountUsage, x2, ref y2);
            chkSites = Check("Keep a list of sites visited by each device", cfg.LogSites, x2, ref y2);
            Button bStats = new Button(); bStats.Text = "Usage statistics"; bStats.SetBounds(x2, y2 + Ui.S(2), Ui.S(140), Ui.S(28));
            Button bSites = new Button(); bSites.Text = "Sites visited"; bSites.SetBounds(x2 + Ui.S(148), y2 + Ui.S(2), Ui.S(120), Ui.S(28));
            bStats.Click += delegate { using (StatsForm f = new StatsForm(usage, cfg, knownNames)) f.ShowDialog(this); };
            bSites.Click += delegate { sites.Flush(); using (SitesForm f = new SitesForm(cfg, knownNames)) f.ShowDialog(this); };
            Controls.Add(bStats); Controls.Add(bSites);
            y2 += Ui.S(38);

            y2 = Head("Saved devices (blocked, renamed or with their own limit)", x2, y2 + Ui.S(8));
            lstDevices = new ListBox();
            lstDevices.SetBounds(x2, y2, cw, Ui.S(110));
            lstDevices.IntegralHeight = false;
            Controls.Add(lstDevices);
            y2 += Ui.S(116);
            Button unblock = new Button(); unblock.Text = "Unblock"; unblock.SetBounds(x2, y2, Ui.S(96), Ui.S(28));
            Button forget = new Button(); forget.Text = "Forget"; forget.SetBounds(x2 + Ui.S(104), y2, Ui.S(96), Ui.S(28));
            unblock.Click += delegate { EditSelected(false); };
            forget.Click += delegate { EditSelected(true); };
            Controls.Add(unblock); Controls.Add(forget);
            FillDevices();

            ClientSize = new Size(w, Math.Max(y, y2 + Ui.S(28)) + Ui.S(70));

            LinkLabel about = new LinkLabel(); about.Text = "About"; about.AutoSize = true;
            about.Location = new Point(x, ClientSize.Height - Ui.S(38));
            about.LinkClicked += delegate { using (AboutForm f = new AboutForm(Icon)) f.ShowDialog(this); };
            Controls.Add(about);
            LinkLabel diag = new LinkLabel(); diag.Text = "Diagnostics log"; diag.AutoSize = true;
            diag.Location = new Point(x + Ui.S(60), ClientSize.Height - Ui.S(38));
            diag.LinkClicked += delegate
            {
                if (System.IO.File.Exists(HotspotEngine.LogPath)) System.Diagnostics.Process.Start("notepad.exe", "\"" + HotspotEngine.LogPath + "\"");
                else MessageBox.Show(this, "No log yet. Turn the hotspot on once.", AppInfo.Name);
            };
            Controls.Add(diag);

            Button save = new Button(); save.Text = "Save"; save.Tag = "primary";
            save.SetBounds(w - x - Ui.S(176), ClientSize.Height - Ui.S(46), Ui.S(84), Ui.S(32));
            save.Click += delegate { SaveAndClose(); };
            Button cancel = new Button(); cancel.Text = "Cancel"; cancel.DialogResult = DialogResult.Cancel;
            cancel.SetBounds(w - x - Ui.S(84), ClientSize.Height - Ui.S(46), Ui.S(84), Ui.S(32));
            Controls.Add(save); Controls.Add(cancel);
            AcceptButton = save; CancelButton = cancel;
            Style(this);
        }

        int Head(string text, int x, int y)
        {
            Label l = new Label(); l.Text = text; l.Tag = "head"; l.AutoSize = true;
            l.Font = new Font("Segoe UI Semibold", 9.75f);
            l.Location = new Point(x, y);
            Controls.Add(l);
            return y + Ui.S(26);
        }

        CheckBox Check(string text, bool value, int x, ref int y)
        {
            CheckBox c = new CheckBox(); c.Text = text; c.Checked = value; c.AutoSize = true;
            c.Location = new Point(x, y);
            Controls.Add(c);
            y += Ui.S(26);
            return c;
        }

        ComboBox Combo(string label, string[] items, int index, int x, ref int y, int cw)
        {
            Label l = new Label(); l.Text = label; l.AutoSize = true; l.Location = new Point(x, y + Ui.S(4));
            Controls.Add(l);
            ComboBox c = new ComboBox(); c.DropDownStyle = ComboBoxStyle.DropDownList;
            c.Items.AddRange(items);
            c.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, index));
            c.SetBounds(x + cw - Ui.S(170), y, Ui.S(170), Ui.S(26));
            Controls.Add(c);
            y += Ui.S(32);
            return c;
        }

        ComboBox LimitCombo(string label, int kbps, int x, ref int y, int cw)
        {
            List<int> vals = new List<int>();
            vals.Add(0);
            vals.AddRange(Ui.LimitPresets);
            if (kbps > 0 && !vals.Contains(kbps)) { vals.Add(kbps); vals.Sort(); }
            string[] names = new string[vals.Count];
            for (int i = 0; i < vals.Count; i++) names[i] = Ui.Limit(vals[i]);
            ComboBox c = Combo(label, names, vals.IndexOf(Math.Max(0, kbps)), x, ref y, cw);
            c.Tag = vals;
            return c;
        }

        static int LimitOf(ComboBox c)
        {
            List<int> vals = (List<int>)c.Tag;
            return c.SelectedIndex < 0 ? 0 : vals[c.SelectedIndex];
        }

        void Note(string text, int x, ref int y, int cw)
        {
            if (string.IsNullOrEmpty(text)) return;
            Label l = new Label(); l.Text = text; l.Tag = "sub";
            l.SetBounds(x, y, cw, Ui.S(34));
            Controls.Add(l);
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
