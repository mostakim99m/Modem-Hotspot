using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Modem Hotspot")]
[assembly: AssemblyProduct("Modem Hotspot")]
[assembly: AssemblyCompany("Mostakim Alam")]
[assembly: AssemblyCopyright("Developed by Mostakim Alam")]
[assembly: AssemblyVersion("4.5.0.0")]
[assembly: AssemblyFileVersion("4.5.0.0")]

namespace ModemHotspot
{
    static class Program
    {
        public const string ShowEventName = "ModemHotspot_Mostakim_Alam_Show";
        public const string ExitEventName = "ModemHotspot_Mostakim_Alam_Exit";

        [STAThread]
        static int Main(string[] args)
        {
            bool admin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
            if (!admin)
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, JoinArgs(args));
                    psi.UseShellExecute = true;
                    psi.Verb = "runas";
                    Process.Start(psi);
                }
                catch { MessageBox.Show("Administrator permission is required.", AppInfo.Name); }
                return 0;
            }

            // Used by the build to check the speed limiter on a test machine:
            // --shaper-test <ip> <kbps> <seconds> <result file>
            if (args.Length >= 5 && args[0] == "--shaper-test") return ShaperTest(args);

            // "--exit": the installer asks a running copy to turn the hotspot off and close.
            if (Array.IndexOf(args, "--exit") >= 0)
            {
                try
                {
                    using (EventWaitHandle ev = EventWaitHandle.OpenExisting(ExitEventName)) ev.Set();
                    using (Mutex wait = new Mutex(false, "ModemHotspot_Mostakim_Alam_Single"))
                    {
                        try { if (wait.WaitOne(20000)) wait.ReleaseMutex(); } catch (AbandonedMutexException) { }
                    }
                }
                catch { }
                return 0;
            }

            bool autostart = Array.IndexOf(args, "--autostart") >= 0;
            bool demo = Array.IndexOf(args, "--demo") >= 0;

            bool created;
            using (Mutex mtx = new Mutex(true, "ModemHotspot_Mostakim_Alam_Single", out created))
            {
                if (!created)
                {
                    // Already running: bring that window forward instead.
                    if (!autostart)
                    {
                        try { using (EventWaitHandle ev = EventWaitHandle.OpenExisting(ShowEventName)) ev.Set(); }
                        catch { MessageBox.Show("Modem Hotspot is already running. Check the system tray.", AppInfo.Name); }
                    }
                    return 0;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                MainForm main = new MainForm(autostart, demo);
                main.DemoSettings = demo && Array.IndexOf(args, "--settings") >= 0;
                main.DemoReport = !demo ? 0 : Array.IndexOf(args, "--stats") >= 0 ? 1 : Array.IndexOf(args, "--sites") >= 0 ? 2 : 0;
                Application.Run(main);
            }
            return 0;
        }

        static string JoinArgs(string[] args)
        {
            StringBuilder sb = new StringBuilder();
            foreach (string a in args) sb.Append(" \"").Append(a.Replace("\"", "")).Append('"');
            return sb.ToString().Trim();
        }

        static int ShaperTest(string[] args)
        {
            string ip = args[1];
            int kbps = int.Parse(args[2]);
            int seconds = int.Parse(args[3]);
            string file = args[4];
            Shaper s = new Shaper();
            string err = s.Start(ip, ip, "0.0.0.0");
            if (err != null) { File.WriteAllText(file, "ERR " + err); return 1; }
            s.SetDefaults(kbps * 1000L, kbps * 1000L);
            File.WriteAllText(file, "STARTED");
            Thread.Sleep(seconds * 1000);
            List<string> lines = new List<string>();
            foreach (KeyValuePair<string, DeviceStats> kv in s.Snapshot())
                lines.Add(kv.Key + " down=" + kv.Value.BytesDown + " up=" + kv.Value.BytesUp +
                          " dropped=" + (kv.Value.DroppedDown + kv.Value.DroppedUp));
            s.Stop();
            lines.Add("OK");
            File.WriteAllLines(file, lines.ToArray());
            return 0;
        }
    }
}
