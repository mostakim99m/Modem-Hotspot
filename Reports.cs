using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ModemHotspot
{
    static class Names
    {
        public const string Unknown = "Unknown device";

        // Name shown for a device: the one given by the owner, else the one found on the network.
        public static string Of(Settings cfg, Dictionary<string, string> known, string mac)
        {
            if (string.IsNullOrEmpty(mac)) return Unknown;
            DeviceRule r;
            if (cfg.Devices.TryGetValue(mac, out r) && r.Name.Length > 0) return r.Name;
            string n;
            if (known.TryGetValue(mac, out n) && n.Length > 0 && n != "Resolving...") return n;
            return Unknown;
        }

        public static ListView List(Control parent, Rectangle bounds, params object[] columns)
        {
            ListView lv = new ListView();
            lv.View = View.Details; lv.FullRowSelect = true; lv.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            lv.BorderStyle = BorderStyle.FixedSingle;
            lv.BackColor = Pal.Input; lv.ForeColor = Pal.Text;
            lv.Bounds = bounds;
            for (int i = 0; i + 1 < columns.Length; i += 2)
            {
                ColumnHeader h = lv.Columns.Add((string)columns[i], Ui.S((int)columns[i + 1]));
                if (i > 0 && ((string)columns[i]).StartsWith(" ")) h.TextAlign = HorizontalAlignment.Right;
            }
            // Column headers in the app's colours (Windows draws them white even in dark mode).
            lv.OwnerDraw = true;
            lv.DrawColumnHeader += delegate(object o, DrawListViewColumnHeaderEventArgs e)
            {
                using (SolidBrush b = new SolidBrush(Pal.Card)) e.Graphics.FillRectangle(b, e.Bounds);
                using (Pen p = new Pen(Pal.Border))
                {
                    e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                    if (e.ColumnIndex < lv.Columns.Count - 1) using (Pen gp = new Pen(Pal.Grid)) e.Graphics.DrawLine(gp, e.Bounds.Right - 2, e.Bounds.Top, e.Bounds.Right - 2, e.Bounds.Bottom);
                }
                TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                    (e.Header.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
                Rectangle r = new Rectangle(e.Bounds.X + Ui.S(6), e.Bounds.Y, e.Bounds.Width - Ui.S(12), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, e.Header.Text.Trim(), lv.Font, r, Pal.Sub, f);
            };
            // Rows drawn by the app too: Windows' hover highlight turns the text black in the dark theme.
            // The row itself: only the part right of the last column (the cells paint themselves). Filling the
            // whole row here wiped the cells when Windows repainted just the row under the mouse.
            lv.DrawItem += delegate(object o, DrawListViewItemEventArgs e)
            {
                int cols = 0;
                foreach (ColumnHeader c in lv.Columns) cols += c.Width;
                Rectangle rest = new Rectangle(e.Bounds.X + cols, e.Bounds.Y, Math.Max(0, e.Bounds.Width - cols), e.Bounds.Height);
                if (rest.Width > 0) using (SolidBrush b = new SolidBrush(e.Item.Selected ? Pal.ListSelect : Pal.Input)) e.Graphics.FillRectangle(b, rest);
            };
            // and the row under the mouse is repainted whole, cells included
            ListViewItem hot = null;
            lv.MouseMove += delegate(object o, MouseEventArgs e)
            {
                ListViewItem it = lv.GetItemAt(e.X, e.Y);
                if (it == hot) return;
                if (hot != null && hot.ListView == lv) lv.Invalidate(hot.Bounds);
                if (it != null) lv.Invalidate(it.Bounds);
                hot = it;
            };
            lv.MouseLeave += delegate { if (hot != null && hot.ListView == lv) lv.Invalidate(hot.Bounds); hot = null; };
            lv.DrawSubItem += delegate(object o, DrawListViewSubItemEventArgs e)
            {
                Rectangle b = e.Bounds;
                if (e.ColumnIndex == 0) b.Width = lv.Columns[0].Width;
                using (SolidBrush br = new SolidBrush(e.Item.Selected ? Pal.ListSelect : Pal.Input)) e.Graphics.FillRectangle(br, b);
                HorizontalAlignment al = lv.Columns[e.ColumnIndex].TextAlign;
                TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                    (al == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
                Rectangle r = new Rectangle(b.X + Ui.S(6), b.Y, b.Width - Ui.S(12), b.Height);
                Color c = e.Item.Selected ? Pal.Text : e.Item.ForeColor;
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, lv.Font, r, c, f);
                // the same column lines as the header
                if (e.ColumnIndex < lv.Columns.Count - 1)
                    using (Pen p = new Pen(Pal.Grid)) e.Graphics.DrawLine(p, b.Right - 2, b.Top, b.Right - 2, b.Bottom);   // same x as Windows' lines under the rows
            };
            // dark scroll bars and the header area right of the last column
            lv.HandleCreated += delegate
            {
                if (!Pal.Dark) return;
                try
                {
                    SetWindowTheme(lv.Handle, "DarkMode_Explorer", null);
                    IntPtr header = SendMessage(lv.Handle, 0x101F, IntPtr.Zero, IntPtr.Zero);   // LVM_GETHEADER
                    if (header != IntPtr.Zero) SetWindowTheme(header, "DarkMode_ItemsView", null);
                }
                catch { }
            };
            // the last column reaches the right edge: no empty column after it
            lv.Resize += delegate { FitLast(lv); };
            lv.HandleCreated += delegate { FitLast(lv); };
            parent.Controls.Add(lv);
            return lv;
        }

        public static void FitLast(ListView lv)
        {
            if (lv.Columns.Count == 0 || !lv.IsHandleCreated) return;
            int used = 0;
            for (int i = 0; i < lv.Columns.Count - 1; i++) used += lv.Columns[i].Width;
            int w = lv.ClientSize.Width - used;
            ColumnHeader last = lv.Columns[lv.Columns.Count - 1];
            if (w > Ui.S(40) && last.Width != w) last.Width = w;
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    }

    // Data used per device: today, yesterday, last 7 days, this month, last month, this year.
    class StatsForm : ThemedForm
    {
        readonly UsageStore usage;
        readonly Settings cfg;
        readonly Dictionary<string, string> known;
        readonly ComboBox cmbPeriod;
        readonly ListView lv;
        readonly Label lblTotal;
        static readonly string[] Periods = { "Today", "Yesterday", "Last 7 days", "This month", "Last month", "This year" };

        public StatsForm(UsageStore usage, Settings cfg, Dictionary<string, string> known)
        {
            this.usage = usage; this.cfg = cfg; this.known = known;
            Text = "Usage statistics";
            int w = Ui.S(600);
            ClientSize = new Size(w, Ui.S(440));
            int x = Ui.S(16);

            Label l = new Label(); l.Text = "Period"; l.AutoSize = true; l.Location = new Point(x, Ui.S(20));
            Controls.Add(l);
            cmbPeriod = new ComboBox(); cmbPeriod.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbPeriod.Items.AddRange(Periods); cmbPeriod.SelectedIndex = 0;
            cmbPeriod.SetBounds(x + Ui.S(60), Ui.S(16), Ui.S(160), Ui.S(26));
            cmbPeriod.SelectedIndexChanged += delegate { Fill(); };
            Controls.Add(cmbPeriod);

            lv = Names.List(this, new Rectangle(x, Ui.S(54), w - 2 * x, Ui.S(300)),
                "Device", 170, "MAC address", 130, " Download", 85, " Upload", 85, " Total", 85);

            lblTotal = new Label(); lblTotal.AutoSize = true; lblTotal.Location = new Point(x, Ui.S(364));
            lblTotal.Font = new Font("Segoe UI Semibold", 9.5f);
            Controls.Add(lblTotal);

            Button reset = new Button(); reset.Text = "Reset statistics";
            reset.SetBounds(x, ClientSize.Height - Ui.S(46), Ui.S(130), Ui.S(32));
            reset.Click += delegate
            {
                if (!MessageForm.Ask(this, "Delete all saved data-use statistics?", "Reset")) return;
                usage.Clear(); Fill();
            };
            Button close = new Button(); close.Text = "Close"; close.Tag = "primary"; close.DialogResult = DialogResult.OK;
            close.SetBounds(w - x - Ui.S(90), ClientSize.Height - Ui.S(46), Ui.S(90), Ui.S(32));
            Controls.Add(reset); Controls.Add(close);
            AcceptButton = close; CancelButton = close;
            Style(this);
            Fill();
        }

        void Range(out DateTime from, out DateTime to)
        {
            DateTime d = DateTime.Today;
            switch (cmbPeriod.SelectedIndex)
            {
                case 1: from = to = d.AddDays(-1); break;
                case 2: from = d.AddDays(-6); to = d; break;
                case 3: from = new DateTime(d.Year, d.Month, 1); to = d; break;
                case 4: to = new DateTime(d.Year, d.Month, 1).AddDays(-1); from = new DateTime(to.Year, to.Month, 1); break;
                case 5: from = new DateTime(d.Year, 1, 1); to = d; break;
                default: from = to = d; break;
            }
        }

        void Fill()
        {
            usage.Save();
            DateTime from, to;
            Range(out from, out to);
            Dictionary<string, long[]> t = usage.Totals(from, to);
            List<KeyValuePair<string, long[]>> rows = new List<KeyValuePair<string, long[]>>(t);
            rows.Sort(delegate(KeyValuePair<string, long[]> a, KeyValuePair<string, long[]> b) { return (b.Value[0] + b.Value[1]).CompareTo(a.Value[0] + a.Value[1]); });
            lv.BeginUpdate();
            lv.Items.Clear();
            long down = 0, up = 0;
            foreach (KeyValuePair<string, long[]> kv in rows)
            {
                ListViewItem it = new ListViewItem(Names.Of(cfg, known, kv.Key));
                it.SubItems.Add(kv.Key);
                it.SubItems.Add(Ui.Bytes(kv.Value[0]));
                it.SubItems.Add(Ui.Bytes(kv.Value[1]));
                it.SubItems.Add(Ui.Bytes(kv.Value[0] + kv.Value[1]));
                lv.Items.Add(it);
                down += kv.Value[0]; up += kv.Value[1];
            }
            lv.EndUpdate();
            Names.FitLast(lv);   // a scroll bar may have come or gone
            lblTotal.Text = rows.Count == 0
                ? (cfg.CountUsage ? "No data for this period." : "Data counting is off (Settings > Statistics and logs).")
                : "All devices:  download " + Ui.Bytes(down) + ",  upload " + Ui.Bytes(up) + ",  total " + Ui.Bytes(down + up);
            lblTotal.ForeColor = Pal.Text;
        }
    }

    // Sites visited by hotspot devices (names they looked up), newest first.
    class SitesForm : ThemedForm
    {
        readonly Settings cfg;
        readonly Dictionary<string, string> known;
        readonly TextBox txtFilter;
        readonly CheckBox chkBlocked;
        readonly ComboBox cmbDate;
        readonly ListView lv;
        readonly Label lblCount;
        List<string[]> rows = new List<string[]>();

        public SitesForm(Settings cfg, Dictionary<string, string> known)
        {
            this.cfg = cfg; this.known = known;
            Text = "Sites visited";
            int w = Ui.S(700);
            ClientSize = new Size(w, Ui.S(520));
            int x = Ui.S(16);

            Label l = new Label(); l.Text = "Search"; l.AutoSize = true; l.Location = new Point(x, Ui.S(20));
            Controls.Add(l);
            txtFilter = new TextBox(); txtFilter.SetBounds(x + Ui.S(60), Ui.S(16), Ui.S(200), Ui.S(26));
            txtFilter.TextChanged += delegate { Fill(); };
            Controls.Add(txtFilter);
            cmbDate = new ComboBox(); cmbDate.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbDate.SetBounds(x + Ui.S(272), Ui.S(16), Ui.S(150), Ui.S(26));
            cmbDate.SelectedIndexChanged += delegate { Fill(); };
            Controls.Add(cmbDate);
            chkBlocked = new FlatCheck(); chkBlocked.Text = "Only blocked"; chkBlocked.AutoSize = true;
            chkBlocked.Location = new Point(x + Ui.S(436), Ui.S(18));
            chkBlocked.CheckedChanged += delegate { Fill(); };
            Controls.Add(chkBlocked);

            lv = Names.List(this, new Rectangle(x, Ui.S(54), w - 2 * x, Ui.S(380)),
                "Time", 142, "Device", 160, "Site", 330);

            lblCount = new Label(); lblCount.AutoSize = true; lblCount.Tag = "sub"; lblCount.Location = new Point(x, Ui.S(442));
            Controls.Add(lblCount);

            Button refresh = new Button(); refresh.Text = "Refresh";
            refresh.SetBounds(x, ClientSize.Height - Ui.S(46), Ui.S(90), Ui.S(32));
            refresh.Click += delegate { Reload(); };
            Button clear = new Button(); clear.Text = "Clear list";
            clear.SetBounds(x + Ui.S(98), ClientSize.Height - Ui.S(46), Ui.S(90), Ui.S(32));
            clear.Click += delegate
            {
                if (!MessageForm.Ask(this, "Delete the list of sites visited?", "Clear")) return;
                SiteLog.Clear(); Reload();
            };
            Button close = new Button(); close.Text = "Close"; close.Tag = "primary"; close.DialogResult = DialogResult.OK;
            close.SetBounds(w - x - Ui.S(90), ClientSize.Height - Ui.S(46), Ui.S(90), Ui.S(32));
            Controls.Add(refresh); Controls.Add(clear); Controls.Add(close);
            CancelButton = close;
            Style(this);
            Reload();
        }

        void Reload()
        {
            rows = SiteLog.Read(20000);
            // dates that have entries, newest first
            string keep = cmbDate.SelectedIndex > 0 ? (string)cmbDate.SelectedItem : null;
            List<string> dates = new List<string>();
            foreach (string[] p in rows)
            {
                string d = p[0].Length >= 10 ? p[0].Substring(0, 10) : p[0];
                if (dates.Count == 0 || dates[dates.Count - 1] != d) { if (!dates.Contains(d)) dates.Add(d); }
            }
            cmbDate.BeginUpdate();
            cmbDate.Items.Clear();
            cmbDate.Items.Add("All dates");
            foreach (string d in dates) cmbDate.Items.Add(d);
            int sel = keep != null ? cmbDate.Items.IndexOf(keep) : 0;
            cmbDate.SelectedIndex = sel < 0 ? 0 : sel;
            cmbDate.EndUpdate();
            Fill();
        }

        void Fill()
        {
            string f = txtFilter.Text.Trim().ToLowerInvariant();
            lv.BeginUpdate();
            lv.Items.Clear();
            int shown = 0;
            foreach (string[] p in rows)   // time, ip, mac, site, [blocked]
            {
                bool blocked = p.Length > 4 && p[4] == "blocked";
                if (chkBlocked.Checked && !blocked) continue;
                if (cmbDate.SelectedIndex > 0 && !p[0].StartsWith((string)cmbDate.SelectedItem)) continue;
                // by MAC (the IP can change on every connect); the IP only for old entries without one
                string dev = Names.Of(cfg, known, p[2]);
                if (dev == Names.Unknown) dev = p[2].Length > 0 ? p[2] : p[1];
                if (f.Length > 0 && p[3].IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0 && dev.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0) continue;
                ListViewItem it = new ListViewItem(p[0]);
                it.SubItems.Add(dev);
                it.SubItems.Add(blocked ? p[3] + "   (blocked)" : p[3]);
                if (blocked) it.ForeColor = Pal.Sub;
                lv.Items.Add(it);
                if (++shown >= 2000) break;
            }
            lv.EndUpdate();
            Names.FitLast(lv);   // a scroll bar may have come or gone
            lblCount.Text = rows.Count == 0
                ? (cfg.LogSites ? "Nothing yet. Sites appear when devices browse." : "The list is off (Settings > Statistics and logs).")
                : shown + " shown (newest first)";
        }
    }
}
