using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace ModemHotspot
{
    // Name-lookup (DNS) guard for hotspot devices: ad blocker, social-network blocker and the list of
    // sites visited. Phones ask "where is facebook.com?" before they connect; the guard sees those
    // questions (WinDivert, only DNS packets of hotspot devices), writes them to the sites log and
    // answers "no such name" for blocked names, so the app or page cannot connect.
    // DNS over TLS (port 853, Android "Private DNS") is stopped while the guard runs, so phones fall
    // back to ordinary DNS. DNS over HTTPS inside a browser cannot be seen this way.
    class DnsGuard
    {
        IntPtr handle = WinDivert.Invalid, dotDrop = WinDivert.Invalid, outside = WinDivert.Invalid;
        Thread thread, outsideThread;
        string srcFilter;
        readonly object dotLk = new object();
        volatile bool running;
        volatile HashSet<string> blockAds = new HashSet<string>(), blockSocial = new HashSet<string>();
        volatile bool logSites;
        public SiteLog Sites;
        public long Blocked;   // answers refused this session

        public bool Running { get { return running; } }

        public void Configure(HashSet<string> ads, HashSet<string> social, bool log)
        {
            blockAds = ads ?? new HashSet<string>();
            blockSocial = social ?? new HashSet<string>();
            logSites = log;
            if (running) SyncDot();
        }

        // DNS over TLS to an outside server (Android "Private DNS") is forwarded by Windows and never passes the
        // main handle: it is dropped where it is forwarded (nothing reinjected), so the phone falls back to plain
        // DNS - but only while ads or social networks are blocked. A phone with a fixed Private DNS name does not
        // fall back and would lose all names, which is not worth it for the sites list alone.
        void SyncDot()
        {
            lock (dotLk)
            {
                bool want = running && (blockAds.Count > 0 || blockSocial.Count > 0);
                if (want && dotDrop == WinDivert.Invalid && srcFilter != null)
                    dotDrop = WinDivert.WinDivertOpen("ip and " + srcFilter + " and tcp.DstPort == 853", WinDivert.LayerNetworkForward, 0, WinDivert.FlagDrop);
                else if (!want && dotDrop != WinDivert.Invalid)
                {
                    try { WinDivert.WinDivertClose(dotDrop); } catch { }
                    dotDrop = WinDivert.Invalid;
                }
            }
        }

        public string Start(string first, string last, string host)
        {
            Stop();
            string src = "ip.SrcAddr >= " + first + " and ip.SrcAddr <= " + last + " and ip.SrcAddr != " + host;
            string filter = "inbound and ip and " + src + " and (udp.DstPort == 53 or tcp.DstPort == 853)";
            try
            {
                handle = WinDivert.WinDivertOpen(filter, WinDivert.LayerNetwork, 500, 0);
                if (handle == WinDivert.Invalid) return "WinDivert could not start (error " + Marshal.GetLastWin32Error() + ").";
                srcFilter = src;
                // plain DNS to an outside server (a DNS set by hand on the phone) is forwarded by Windows:
                // copies are read for the sites list (it cannot be blocked from here)
                outside = WinDivert.WinDivertOpen("ip and " + src + " and udp.DstPort == 53", WinDivert.LayerNetworkForward, 0, WinDivert.FlagSniff);
            }
            catch (DllNotFoundException) { return "WinDivert.dll was not found next to the program."; }
            catch (Exception ex) { return ex.Message; }
            running = true;
            thread = new Thread(Loop);
            thread.IsBackground = true; thread.Name = "dns-guard";
            thread.Start();
            if (outside != WinDivert.Invalid)
            {
                outsideThread = new Thread(OutsideLoop);
                outsideThread.IsBackground = true; outsideThread.Name = "dns-outside";
                outsideThread.Start();
            }
            SyncDot();
            return null;
        }

        public void Stop()
        {
            running = false;
            IntPtr h = handle;
            handle = WinDivert.Invalid;
            if (h != WinDivert.Invalid) { try { WinDivert.WinDivertShutdown(h, 3); WinDivert.WinDivertClose(h); } catch { } }
            SyncDot();   // running is false: closes it
            IntPtr o = outside;
            outside = WinDivert.Invalid;
            if (o != WinDivert.Invalid) { try { WinDivert.WinDivertShutdown(o, 3); WinDivert.WinDivertClose(o); } catch { } }
            if (outsideThread != null) { try { outsideThread.Join(1000); } catch { } outsideThread = null; }
            if (thread != null) { try { thread.Join(1000); } catch { } thread = null; }
        }

        void Loop()
        {
            IntPtr h = handle;
            byte[] buf = new byte[0xFFFF];
            byte[] addr = new byte[WinDivert.AddrSize];
            uint len, sent;
            while (running)
            {
                if (!WinDivert.WinDivertRecv(h, buf, (uint)buf.Length, out len, addr))
                {
                    if (!running) break;
                    continue;
                }
                int ihl = (buf[0] & 15) * 4;
                if (len < 28 || (buf[0] >> 4) != 4 || ihl < 20) { WinDivert.WinDivertSend(h, buf, len, out sent, addr); continue; }
                if (buf[9] == 6) continue;   // TCP 853 (DNS over TLS): dropped, the phone falls back to plain DNS
                if (buf[9] != 17) { WinDivert.WinDivertSend(h, buf, len, out sent, addr); continue; }
                int dns = ihl + 8, qEnd;
                string name = QueryName(buf, dns, (int)len, out qEnd);
                if (name == null) { WinDivert.WinDivertSend(h, buf, len, out sent, addr); continue; }
                string client = buf[12] + "." + buf[13] + "." + buf[14] + "." + buf[15];
                bool block = Listed(blockAds, name) || Listed(blockSocial, name);
                if (logSites && Sites != null) Sites.Add(client, name, block);
                if (!block) { WinDivert.WinDivertSend(h, buf, len, out sent, addr); continue; }
                uint rlen = Refuse(buf, ihl, dns, qEnd);
                addr[10] |= 2;   // Outbound: back out of the hotspot adapter to the device
                WinDivert.WinDivertHelperCalcChecksums(buf, rlen, addr, 0);
                WinDivert.WinDivertSend(h, buf, rlen, out sent, addr);
                Interlocked.Increment(ref Blocked);
            }
        }

        // Copies of DNS questions sent to outside servers: only written to the sites list.
        void OutsideLoop()
        {
            IntPtr h = outside;
            byte[] buf = new byte[0xFFFF];
            byte[] addr = new byte[WinDivert.AddrSize];
            uint len;
            while (running)
            {
                if (!WinDivert.WinDivertRecv(h, buf, (uint)buf.Length, out len, addr)) { if (!running) break; continue; }
                if (!logSites || Sites == null) continue;
                int ihl = (buf[0] & 15) * 4;
                if (len < 28 || (buf[0] >> 4) != 4 || ihl < 20 || buf[9] != 17) continue;
                int qEnd;
                string name = QueryName(buf, ihl + 8, (int)len, out qEnd);
                if (name == null) continue;
                Sites.Add(buf[12] + "." + buf[13] + "." + buf[14] + "." + buf[15], name, false);
            }
        }

        // The first question of a DNS query, lower case; qEnd = offset just after it.
        static string QueryName(byte[] b, int dns, int len, out int qEnd)
        {
            qEnd = 0;
            if (dns + 12 > len) return null;
            if ((b[dns + 2] & 0x80) != 0) return null;                 // a response, not a question
            if (((b[dns + 4] << 8) | b[dns + 5]) < 1) return null;     // no question
            int p = dns + 12;
            StringBuilder sb = new StringBuilder();
            while (p < len)
            {
                int l = b[p];
                if (l == 0) { p++; break; }
                if (l > 63 || p + 1 + l > len) return null;
                if (sb.Length > 0) sb.Append('.');
                for (int i = 1; i <= l; i++) sb.Append(char.ToLowerInvariant((char)b[p + i]));
                p += 1 + l;
            }
            if (p + 4 > len || sb.Length == 0) return null;
            qEnd = p + 4;   // type and class
            return sb.ToString();
        }

        static bool Listed(HashSet<string> set, string name)
        {
            if (set.Count == 0) return false;
            string n = name;
            while (true)
            {
                if (set.Contains(n)) return true;
                int dot = n.IndexOf('.');
                if (dot < 0 || n.IndexOf('.', dot + 1) < 0) return false;   // stop before the bare top-level name
                n = n.Substring(dot + 1);
            }
        }

        // Turns the query in buf into a "no such name" answer from the server it was sent to.
        static uint Refuse(byte[] b, int ihl, int dns, int qEnd)
        {
            for (int i = 0; i < 4; i++) { byte t = b[12 + i]; b[12 + i] = b[16 + i]; b[16 + i] = t; }    // swap IP addresses
            byte p0 = b[ihl], p1 = b[ihl + 1]; b[ihl] = b[ihl + 2]; b[ihl + 1] = b[ihl + 3]; b[ihl + 2] = p0; b[ihl + 3] = p1;   // ports
            b[dns + 2] = (byte)(0x80 | (b[dns + 2] & 0x79));   // response, same opcode and RD
            b[dns + 3] = 0x83;                                 // RA, NXDOMAIN
            b[dns + 6] = b[dns + 7] = b[dns + 8] = b[dns + 9] = b[dns + 10] = b[dns + 11] = 0;   // no answers, no extras
            int total = qEnd;
            int udpLen = total - ihl;
            b[ihl + 4] = (byte)(udpLen >> 8); b[ihl + 5] = (byte)udpLen;
            b[2] = (byte)(total >> 8); b[3] = (byte)total;
            b[8] = 64;
            return (uint)total;
        }
    }

    // Names to block.
    static class Blocklists
    {
        // Social networks (the "block social networks" switch).
        public static readonly string[] Social = {
            "facebook.com", "facebook.net", "fb.com", "fbcdn.net", "fbsbx.com", "fb.me", "messenger.com",
            "instagram.com", "cdninstagram.com", "ig.me", "threads.net",
            "tiktok.com", "tiktokv.com", "tiktokcdn.com", "tiktokcdn-us.com", "byteoversea.com", "ibytedtos.com", "ttwstatic.com", "musical.ly",
            "twitter.com", "x.com", "twimg.com", "t.co",
            "snapchat.com", "snap.com", "sc-cdn.net", "snapkit.co", "feelinsonice-hrd.appspot.com",
            "linkedin.com", "licdn.com", "pinterest.com", "pinimg.com",
            "reddit.com", "redd.it", "redditmedia.com", "redditstatic.com",
            "tumblr.com", "likee.video", "likee.com", "vk.com", "bigo.tv", "kwai.com",
        };

        // A small built-in ad list, used until the full list has been downloaded.
        public static readonly string[] AdsBuiltIn = {
            "doubleclick.net", "googlesyndication.com", "googleadservices.com", "adservice.google.com", "pagead2.googlesyndication.com",
            "admob.com", "app-measurement.com", "googletagservices.com", "google-analytics.com", "adsrvr.org",
            "applovin.com", "applvn.com", "unityads.unity3d.com", "ads.unity3d.com", "vungle.com", "chartboost.com",
            "inmobi.com", "ironsrc.com", "supersonicads.com", "adcolony.com", "startapp.com", "mopub.com",
            "taboola.com", "outbrain.com", "criteo.com", "criteo.net", "adnxs.com", "amazon-adsystem.com",
            "pubmatic.com", "rubiconproject.com", "openx.net", "smartadserver.com", "moatads.com", "scorecardresearch.com",
            "ads.yahoo.com", "advertising.com", "media.net", "propellerads.com", "popads.net", "popcash.net",
            "adsterra.com", "exoclick.com", "mgid.com", "revcontent.com", "zedo.com", "yieldmo.com",
            "ads.tiktok.com", "analytics.tiktok.com", "an.facebook.com", "pixel.facebook.com", "ads.linkedin.com",
        };

        public static HashSet<string> Set(IEnumerable<string> names)
        {
            HashSet<string> s = new HashSet<string>(StringComparer.Ordinal);
            foreach (string n in names) s.Add(n);
            return s;
        }

        static string AdsFile
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ModemHotspot-adblock.txt"); }
        }

        const string AdsUrl = "https://raw.githubusercontent.com/StevenBlack/hosts/master/hosts";

        // The full ad list (StevenBlack's hosts: ads and malware), downloaded once a week; the built-in
        // list when it is not there yet.
        public static HashSet<string> Ads()
        {
            HashSet<string> s = Set(AdsBuiltIn);
            try
            {
                if (!File.Exists(AdsFile)) return s;
                foreach (string line in File.ReadAllLines(AdsFile))
                {
                    if (line.Length < 9 || line[0] == '#') continue;
                    string[] p = line.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (p.Length < 2 || (p[0] != "0.0.0.0" && p[0] != "127.0.0.1")) continue;
                    string n = p[1].ToLowerInvariant();
                    if (n == "localhost" || n == "0.0.0.0" || n.IndexOf('.') < 0) continue;
                    s.Add(n);
                }
            }
            catch { }
            return s;
        }

        public static bool AdsStale
        {
            get
            {
                try { return !File.Exists(AdsFile) || (DateTime.Now - File.GetLastWriteTime(AdsFile)).TotalDays > 7; }
                catch { return true; }
            }
        }

        // Downloads the full ad list. Returns null on success, otherwise the reason.
        public static string DownloadAds()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;   // TLS 1.2
                using (WebClient wc = new WebClient())
                {
                    string tmp = AdsFile + ".tmp";
                    wc.DownloadFile(AdsUrl, tmp);
                    if (new FileInfo(tmp).Length < 100000) { File.Delete(tmp); return "the list looked incomplete"; }
                    if (File.Exists(AdsFile)) File.Delete(AdsFile);
                    File.Move(tmp, AdsFile);
                }
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }
    }

    // Sites visited by hotspot devices (the names they looked up), %AppData%\ModemHotspot-sites.log.
    // One line per device and site per minute: time, IP, MAC, site, "blocked" when it was refused.
    class SiteLog
    {
        readonly object lk = new object();
        readonly Dictionary<string, DateTime> recent = new Dictionary<string, DateTime>();
        readonly List<string[]> pending = new List<string[]>();   // time, ip, mac, site, blocked
        public Func<string, string> MacOf;   // IP -> MAC, from the device list
        const long MaxBytes = 8L * 1024 * 1024;

        public static string FilePath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ModemHotspot-sites.log"); }
        }

        public void Add(string ip, string site, bool blocked)
        {
            // background lookups of phones that nobody "visits"
            if (site.EndsWith(".arpa") || site.EndsWith(".local") || site == "wpad" || site.IndexOf('.') < 0) return;
            DateTime now = DateTime.Now;
            string key = ip + " " + site;
            lock (lk)
            {
                DateTime last;
                if (recent.TryGetValue(key, out last) && (now - last).TotalSeconds < 60) return;
                recent[key] = now;
                if (recent.Count > 5000) recent.Clear();
                pending.Add(new string[] { now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), ip, "", site, blocked ? "blocked" : "" });
            }
        }

        // Writes what was collected (called every few seconds from the UI timer).
        public void Flush() { Flush(false); }

        // force: write everything now (stop and exit), with or without a MAC.
        public void Flush(bool force)
        {
            string[] lines;
            lock (lk)
            {
                if (pending.Count == 0) return;
                // the MAC is looked up now, not at the lookup: a device that just joined is in the list a moment later
                List<string> ready = new List<string>();
                List<string[]> wait = new List<string[]>();
                DateTime now = DateTime.Now;
                foreach (string[] e in pending)
                {
                    string mac = "";
                    try { if (MacOf != null) mac = MacOf(e[1]) ?? ""; } catch { }
                    DateTime at;
                    bool old = !DateTime.TryParseExact(e[0], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out at) || (now - at).TotalSeconds > 15;
                    if (mac.Length == 0 && !old && !force) { wait.Add(e); continue; }
                    ready.Add(e[0] + "\t" + e[1] + "\t" + mac + "\t" + e[3] + (e[4].Length > 0 ? "\t" + e[4] : ""));
                }
                pending.Clear(); pending.AddRange(wait);
                if (ready.Count == 0) return;
                lines = ready.ToArray();
            }
            try
            {
                FileInfo fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > MaxBytes)
                {
                    string old = FilePath + ".1";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(FilePath, old);
                }
                File.AppendAllText(FilePath, string.Join("\r\n", lines) + "\r\n", Encoding.UTF8);
            }
            catch { }
        }

        // Newest first, at most max lines (current file, then the previous one).
        public static List<string[]> Read(int max)
        {
            List<string[]> res = new List<string[]>();
            foreach (string f in new string[] { FilePath, FilePath + ".1" })
            {
                try
                {
                    if (!File.Exists(f)) continue;
                    string[] all = File.ReadAllLines(f, Encoding.UTF8);
                    for (int i = all.Length - 1; i >= 0 && res.Count < max; i--)
                    {
                        string[] p = all[i].Split('\t');
                        if (p.Length >= 4) res.Add(p);
                    }
                }
                catch { }
                if (res.Count >= max) break;
            }
            return res;
        }

        public static void Clear()
        {
            try { File.Delete(FilePath); } catch { }
            try { File.Delete(FilePath + ".1"); } catch { }
        }
    }

    // Data used by each device per day, %AppData%\ModemHotspot-usage.csv (date,mac,down,up).
    class UsageStore
    {
        readonly object lk = new object();
        readonly Dictionary<string, long[]> days = new Dictionary<string, long[]>();   // "yyyy-MM-dd|mac" -> {down, up}
        bool dirty;

        static string FilePath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ModemHotspot-usage.csv"); }
        }

        public UsageStore()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    string[] p = line.Split(',');
                    long d, u;
                    if (p.Length < 4 || !long.TryParse(p[2], out d) || !long.TryParse(p[3], out u)) continue;
                    days[p[0] + "|" + p[1]] = new long[] { d, u };
                }
            }
            catch { }
        }

        public void Add(string mac, long down, long up)
        {
            if (string.IsNullOrEmpty(mac) || (down <= 0 && up <= 0)) return;
            string key = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "|" + mac.ToLowerInvariant();
            lock (lk)
            {
                long[] v;
                if (!days.TryGetValue(key, out v)) { v = new long[2]; days[key] = v; }
                v[0] += Math.Max(0, down); v[1] += Math.Max(0, up);
                dirty = true;
            }
        }

        public void Save()
        {
            List<string> lines = new List<string>();
            lock (lk)
            {
                if (!dirty) return;
                dirty = false;
                string cut = DateTime.Now.AddDays(-400).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                foreach (KeyValuePair<string, long[]> kv in days)
                {
                    string[] k = kv.Key.Split('|');
                    if (string.CompareOrdinal(k[0], cut) < 0) continue;
                    lines.Add(k[0] + "," + k[1] + "," + kv.Value[0] + "," + kv.Value[1]);
                }
            }
            try { File.WriteAllLines(FilePath, lines.ToArray()); } catch { }
        }

        // Totals per MAC for from..to (dates inclusive).
        public Dictionary<string, long[]> Totals(DateTime from, DateTime to)
        {
            string a = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), b = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            Dictionary<string, long[]> res = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
            lock (lk)
            {
                foreach (KeyValuePair<string, long[]> kv in days)
                {
                    string[] k = kv.Key.Split('|');
                    if (string.CompareOrdinal(k[0], a) < 0 || string.CompareOrdinal(k[0], b) > 0) continue;
                    long[] v;
                    if (!res.TryGetValue(k[1], out v)) { v = new long[2]; res[k[1]] = v; }
                    v[0] += kv.Value[0]; v[1] += kv.Value[1];
                }
            }
            return res;
        }

        public void Clear()
        {
            lock (lk) { days.Clear(); dirty = true; }
            Save();
        }
    }
}
