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
        public const int LayerForward = 1;
        public const int AddrSize = 80;   // sizeof(WINDIVERT_ADDRESS)

        [DllImport("WinDivert.dll", SetLastError = true, CharSet = CharSet.Ansi)]
        public static extern IntPtr WinDivertOpen(string filter, int layer, short priority, ulong flags);

        [DllImport("WinDivert.dll", SetLastError = true)]
        public static extern bool WinDivertRecv(IntPtr handle, byte[] packet, uint packetLen, out uint recvLen, byte[] addr);

        [DllImport("WinDivert.dll", SetLastError = true)]
        public static extern bool WinDivertSend(IntPtr handle, byte[] packet, uint packetLen, out uint sendLen, byte[] addr);

        [DllImport("WinDivert.dll", SetLastError = true)]
        public static extern bool WinDivertShutdown(IntPtr handle, int how);

        [DllImport("WinDivert.dll", SetLastError = true)]
        public static extern bool WinDivertClose(IntPtr handle);

        public static readonly IntPtr Invalid = new IntPtr(-1);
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
        }

        class Device
        {
            public uint Ip;
            public bool Blocked;
            public readonly Lane Down = new Lane(), Up = new Lane();
            public readonly DeviceStats Stats = new DeviceStats();
            public long LastDown, LastUp;
        }

        class Held
        {
            public double Due;
            public byte[] Data;
            public int Len;
            public byte[] Addr;
            public IntPtr Handle;
            public Lane Lane;
            public long Seq;
        }

        const double Burst = 0.06;          // seconds of traffic that may pass at once
        const double MaxDelay = 0.5;        // longer waits are dropped (TCP then slows down)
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
        public string Start(string first, string last, string host)
        {
            Stop();
            netFirst = ToUint(first); netLast = ToUint(last); hostIp = ToUint(host);
            string range = "{0} >= " + first + " and {0} <= " + last + " and {0} != " + host;
            string client = "((" + string.Format(range, "ip.SrcAddr") + ") or (" + string.Format(range, "ip.DstAddr") + "))";
            // Relayed traffic is in the forward layer; the network layer only needs what ICS might
            // terminate locally on the way through, never the device <-> this PC traffic (DNS, shares).
            string fwd = "ip and " + client;
            string net = "ip and " + client + " and ip.SrcAddr != " + host + " and ip.DstAddr != " + host;
            try
            {
                IntPtr h1 = WinDivert.WinDivertOpen(fwd, WinDivert.LayerForward, 0, 0);
                if (h1 == WinDivert.Invalid) return "WinDivert could not start (error " + Marshal.GetLastWin32Error() + ").";
                handles.Add(h1);
                IntPtr h2 = WinDivert.WinDivertOpen(net, WinDivert.LayerNetwork, 0, 0);
                if (h2 == WinDivert.Invalid) { Stop(); return "WinDivert could not start (error " + Marshal.GetLastWin32Error() + ")."; }
                handles.Add(h2);
            }
            catch (DllNotFoundException) { Stop(); return "WinDivert.dll was not found next to the program."; }
            catch (BadImageFormatException) { Stop(); return "WinDivert does not match this Windows (64-bit Windows on x64 is needed)."; }
            catch (Exception ex) { Stop(); return ex.Message; }

            running = true;
            timeBeginPeriod(1);
            foreach (IntPtr h in handles)
            {
                IntPtr hh = h;
                Thread t = new Thread(delegate() { RecvLoop(hh); });
                t.IsBackground = true; t.Priority = ThreadPriority.AboveNormal; t.Name = "shaper-recv";
                threads.Add(t); t.Start();
            }
            Thread s = new Thread(SendLoop);
            s.IsBackground = true; s.Priority = ThreadPriority.AboveNormal; s.Name = "shaper-send";
            threads.Add(s); s.Start();
            return null;
        }

        public void Stop()
        {
            bool was = running;
            running = false;
            foreach (IntPtr h in handles) { try { WinDivert.WinDivertShutdown(h, 3); } catch { } }
            wake.Set();
            foreach (Thread t in threads) { try { t.Join(1500); } catch { } }
            foreach (IntPtr h in handles) { try { WinDivert.WinDivertClose(h); } catch { } }
            handles.Clear(); threads.Clear();
            lock (lk) { heap.Clear(); devices.Clear(); }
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
        void RecvLoop(IntPtr h)
        {
            byte[] buf = new byte[0xFFFF];
            byte[] addr = new byte[WinDivert.AddrSize];
            uint len;
            while (running)
            {
                if (!WinDivert.WinDivertRecv(h, buf, (uint)buf.Length, out len, addr))
                {
                    if (!running) break;
                    continue;
                }
                if (len < 20 || (buf[0] >> 4) != 4) { Pass(h, buf, len, addr); continue; }
                uint src = ToUint(buf, 12), dst = ToUint(buf, 16);
                bool up = src >= netFirst && src <= netLast && src != hostIp;
                uint ip = up ? src : dst;
                if (!up && !(dst >= netFirst && dst <= netLast && dst != hostIp)) { Pass(h, buf, len, addr); continue; }

                Held held = null;
                lock (lk)
                {
                    Device d;
                    if (!devices.TryGetValue(ip, out d))
                    {
                        d = new Device(); d.Ip = ip; Configure(d); devices[ip] = d;
                    }
                    Lane lane = up ? d.Up : d.Down;
                    if (d.Blocked) { if (up) d.Stats.DroppedUp++; else d.Stats.DroppedDown++; continue; }
                    if (lane.Bps <= 0)
                    {
                        if (up) d.Stats.BytesUp += len; else d.Stats.BytesDown += len;
                    }
                    else
                    {
                        double now = Now;
                        if (lane.NextFree < now - Burst) lane.NextFree = now - Burst;
                        double due = Math.Max(now, lane.NextFree);
                        if (due - now > MaxDelay || lane.Queued + len > MaxQueueBytes)
                        {
                            if (up) d.Stats.DroppedUp++; else d.Stats.DroppedDown++;
                            continue;
                        }
                        lane.NextFree = due + len * 8.0 / lane.Bps;
                        if (up) d.Stats.BytesUp += len; else d.Stats.BytesDown += len;
                        if (due > now)
                        {
                            held = new Held();
                            held.Due = due; held.Len = (int)len; held.Handle = h; held.Lane = lane;
                            held.Data = new byte[len]; Buffer.BlockCopy(buf, 0, held.Data, 0, (int)len);
                            held.Addr = (byte[])addr.Clone();
                            held.Seq = seq++;
                            lane.Queued += (int)len;
                            Push(held);
                        }
                    }
                }
                if (held != null) wake.Set();
                else Pass(h, buf, len, addr);
            }
        }

        static void Pass(IntPtr h, byte[] buf, uint len, byte[] addr)
        {
            uint sent;
            WinDivert.WinDivertSend(h, buf, len, out sent, addr);
        }

        void SendLoop()
        {
            List<Held> ready = new List<Held>();
            while (running)
            {
                int wait = 50;
                lock (lk)
                {
                    double now = Now;
                    while (heap.Count > 0 && heap[0].Due <= now + 0.0005)
                    {
                        Held x = Pop();
                        x.Lane.Queued -= x.Len;
                        ready.Add(x);
                    }
                    if (heap.Count > 0) wait = Math.Max(1, Math.Min(50, (int)((heap[0].Due - now) * 1000)));
                }
                foreach (Held x in ready)
                {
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
