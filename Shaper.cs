using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace ModemHotspot
{
    // Speed limits and blocking for hotspot devices.
    //
    // Windows QoS policies only pace traffic that this PC's own programs send; traffic that
    // Internet Connection Sharing relays for hotspot devices never passes through them. So the
    // packets of the hotspot subnet are taken with the WinDivert driver (WinDivert.dll +
    // WinDivert64.sys next to the exe), held back per device until its speed allows, and sent on.
    static class WinDivert
    {
        public const int LayerNetwork = 0;
        public const int LayerNetworkForward = 1;
        public const ulong FlagSniff = 1, FlagDrop = 2;
        public const int LayerForward = 1;
        public const int AddrSize = 80;   // sizeof(WINDIVERT_ADDRESS)

        [DllImport("WinDivert.dll", SetLastError = true, CharSet = CharSet.Ansi)]
        public static extern IntPtr WinDivertOpen(string filter, int layer, short priority, ulong flags);

        [DllImport("WinDivert.dll", SetLastError = true)]
        public static extern bool WinDivertRecv(IntPtr handle, byte[] packet, uint packetLen, out uint recvLen, byte[] addr);

        [DllImport("WinDivert.dll", SetLastError = true)]
        public static extern bool WinDivertSend(IntPtr handle, byte[] packet, uint packetLen, out uint sendLen, byte[] addr);

        [DllImport("WinDivert.dll", SetLastError = true)]
        public static extern bool WinDivertRecvEx(IntPtr handle, byte[] packet, uint packetLen, out uint recvLen, ulong flags, byte[] addr, ref uint addrLen, IntPtr overlapped);

        [DllImport("WinDivert.dll", SetLastError = true)]
        public static extern bool WinDivertSendEx(IntPtr handle, byte[] packet, uint packetLen, out uint sendLen, ulong flags, byte[] addr, uint addrLen, IntPtr overlapped);

        [DllImport("WinDivert.dll", SetLastError = true)]
        public static extern bool WinDivertSetParam(IntPtr handle, int param, ulong value);
        public const int ParamQueueLength = 0, ParamQueueTime = 1, ParamQueueSize = 2;
        public const int BatchMax = 255;

        [DllImport("WinDivert.dll")]
        public static extern bool WinDivertHelperCalcChecksums(byte[] packet, uint packetLen, byte[] addr, ulong flags);

        [DllImport("WinDivert.dll", SetLastError = true)]
        public static extern bool WinDivertShutdown(IntPtr handle, int how);

        [DllImport("WinDivert.dll", SetLastError = true)]
        public static extern bool WinDivertClose(IntPtr handle);

        public static readonly IntPtr Invalid = new IntPtr(-1);
    }

    // Replies that arrive with TTL 1 (or 0), repaired before Windows forwards them to a hotspot device.
    //
    // Some routers and ISPs send everything to the PC with TTL 1 so that only the PC itself can use the
    // line (an "anti-sharing" rule; the owner's Ethernet line does this, the USB modem line does not).
    // Internet Connection Sharing has to lower the TTL by one to pass a reply on to a device; at 1 it
    // becomes 0 and Windows drops the packet ("Hop limit exceeded") and answers with ICMP Time Exceeded,
    // so devices show "No internet". Windows' own Mobile Hotspot fails the same way.
    //
    // Only such packets are taken: IPv4, coming in on the internet adapter, TTL 0 or 1, addressed to this
    // PC's address there or to a hotspot device. The kernel filter passes everything else straight on, so
    // no other packet is touched and a line without this rule costs nothing.
    class TtlRepair
    {
        public const int NewTtl = 64;
        IntPtr handle = WinDivert.Invalid;
        Thread thread;
        volatile bool running;
        long repaired;
        public bool Running { get { return running; } }
        public long Repaired { get { return Interlocked.Read(ref repaired); } }
        public Action<string> FirstRepair;   // told once, with the first repaired packet

        public string Start(int ifIdx, string wanIp, string lanFirst, string lanLast)
        {
            Stop();
            string filter = "inbound and ip and ifIdx == " + ifIdx + " and ip.TTL <= 1 and (ip.DstAddr == " + wanIp +
                " or (ip.DstAddr >= " + lanFirst + " and ip.DstAddr <= " + lanLast + "))";
            try
            {
                // Higher priority than the speed limiter, so a repaired packet is what it sees.
                handle = WinDivert.WinDivertOpen(filter, WinDivert.LayerNetwork, 1000, 0);
                if (handle == WinDivert.Invalid) return "WinDivert could not start (error " + Marshal.GetLastWin32Error() + ").";
                // On a line with this rule EVERY reply comes through here, so the driver's queue must never
                // become a waiting room: its default lets a packet wait up to 2 s (the owner saw 1.8 s
                // latency under load). Long queue in packets, but at most 200 ms of waiting.
                WinDivert.WinDivertSetParam(handle, WinDivert.ParamQueueLength, 16384);
                WinDivert.WinDivertSetParam(handle, WinDivert.ParamQueueSize, 32u * 1024 * 1024);
                WinDivert.WinDivertSetParam(handle, WinDivert.ParamQueueTime, 200);
            }
            catch (DllNotFoundException) { return "WinDivert.dll was not found next to the program."; }
            catch (Exception ex) { return ex.Message; }
            running = true;
            Interlocked.Exchange(ref repaired, 0);
            thread = new Thread(Loop);
            thread.IsBackground = true; thread.Priority = ThreadPriority.AboveNormal; thread.Name = "ttl-repair";
            thread.Start();
            return null;
        }

        public void Stop()
        {
            running = false;
            IntPtr h = handle;
            handle = WinDivert.Invalid;
            if (h != WinDivert.Invalid)
            {
                try { WinDivert.WinDivertShutdown(h, 3); WinDivert.WinDivertClose(h); } catch { }
            }
            if (thread != null) { try { thread.Join(1000); } catch { } thread = null; }
        }

        // Packets are taken and sent back in batches (up to 255 per call): one call per packet is too
        // slow when a phone downloads at full speed, and the backlog shows up as latency.
        void Loop()
        {
            IntPtr h = handle;
            byte[] buf = new byte[WinDivert.BatchMax * 1600 + 0x10000];
            byte[] addr = new byte[WinDivert.BatchMax * WinDivert.AddrSize];
            uint len, sent;
            while (running)
            {
                uint addrLen = (uint)addr.Length;
                if (!WinDivert.WinDivertRecvEx(h, buf, (uint)buf.Length, out len, 0, addr, ref addrLen, IntPtr.Zero))
                {
                    if (!running) break;
                    continue;
                }
                int off = 0;
                while (off + 20 <= len)
                {
                    int total = (buf[off + 2] << 8) | buf[off + 3];
                    int ihl = (buf[off] & 15) * 4;
                    if ((buf[off] >> 4) != 4 || total < 20 || off + total > len || ihl < 20 || ihl > total) break;
                    if (buf[off + 8] <= 1)
                    {
                        int oldTtl = buf[off + 8];
                        buf[off + 8] = NewTtl;
                        SetHeaderChecksum(buf, off, ihl);
                        if (Interlocked.Increment(ref repaired) == 1 && FirstRepair != null)
                        {
                            string src = buf[off + 12] + "." + buf[off + 13] + "." + buf[off + 14] + "." + buf[off + 15];
                            string dst = buf[off + 16] + "." + buf[off + 17] + "." + buf[off + 18] + "." + buf[off + 19];
                            try { FirstRepair("TTL repair: reply from " + src + " to " + dst + " came with TTL " + oldTtl + ", set to " + NewTtl); } catch { }
                        }
                    }
                    off += total;
                }
                WinDivert.WinDivertSendEx(h, buf, len, out sent, 0, addr, addrLen, IntPtr.Zero);
            }
        }

        internal static void SetHeaderChecksum(byte[] b, int o, int ihl)
        {
            b[o + 10] = 0; b[o + 11] = 0;
            uint sum = 0;
            for (int i = 0; i < ihl; i += 2) sum += (uint)((b[o + i] << 8) | b[o + i + 1]);
            while ((sum >> 16) != 0) sum = (sum & 0xFFFF) + (sum >> 16);
            ushort c = (ushort)~sum;
            b[o + 10] = (byte)(c >> 8); b[o + 11] = (byte)c;
        }
    }

    // Speed and usage of one device, as the UI reads them.
    class DeviceStats
    {
        public long BytesDown, BytesUp;      // since the hotspot started
        public double RateDown, RateUp;      // bits per second, last second
        public long DroppedDown, DroppedUp;  // packets dropped by the limit or a block
    }

    class Shaper
    {
        // One direction of one device: a pacing token bucket.
        class Lane
        {
            public long Bps;            // limit in bits per second, 0 = none
            public double NextFree;     // time (s) when the next packet may leave
            public int Queued;          // bytes waiting in this lane
            public double Tokens, LastFill;   // upload limit through ACKs (bytes the device may be told about)
        }

        class Device
        {
            public uint Ip;
            public bool Blocked;
            public readonly Lane Down = new Lane(), Up = new Lane();
            public readonly DeviceStats Stats = new DeviceStats();
            public long LastDown, LastUp;
            public long Delivered;                      // bytes Windows really forwarded to the device
            public double WinStart; public long WinBytes; public int Strikes;
        }

        class Held
        {
            public double Due;
            public byte[] Data;
            public int Len;
            public int QLen;            // bytes counted in Lane.Queued
            public byte[] Addr;
            public IntPtr Handle;
            public Lane Lane;
            public long Seq;
        }

        const double Burst = 0.06;          // seconds of traffic that may pass at once (at least 2 packets, see below)
        const double MaxDelay = 0.5;        // longer waits are dropped (TCP then slows down); more at low limits

        // At low limits a few packets already fill half a second, and dropping so early made TCP back off far
        // below the limit (owner: 256 kbps gave 80-90 kbps). Low limits keep about 48 KB waiting (up to 2 s).
        static double BurstOf(long bps) { return Math.Max(Burst, 3000 * 8.0 / bps); }
        static double DelayOf(long bps) { return Math.Max(MaxDelay, Math.Min(2.0, 48 * 1024 * 8.0 / bps)); }
        const int MaxQueueBytes = 512 * 1024;

        readonly object lk = new object();
        readonly Dictionary<uint, Device> devices = new Dictionary<uint, Device>();
        readonly List<Held> heap = new List<Held>();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly List<IntPtr> handles = new List<IntPtr>();
        readonly List<Thread> threads = new List<Thread>();
        volatile bool running;
        long seq;
        uint netFirst, netLast, hostIp;
        long defDownBps, defUpBps;
        readonly Dictionary<uint, long[]> rules = new Dictionary<uint, long[]>();   // ip -> {down, up}; -1 = default
        readonly HashSet<uint> blocked = new HashSet<uint>();
        double lastRateAt;

        // Downloads are taken where they surely pass this PC: arriving on the internet adapter for this
        // PC's address, before ICS hands them to the device. Which device a reply is for is learnt from
        // the device's own packets (remote address, port and protocol -> device).
        readonly object flowLk = new object();
        readonly Dictionary<ulong, uint> flows = new Dictionary<ulong, uint>();
        volatile bool wanPath, wanUpPath;
        long cWanUp, cWanUpMapped;
        long cUp, cDownLocal, cWan, cWanMapped, cFwd, cHeld, cDrop;   // packets seen per path (diagnostics log)

        [DllImport("winmm.dll")] static extern int timeBeginPeriod(int ms);
        [DllImport("winmm.dll")] static extern int timeEndPeriod(int ms);

        public bool Running { get { return running; } }

        static uint ToUint(byte[] b, int o) { return ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3]; }
        public static uint ToUint(string ip)
        {
            byte[] b = System.Net.IPAddress.Parse(ip).GetAddressBytes();
            return ToUint(b, 0);
        }
        static string ToStr(uint v) { return (v >> 24) + "." + ((v >> 16) & 255) + "." + ((v >> 8) & 255) + "." + (v & 255); }

        double Now { get { return clock.Elapsed.TotalSeconds; } }

        // Starts shaping the devices of first..last (host = this PC's address there).
        // Returns null on success, otherwise an error message.
        public string Start(string first, string last, string host) { return Start(first, last, host, 0, null); }

        public string Start(string first, string last, string host, int wanIdx, string wanIp)
        {
            Stop();
            lock (flowLk) flows.Clear();
            cUp = cDownLocal = cWan = cWanMapped = cFwd = cHeld = cDrop = cWanUp = cWanUpMapped = cV6 = cV6Bytes = cTtl = 0;
            List<int> paths = new List<int>();
            netFirst = ToUint(first); netLast = ToUint(last); hostIp = ToUint(host);
            string range = "{0} >= " + first + " and {0} <= " + last + " and {0} != " + host;
            string client = "((" + string.Format(range, "ip.SrcAddr") + ") or (" + string.Format(range, "ip.DstAddr") + "))";
            // Network layer only. Internet Connection Sharing is a NAT: it takes the devices' packets in
            // and sends fresh ones out, so both legs are "local" packets here. The forward layer must not
            // be used - reinjecting there goes through the NAT again and the devices lose internet
            // (WinDivert docs: do not mix the forward layer with the Windows NAT).
            // Device <-> this PC traffic (DNS, shares) is never touched.
            string net = "ip and " + client + " and ip.SrcAddr != " + host + " and ip.DstAddr != " + host;
            try
            {
                IntPtr h = WinDivert.WinDivertOpen(net, WinDivert.LayerNetwork, 0, 0);
                if (h == WinDivert.Invalid) return "WinDivert could not start (error " + Marshal.GetLastWin32Error() + ").";
                // Same as TtlRepair: no long waits in the driver's own queue (default 2 s).
                WinDivert.WinDivertSetParam(h, WinDivert.ParamQueueLength, 16384);
                WinDivert.WinDivertSetParam(h, WinDivert.ParamQueueTime, 200);
                handles.Add(h); paths.Add(0);
                if (wanIdx > 0 && !string.IsNullOrEmpty(wanIp))
                {
                    // downloads for the devices. This handle comes FIRST (above the TTL repair) and repairs the TTL
                    // itself: the owner's logs showed that holding or dropping a packet the TTL repair had already
                    // reinjected did not stop it from reaching the phone (73662 dropped, phone at full speed).
                    IntPtr w = WinDivert.WinDivertOpen("inbound and ip and ifIdx == " + wanIdx + " and ip.DstAddr == " + wanIp + " and (tcp or udp)",
                        WinDivert.LayerNetwork, 2000, 0);
                    if (w != WinDivert.Invalid)
                    {
                        WinDivert.WinDivertSetParam(w, WinDivert.ParamQueueLength, 16384);
                        WinDivert.WinDivertSetParam(w, WinDivert.ParamQueueSize, 32u * 1024 * 1024);
                        WinDivert.WinDivertSetParam(w, WinDivert.ParamQueueTime, 200);
                        handles.Add(w); paths.Add(1); wanPath = true;
                    }
                    // the devices' packets as Windows forwards them: only watched (sniff), never held,
                    // to learn which device talks to which server
                    IntPtr f = WinDivert.WinDivertOpen("ip and " + string.Format(range, "ip.SrcAddr"), WinDivert.LayerNetworkForward, 0, WinDivert.FlagSniff);
                    if (f != WinDivert.Invalid) { handles.Add(f); paths.Add(2); }
                }
                {
                    // IPv6 that Windows forwards for the devices would pass every limit (all the paths above are
                    // IPv4). It is taken and never sent on, so the devices use IPv4. Nothing is reinjected at the
                    // forward layer, so the sharing NAT is not disturbed.
                    IntPtr v6 = WinDivert.WinDivertOpen("ipv6", WinDivert.LayerNetworkForward, 0, 0);
                    if (v6 != WinDivert.Invalid) { handles.Add(v6); paths.Add(4); }
                    // what really reaches the devices (copies, after every other handle): shows whether the
                    // limits hold, and switches to limiting at the forward layer when they do not
                    fwdFilter = "ip and " + string.Format(range, "ip.DstAddr");
                    IntPtr dl = WinDivert.WinDivertOpen(fwdFilter, WinDivert.LayerNetworkForward, -100, WinDivert.FlagSniff);
                    if (dl != WinDivert.Invalid) { handles.Add(dl); paths.Add(5); }
                }
            }
            catch (DllNotFoundException) { Stop(); return "WinDivert.dll was not found next to the program."; }
            catch (BadImageFormatException) { Stop(); return "WinDivert does not match this Windows (64-bit Windows on x64 is needed)."; }
            catch (Exception ex) { Stop(); return ex.Message; }

            running = true;
            timeBeginPeriod(1);
            for (int i = 0; i < handles.Count; i++)
            {
                IntPtr hh = handles[i];
                int path = paths[i];
                Thread t = new Thread(delegate() { RecvLoop(hh, path); });
                t.IsBackground = true; t.Priority = ThreadPriority.AboveNormal; t.Name = "shaper-recv";
                threads.Add(t); t.Start();
            }
            Thread s = new Thread(SendLoop);
            s.IsBackground = true; s.Priority = ThreadPriority.AboveNormal; s.Name = "shaper-send";
            threads.Add(s); s.Start();
            lock (lk) SyncBlocks();
            return null;
        }

        // ---------- when holding replies at the internet adapter has no effect ----------
        // On some connections (seen with a USB cellular modem) a reply held or dropped at the internet adapter
        // still reaches the device: Windows hands the sharing a copy. Then the limits are applied where Windows
        // forwards the replies to the devices instead (after the sharing NAT, so reinjecting there is safe).
        public Action<string> Note;
        string fwdFilter;
        volatile bool fwdMode, wantFwd;
        readonly Dictionary<uint, IntPtr> blockHandles = new Dictionary<uint, IntPtr>();   // under lk

        void StartForwardMode()
        {
            wantFwd = false;
            if (fwdMode || fwdFilter == null || !running) return;
            IntPtr h = WinDivert.WinDivertOpen(fwdFilter, WinDivert.LayerNetworkForward, 1000, 0);
            if (h == WinDivert.Invalid) { if (Note != null) Note("Speed limiter: forward-layer limiting could not start (error " + Marshal.GetLastWin32Error() + ")"); return; }
            WinDivert.WinDivertSetParam(h, WinDivert.ParamQueueLength, 16384);
            WinDivert.WinDivertSetParam(h, WinDivert.ParamQueueSize, 32u * 1024 * 1024);
            WinDivert.WinDivertSetParam(h, WinDivert.ParamQueueTime, 200);
            lock (lk) { handles.Add(h); conns.Clear(); behind.Clear(); }
            fwdMode = true;
            Thread t = new Thread(delegate() { RecvLoop(h, 6); });
            t.IsBackground = true; t.Priority = ThreadPriority.AboveNormal; t.Name = "shaper-fwd";
            threads.Add(t); t.Start();
            if (Note != null) Note("Speed limiter: limits did not hold at the internet adapter; now limiting where Windows forwards to the devices");
        }

        // Blocked devices: everything Windows forwards to or from them is dropped (nothing reinjected).
        void SyncBlocks()
        {
            if (!running) return;
            foreach (uint ip in blocked)
                if (!blockHandles.ContainsKey(ip))
                {
                    string a = ToStr(ip);
                    IntPtr h = WinDivert.WinDivertOpen("ip and (ip.DstAddr == " + a + " or ip.SrcAddr == " + a + ")", WinDivert.LayerNetworkForward, 2000, WinDivert.FlagDrop);
                    if (h != WinDivert.Invalid) blockHandles[ip] = h;
                }
            List<uint> gone = new List<uint>();
            foreach (KeyValuePair<uint, IntPtr> kv in blockHandles) if (!blocked.Contains(kv.Key)) gone.Add(kv.Key);
            foreach (uint ip in gone) { try { WinDivert.WinDivertClose(blockHandles[ip]); } catch { } blockHandles.Remove(ip); }
        }

        // A copy of a packet Windows forwarded to a device.
        int Deliver(byte[] buf, int off, int len)
        {
            if (len < 20 || (buf[off] >> 4) != 4) return 2;
            uint dst = ToUint(buf, off + 16);
            if (dst < netFirst || dst > netLast || dst == hostIp) return 2;
            lock (lk)
            {
                Device d;
                if (!devices.TryGetValue(dst, out d)) return 2;
                if (fwdMode) return 2;   // counted by the forward-layer limiter itself
                d.Delivered += len;
                if (wantFwd) return 2;
                double now = Now;
                if (d.WinStart <= 0) { d.WinStart = now; d.WinBytes = 0; }
                d.WinBytes += len;
                double dt = now - d.WinStart;
                if (dt >= 3)
                {
                    double rate = d.WinBytes * 8 / dt;
                    bool leak = d.Blocked ? rate > 160000 : d.Down.Bps > 0 && rate > Math.Max(2.0 * d.Down.Bps, d.Down.Bps + 500000);
                    d.Strikes = leak ? d.Strikes + 1 : 0;
                    if (d.Strikes >= 2) { wantFwd = true; wake.Set(); }
                    d.WinStart = now; d.WinBytes = 0;
                }
            }
            return 2;
        }

        public void Stop()
        {
            wanPath = false; wanUpPath = false;
            bool was = running;
            running = false;
            foreach (IntPtr h in handles) { try { WinDivert.WinDivertShutdown(h, 3); } catch { } }
            wake.Set();
            foreach (Thread t in threads) { try { t.Join(1500); } catch { } }
            foreach (IntPtr h in handles) { try { WinDivert.WinDivertClose(h); } catch { } }
            lock (lk) { foreach (IntPtr bh in blockHandles.Values) { try { WinDivert.WinDivertClose(bh); } catch { } } blockHandles.Clear(); }
            fwdMode = false; wantFwd = false;
            handles.Clear(); threads.Clear();
            lock (lk) { heap.Clear(); devices.Clear(); conns.Clear(); behind.Clear(); }
            if (was) timeEndPeriod(1);
        }

        // ---------- rules (from the UI) ----------
        public void SetDefaults(long downBps, long upBps)
        {
            lock (lk) { defDownBps = Math.Max(0, downBps); defUpBps = Math.Max(0, upBps); ApplyRules(); }
        }

        // down/up: -1 = the default limit, 0 = no limit, otherwise bits per second.
        public void SetDevice(string ip, long downBps, long upBps, bool block)
        {
            uint v;
            try { v = ToUint(ip); } catch { return; }
            lock (lk)
            {
                rules[v] = new long[] { downBps, upBps };
                if (block) blocked.Add(v); else blocked.Remove(v);
                ApplyRules();
            }
        }

        void ApplyRules()
        {
            foreach (Device d in devices.Values) Configure(d);
            SyncBlocks();
        }

        void Configure(Device d)
        {
            long[] r;
            long down = defDownBps, up = defUpBps;
            if (rules.TryGetValue(d.Ip, out r))
            {
                if (r[0] >= 0) down = r[0];
                if (r[1] >= 0) up = r[1];
            }
            d.Down.Bps = down; d.Up.Bps = up;
            d.Blocked = blocked.Contains(d.Ip);
        }

        public Dictionary<string, DeviceStats> Snapshot()
        {
            Dictionary<string, DeviceStats> res = new Dictionary<string, DeviceStats>();
            lock (lk)
            {
                UpdateRates();
                foreach (Device d in devices.Values)
                {
                    DeviceStats s = new DeviceStats();
                    s.BytesDown = d.Stats.BytesDown; s.BytesUp = d.Stats.BytesUp;
                    s.RateDown = d.Stats.RateDown; s.RateUp = d.Stats.RateUp;
                    s.DroppedDown = d.Stats.DroppedDown; s.DroppedUp = d.Stats.DroppedUp;
                    res[ToStr(d.Ip)] = s;
                }
            }
            return res;
        }

        void UpdateRates()
        {
            double now = Now, dt = now - lastRateAt;
            if (dt < 0.5) return;
            foreach (Device d in devices.Values)
            {
                d.Stats.RateDown = (d.Stats.BytesDown - d.LastDown) * 8 / dt;
                d.Stats.RateUp = (d.Stats.BytesUp - d.LastUp) * 8 / dt;
                d.LastDown = d.Stats.BytesDown; d.LastUp = d.Stats.BytesUp;
            }
            lastRateAt = now;
        }

        // ---------- packet path ----------
        // Packets are taken in batches (up to 255 per call); the ones that may pass now go back in one
        // batch as well. One call per packet falls behind at full speed and shows up as latency.
        // Packets seen on each path so far (for the diagnostics log).
        public string Probe()
        {
            int n; lock (flowLk) n = flows.Count;
            return "device packets " + Interlocked.Read(ref cUp) + ", replies at the internet adapter " + Interlocked.Read(ref cWan) +
                " (" + Interlocked.Read(ref cWanMapped) + " matched to a device), replies after sharing " + Interlocked.Read(ref cDownLocal) +
                ", forwarded " + Interlocked.Read(ref cFwd) + ", connections known " + n + (wanPath ? "" : " (no internet-adapter path)") +
                "; TTL fixed here " + Interlocked.Read(ref cTtl) + (fwdMode ? "; limiting at the forward layer" : "") + "; IPv6 stopped " + Interlocked.Read(ref cV6) + " (" + Interlocked.Read(ref cV6Bytes) / 1024 + " KB)" +
                "; slowed " + Interlocked.Read(ref cHeld) + ", dropped " + Interlocked.Read(ref cDrop) + "; " + Limits();
        }

        // Limits in force per device (diagnostics log).
        string Limits()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            lock (lk)
            {
                sb.Append("default ").Append(defDownBps / 1000).Append("/").Append(defUpBps / 1000).Append(" kbps");
                foreach (Device d in devices.Values)
                    sb.Append(", ").Append(ToStr(d.Ip)).Append(" ").Append(d.Down.Bps / 1000).Append("/").Append(d.Up.Bps / 1000)
                      .Append(d.Blocked ? " blocked" : "").Append(" (").Append(d.Stats.BytesDown / 1048576).Append(" MB down, delivered ").Append(d.Delivered / 1048576).Append(" MB, ").Append(d.Stats.BytesUp / 1048576).Append(" MB up)");
            }
            return sb.ToString();
        }

        static ulong FlowKey(int proto, uint ip, int port) { return ((ulong)proto << 48) | ((ulong)ip << 16) | (uint)port; }

        // Remembers "device talks to server:port" from a device's packet.
        void Learn(byte[] b, int off, int len, uint client)
        {
            int ihl = (b[off] & 15) * 4, proto = b[off + 9];
            if ((proto != 6 && proto != 17) || ihl + 4 > len) return;
            ulong key = FlowKey(proto, ToUint(b, off + 16), (b[off + ihl + 2] << 8) | b[off + ihl + 3]);
            lock (flowLk)
            {
                if (flows.Count > 200000) flows.Clear();
                flows[key] = client;
            }
        }

        // The device a reply (arriving for this PC's address) is for, or 0.
        uint DeviceOf(byte[] b, int off, int len)
        {
            int ihl = (b[off] & 15) * 4, proto = b[off + 9];
            if ((proto != 6 && proto != 17) || ihl + 4 > len) return 0;
            ulong key = FlowKey(proto, ToUint(b, off + 12), (b[off + ihl] << 8) | b[off + ihl + 1]);
            uint c;
            lock (flowLk) return flows.TryGetValue(key, out c) ? c : 0;
        }

        // The device an upload (leaving with this PC's address, after sharing) came from, or 0.
        uint DeviceOfUpload(byte[] b, int off, int len)
        {
            int ihl = (b[off] & 15) * 4, proto = b[off + 9];
            if ((proto != 6 && proto != 17) || ihl + 4 > len) return 0;
            ulong key = FlowKey(proto, ToUint(b, off + 16), (b[off + ihl + 2] << 8) | b[off + ihl + 3]);
            uint c;
            lock (flowLk) return flows.TryGetValue(key, out c) ? c : 0;
        }

        void RecvLoop(IntPtr h, int path)
        {
            const int A = WinDivert.AddrSize;
            byte[] buf = new byte[WinDivert.BatchMax * 1600 + 0x10000];
            byte[] addr = new byte[WinDivert.BatchMax * A];
            byte[] outBuf = new byte[buf.Length];
            byte[] outAddr = new byte[addr.Length];
            uint len, sent;
            while (running)
            {
                uint addrLen = (uint)addr.Length;
                if (!WinDivert.WinDivertRecvEx(h, buf, (uint)buf.Length, out len, 0, addr, ref addrLen, IntPtr.Zero))
                {
                    if (!running) break;
                    continue;
                }
                int n = (int)(addrLen / A), off = 0, outLen = 0, outN = 0;
                bool held = false;
                for (int i = 0; i < n && off + 20 <= len; i++)
                {
                    int plen = (buf[off] >> 4) == 4 ? (buf[off + 2] << 8) | buf[off + 3]
                        : (buf[off] >> 4) == 6 && off + 40 <= len ? 40 + ((buf[off + 4] << 8) | buf[off + 5]) : (int)len - off;
                    if (plen < 20 || off + plen > len) plen = (int)len - off;
                    int v = path == 2 ? Watch(buf, off, plen)
                        : path == 5 ? Deliver(buf, off, plen)
                        : path == 4 ? V6(plen)
                        : Classify(h, buf, off, plen, addr, i * A, path);   // 0 pass, 1 held, 2 dropped
                    if (v == 0)
                    {
                        Buffer.BlockCopy(buf, off, outBuf, outLen, plen);
                        Buffer.BlockCopy(addr, i * A, outAddr, outN * A, A);
                        outLen += plen; outN++;
                    }
                    else if (v == 1) held = true;
                    off += plen;
                }
                if (outN > 0 && path != 2 && path != 5) WinDivert.WinDivertSendEx(h, outBuf, (uint)outLen, out sent, 0, outAddr, (uint)(outN * A), IntPtr.Zero);
                if (held) wake.Set();
            }
        }

        long cV6, cV6Bytes, cTtl;
        int V6(int len) { Interlocked.Increment(ref cV6); Interlocked.Add(ref cV6Bytes, len); return 2; }

        // Forwarded device packets (sniffed copies): only learnt from.
        int Watch(byte[] buf, int off, int len)
        {
            if (len >= 20 && (buf[off] >> 4) == 4)
            {
                Interlocked.Increment(ref cFwd);
                uint src = ToUint(buf, off + 12);
                if (src >= netFirst && src <= netLast && src != hostIp) Learn(buf, off, len, src);
            }
            return 2;
        }

        // Decides one packet: 0 = send on now, 1 = held back by the speed limit, 2 = dropped.
        // path 0: packets of the hotspot network; path 1: replies arriving on the internet adapter;
        // path 3: the devices' uploads leaving on the internet adapter.
        int Classify(IntPtr h, byte[] buf, int off, int len, byte[] addrs, int addrOff, int path)
        {
            if (len < 20 || (buf[off] >> 4) != 4) return 0;
            uint src = ToUint(buf, off + 12), dst = ToUint(buf, off + 16);
            bool up;
            uint ip;
            if (path == 1)
            {
                Interlocked.Increment(ref cWan);
                if (buf[off + 8] <= 1)
                {
                    buf[off + 8] = (byte)TtlRepair.NewTtl;
                    TtlRepair.SetHeaderChecksum(buf, off, (buf[off] & 15) * 4);
                    Interlocked.Increment(ref cTtl);
                }
                ip = DeviceOf(buf, off, len);
                if (ip == 0) return 0;                       // this PC's own traffic
                Interlocked.Increment(ref cWanMapped);
                if (fwdMode) return 0;                       // limited at the forward layer instead
                up = false;
            }
            else if (path == 6)
            {
                // replies Windows forwards to a device (forward-layer limiting)
                ip = dst;
                if (dst < netFirst || dst > netLast || dst == hostIp) return 0;
                up = false;
            }
            else if (path == 3)
            {
                Interlocked.Increment(ref cWanUp);
                ip = DeviceOfUpload(buf, off, len);
                if (ip == 0) return 0;                       // this PC's own traffic
                Interlocked.Increment(ref cWanUpMapped);
                up = true;
            }
            else
            {
                up = src >= netFirst && src <= netLast && src != hostIp;
                ip = up ? src : dst;
                if (!up && !(dst >= netFirst && dst <= netLast && dst != hostIp)) return 0;
                if (up)
                {
                    Interlocked.Increment(ref cUp); Learn(buf, off, len, src);
                    if (wanPath) { lock (lk) { Device dd; if (devices.TryGetValue(src, out dd) && dd.Blocked) return 2; } return 0; }   // paced through the ACKs at the internet adapter
                }
                else
                {
                    Interlocked.Increment(ref cDownLocal);
                    if (wanPath) return 0;                   // downloads are limited at the internet adapter
                }
            }
            // Uploads: Windows sends the devices' shared packets out below the network layer, so they cannot
            // be held. The ACKs coming back are limited instead: a device only learns that its data arrived
            // at the upload rate (the ACK number is lowered to what the rate allows, the rest is sent later
            // by SendLoop), so its TCP cannot send faster than that.
            int payload = len, tcpOff = -1, tcpFlags = 0;
            uint ackNo = 0;
            ulong ackKey = 0;
            if ((path == 1 || path == 6) && buf[off + 9] == 6)
            {
                int ihl = (buf[off] & 15) * 4;
                if (ihl + 20 <= len)
                {
                    tcpOff = off + ihl;
                    payload = len - ihl - ((buf[tcpOff + 12] >> 4) * 4);
                    tcpFlags = buf[tcpOff + 13];
                    ackNo = ToUint(buf, tcpOff + 8);
                    ackKey = ((ulong)src << 32) | ((ulong)((buf[tcpOff] << 8) | buf[tcpOff + 1]) << 16) | (uint)((buf[tcpOff + 2] << 8) | buf[tcpOff + 3]);
                }
            }
            lock (lk)
            {
                Device d;
                if (!devices.TryGetValue(ip, out d))
                {
                    d = new Device(); d.Ip = ip; Configure(d); devices[ip] = d;
                }
                if (d.Blocked) { if (up) d.Stats.DroppedUp++; else d.Stats.DroppedDown++; return 2; }
                if (tcpOff >= 0 && (tcpFlags & 0x10) != 0)
                {
                    if (!AckLimit(d, h, buf, off, len, tcpOff, tcpFlags, ackNo, ackKey, payload, addrs, addrOff)) { cHeld++; return 2; }
                }
                double now = Now, due = now;
                Lane lane = up ? d.Up : d.Down, heldLane = null;
                int heldLen = len;
                // the packet itself (download on path 1, either direction on path 0)
                if (lane.Bps > 0 && (up || payload > 0 || (path != 1 && path != 6)))
                {
                    double burst = BurstOf(lane.Bps);
                    if (lane.NextFree < now - burst) lane.NextFree = now - burst;
                    double dd = Math.Max(now, lane.NextFree);
                    if (dd - now > DelayOf(lane.Bps) || lane.Queued + len > MaxQueueBytes)
                    {
                        if (up) d.Stats.DroppedUp++; else d.Stats.DroppedDown++;
                        cDrop++;
                        return 2;
                    }
                    lane.NextFree = dd + len * 8.0 / lane.Bps;
                    if (dd > due) { due = dd; heldLane = lane; }
                }
                if (up) d.Stats.BytesUp += len; else d.Stats.BytesDown += len;
                if (path == 6) d.Delivered += len;   // the copies seen after reinjection here are not counted
                if (heldLane == null || due <= now) return 0;
                Held x = new Held();
                x.Due = due; x.Len = len; x.QLen = heldLen; x.Handle = h; x.Lane = heldLane;
                x.Data = new byte[len]; Buffer.BlockCopy(buf, off, x.Data, 0, len);
                x.Addr = new byte[WinDivert.AddrSize]; Buffer.BlockCopy(addrs, addrOff, x.Addr, 0, WinDivert.AddrSize);
                x.Seq = seq++;
                heldLane.Queued += heldLen;
                cHeld++;
                Push(x);
                return 1;
            }
        }

        // ---------- upload limit through ACKs ----------
        class Conn
        {
            public uint Sent, Real;          // ACK number given to the device / sent by the server
            public byte[] Tpl; public int TplLen; public byte[] Addr; public IntPtr H;   // last bare ACK
            public Device Dev;
            public int Ws = -1;              // the server's window scale (from its SYN-ACK), -1 = not seen
        }
        readonly Dictionary<ulong, Conn> conns = new Dictionary<ulong, Conn>();   // under lk
        readonly HashSet<ulong> behind = new HashSet<ulong>();                     // conns with Real != Sent

        static bool After(uint a, uint b) { return (int)(a - b) > 0; }

        void Fill(Lane l, double now)
        {
            double cap = Math.Max(4500, l.Bps / 8.0 * 0.05);
            if (l.LastFill <= 0) { l.LastFill = now; l.Tokens = cap; return; }
            l.Tokens = Math.Min(cap, l.Tokens + (now - l.LastFill) * l.Bps / 8.0);
            l.LastFill = now;
        }

        // Sets the ACK number of a TCP packet, keeping the checksum right (RFC 1624).
        static void SetAck(byte[] b, int t, uint ack)
        {
            int sum = ~((b[t + 16] << 8) | b[t + 17]) & 0xFFFF;
            for (int k = 0; k < 2; k++)
            {
                int o = t + 8 + k * 2;
                int oldW = (b[o] << 8) | b[o + 1];
                int newW = (int)((ack >> (16 - k * 16)) & 0xFFFF);
                sum += (~oldW & 0xFFFF) + newW;
            }
            while ((sum >> 16) != 0) sum = (sum & 0xFFFF) + (sum >> 16);
            sum = ~sum & 0xFFFF;
            b[t + 16] = (byte)(sum >> 8); b[t + 17] = (byte)sum;
            b[t + 8] = (byte)(ack >> 24); b[t + 9] = (byte)(ack >> 16); b[t + 10] = (byte)(ack >> 8); b[t + 11] = (byte)ack;
        }

        // The window scale option of a SYN-ACK (0 when it has none).
        static int WindowScale(byte[] b, int t, int tcpLen)
        {
            int end = t + Math.Min(tcpLen, (b[t + 12] >> 4) * 4), i = t + 20;
            while (i < end)
            {
                int kind = b[i];
                if (kind == 0) break;
                if (kind == 1) { i++; continue; }
                if (i + 1 >= end) break;
                int l = b[i + 1];
                if (l < 2) break;
                if (kind == 3 && l == 3 && i + 2 < end) return Math.Min(14, (int)b[i + 2]);
                i += l;
            }
            return 0;
        }

        // Keeps the window the server offers the device small (about 0.3 s at the upload rate), so the device
        // does not pile seconds of data into its send buffer: speed tests count that buffer as "uploaded".
        void ClampWindow(Conn c, byte[] b, int t)
        {
            if (c.Ws < 0 || c.Dev.Up.Bps <= 0) return;
            long want = Math.Max(4 * 1460, c.Dev.Up.Bps / 8 * 3 / 10);
            int w = (int)Math.Max(1, want >> c.Ws);
            int cur = (b[t + 14] << 8) | b[t + 15];
            if (cur <= w) return;
            int sum = ~((b[t + 16] << 8) | b[t + 17]) & 0xFFFF;
            sum += (~cur & 0xFFFF) + w;
            while ((sum >> 16) != 0) sum = (sum & 0xFFFF) + (sum >> 16);
            sum = ~sum & 0xFFFF;
            b[t + 16] = (byte)(sum >> 8); b[t + 17] = (byte)sum;
            b[t + 14] = (byte)(w >> 8); b[t + 15] = (byte)w;
        }

        // Returns false when the packet is dropped (a bare ACK whose news is sent later). Called under lk.
        bool AckLimit(Device d, IntPtr h, byte[] buf, int off, int len, int t, int flags, uint ack, ulong key, int payload, byte[] addrs, int addrOff)
        {
            Conn c;
            if ((flags & 0x06) != 0 || d.Up.Bps <= 0)
            {
                // SYN/RST, or no upload limit: follow the connection, count, pass unchanged
                if (conns.TryGetValue(key, out c))
                {
                    if (After(ack, c.Real)) { d.Stats.BytesUp += ack - c.Real; c.Real = ack; }
                    c.Sent = c.Real; behind.Remove(key);
                    if ((flags & 0x04) != 0) conns.Remove(key);
                }
                else if ((flags & 0x04) == 0) { if (conns.Count > 50000) { conns.Clear(); behind.Clear(); } c = new Conn(); c.Sent = c.Real = ack; c.Dev = d; conns[key] = c; }
                if (c != null && (flags & 0x02) != 0) c.Ws = WindowScale(buf, t, len - (t - off));
                return true;
            }
            if (!conns.TryGetValue(key, out c))
            {
                if (conns.Count > 50000) { conns.Clear(); behind.Clear(); }
                c = new Conn(); c.Sent = c.Real = ack; c.Dev = d; conns[key] = c;
                return true;
            }
            if (After(ack, c.Real)) c.Real = ack;
            double now = Now;
            Fill(d.Up, now);
            uint want = c.Real - c.Sent;
            uint take = (uint)Math.Min((double)want, Math.Max(0, d.Up.Tokens));
            c.Sent += take; d.Up.Tokens -= take; d.Stats.BytesUp += take;
            bool fin = (flags & 0x01) != 0;
            if (c.Sent != c.Real) behind.Add(key); else behind.Remove(key);
            if (payload <= 0 && !fin)
            {
                // keep the newest bare ACK as the model for the ones sent later
                if (c.Tpl == null || c.Tpl.Length < len) c.Tpl = new byte[Math.Max(len, 80)];
                Buffer.BlockCopy(buf, off, c.Tpl, 0, len); c.TplLen = len; c.H = h;
                if (c.Addr == null) c.Addr = new byte[WinDivert.AddrSize];
                Buffer.BlockCopy(addrs, addrOff, c.Addr, 0, WinDivert.AddrSize);
                if (take == 0 && want != 0) return false;            // nothing new for the device yet
            }
            if (ack != c.Sent && After(ack, c.Sent)) SetAck(buf, t, c.Sent);
            ClampWindow(c, buf, t);
            if (fin) { conns.Remove(key); behind.Remove(key); }
            return true;
        }

        // Sends the ACK news the upload rate allows by now. Called under lk; returns packets to send.
        void PumpAcks(List<Held> outList)
        {
            if (behind.Count == 0) return;
            double now = Now;
            List<ulong> done = null;
            foreach (ulong key in behind)
            {
                Conn c;
                if (!conns.TryGetValue(key, out c) || c.Tpl == null || c.Dev.Up.Bps <= 0)
                {
                    if (c != null && c.Dev.Up.Bps <= 0) c.Sent = c.Real;
                    (done ?? (done = new List<ulong>())).Add(key); continue;
                }
                Fill(c.Dev.Up, now);
                uint want = c.Real - c.Sent;
                double tk = c.Dev.Up.Tokens;
                if (tk < Math.Min(want, 1400u)) continue;           // wait for at least a segment's worth
                uint take = (uint)Math.Min((double)want, tk);
                c.Sent += take; c.Dev.Up.Tokens -= take; c.Dev.Stats.BytesUp += take;
                Held x = new Held();
                x.Data = new byte[c.TplLen]; Buffer.BlockCopy(c.Tpl, 0, x.Data, 0, c.TplLen); x.Len = c.TplLen;
                SetAck(x.Data, (x.Data[0] & 15) * 4, c.Sent);
                ClampWindow(c, x.Data, (x.Data[0] & 15) * 4);
                x.Addr = c.Addr; x.Handle = c.H;
                outList.Add(x);
                if (c.Sent == c.Real) (done ?? (done = new List<ulong>())).Add(key);
            }
            if (done != null) foreach (ulong k in done) behind.Remove(k);
        }

        void SendLoop()
        {
            List<Held> ready = new List<Held>();
            while (running)
            {
                if (wantFwd) StartForwardMode();
                int wait = 50;
                lock (lk)
                {
                    double now = Now;
                    while (heap.Count > 0 && heap[0].Due <= now + 0.0005)
                    {
                        Held x = Pop();
                        x.Lane.Queued -= x.QLen;
                        ready.Add(x);
                    }
                    if (heap.Count > 0) wait = Math.Max(1, Math.Min(50, (int)((heap[0].Due - now) * 1000)));
                    PumpAcks(ready);
                    if (behind.Count > 0) wait = Math.Min(wait, 5);
                }
                foreach (Held x in ready)
                {
                    if (x.Data == null) continue;
                    uint sent;
                    WinDivert.WinDivertSend(x.Handle, x.Data, (uint)x.Len, out sent, x.Addr);
                }
                ready.Clear();
                wake.WaitOne(wait);
            }
        }

        // ---------- min-heap on (Due, Seq) ----------
        static bool Less(Held a, Held b) { return a.Due < b.Due || (a.Due == b.Due && a.Seq < b.Seq); }

        void Push(Held x)
        {
            heap.Add(x);
            int i = heap.Count - 1;
            while (i > 0)
            {
                int p = (i - 1) / 2;
                if (!Less(heap[i], heap[p])) break;
                Held t = heap[i]; heap[i] = heap[p]; heap[p] = t; i = p;
            }
        }

        Held Pop()
        {
            Held top = heap[0];
            Held last = heap[heap.Count - 1];
            heap.RemoveAt(heap.Count - 1);
            if (heap.Count > 0)
            {
                heap[0] = last;
                int i = 0;
                while (true)
                {
                    int l = 2 * i + 1, r = l + 1, m = i;
                    if (l < heap.Count && Less(heap[l], heap[m])) m = l;
                    if (r < heap.Count && Less(heap[r], heap[m])) m = r;
                    if (m == i) break;
                    Held t = heap[i]; heap[i] = heap[m]; heap[m] = t; i = m;
                }
            }
            return top;
        }
    }
}
