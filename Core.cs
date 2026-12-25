using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ModemHotspot
{
    static class AppInfo
    {
        public const string Name = "Modem Hotspot";
        public static readonly string Version = typeof(AppInfo).Assembly.GetName().Version.ToString(2);
        public const string Developer = "Mostakim Alam";
    }

    // Per-device rule, kept by MAC address (a device's IP can change).
    class DeviceRule
    {
        public string Name = "";      // custom name, "" = the detected one
        public int DownKbps = -1;     // -1 = default limit, 0 = no limit
        public int UpKbps = -1;
        public bool Blocked;
    }

    class Settings
    {
        public string Ssid = "MyHotspot";
        public string Pass = "12345678";
        public string Modem = "";
        public bool AutoStart = false;        // start the hotspot when the app opens
        public bool StartWithWindows = false;
        public bool StartMinimized = false;   // open in the tray when started with Windows
        public bool CloseToTray = true;
        public bool Notify = true;            // tray message when a device connects
        public int Theme = 0;                 // 0 = follow Windows, 1 = light, 2 = dark
        public int DownKbps = 0;              // default limit per device, 0 = none
        public int UpKbps = 0;
        public int AutoOffMin = 0;            // turn off after this many idle minutes, 0 = never
        public int Mode = 0;                  // 0 = Wi-Fi Direct, 1 = Windows Mobile Hotspot
        public bool AdBlock = false;
        public bool BlockSocial = false;
        public int MaxClients = 0;            // 0 = no limit
        public bool LogSites = false;         // sites visited (names looked up) per device
        public bool CountUsage = true;        // data per device per day, for the statistics
        public Dictionary<string, DeviceRule> Devices = new Dictionary<string, DeviceRule>(StringComparer.OrdinalIgnoreCase);

        static string FilePath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ModemHotspot.ini"); }
        }

        static int Int(string v, int def)
        {
            int i;
            return int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out i) ? i : def;
        }

        public static Settings Load()
        {
            Settings s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                bool themeSet = false;
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    string k = line.Substring(0, i).Trim();
                    string v = line.Substring(i + 1);
                    switch (k)
                    {
                        case "Ssid": if (v.Length > 0) s.Ssid = v; break;
                        case "Pass": if (v.Length > 0) s.Pass = v; break;
                        case "Modem": s.Modem = v; break;
                        case "AutoStart": s.AutoStart = v == "1"; break;
                        case "StartWithWindows": s.StartWithWindows = v == "1"; break;
                        case "StartMinimized": s.StartMinimized = v == "1"; break;
                        case "CloseToTray": s.CloseToTray = v == "1"; break;
                        case "Notify": s.Notify = v == "1"; break;
                        case "Theme": s.Theme = Math.Max(0, Math.Min(2, Int(v, 0))); themeSet = true; break;
                        case "Dark": if (!themeSet) s.Theme = v == "1" ? 2 : 1; break;   // 1.x setting
                        case "DownKbps": s.DownKbps = Math.Max(0, Int(v, 0)); break;
                        case "UpKbps": s.UpKbps = Math.Max(0, Int(v, 0)); break;
                        case "AutoOffMin": s.AutoOffMin = Math.Max(0, Int(v, 0)); break;
                        case "Mode": s.Mode = Int(v, 0) == 1 ? 1 : 0; break;
                        case "AdBlock": s.AdBlock = v == "1"; break;
                        case "BlockSocial": s.BlockSocial = v == "1"; break;
                        case "MaxClients": s.MaxClients = Math.Max(0, Math.Min(100, Int(v, 0))); break;
                        case "LogSites": s.LogSites = v == "1"; break;
                        case "CountUsage": s.CountUsage = v == "1"; break;
                        case "Device":
                            {
                                // mac|down|up|blocked|name
                                string[] p = v.Split(new char[] { '|' }, 5);
                                if (p.Length < 4 || p[0].Length == 0) break;
                                DeviceRule r = new DeviceRule();
                                r.DownKbps = Int(p[1], -1); r.UpKbps = Int(p[2], -1); r.Blocked = p[3] == "1";
                                r.Name = p.Length > 4 ? p[4] : "";
                                s.Devices[p[0]] = r;
                                break;
                            }
                    }
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            try
            {
                List<string> l = new List<string>();
                l.Add("Ssid=" + Ssid);
                l.Add("Pass=" + Pass);
                l.Add("Modem=" + Modem);
                l.Add("AutoStart=" + (AutoStart ? "1" : "0"));
                l.Add("StartWithWindows=" + (StartWithWindows ? "1" : "0"));
                l.Add("StartMinimized=" + (StartMinimized ? "1" : "0"));
                l.Add("CloseToTray=" + (CloseToTray ? "1" : "0"));
                l.Add("Notify=" + (Notify ? "1" : "0"));
                l.Add("Theme=" + Theme);
                l.Add("DownKbps=" + DownKbps);
                l.Add("UpKbps=" + UpKbps);
                l.Add("AutoOffMin=" + AutoOffMin);
                l.Add("Mode=" + Mode);
                l.Add("AdBlock=" + (AdBlock ? "1" : "0"));
                l.Add("BlockSocial=" + (BlockSocial ? "1" : "0"));
                l.Add("MaxClients=" + MaxClients);
                l.Add("LogSites=" + (LogSites ? "1" : "0"));
                l.Add("CountUsage=" + (CountUsage ? "1" : "0"));
                foreach (KeyValuePair<string, DeviceRule> kv in Devices)
                {
                    DeviceRule r = kv.Value;
                    if (r.DownKbps < 0 && r.UpKbps < 0 && !r.Blocked && r.Name.Length == 0) continue;
                    l.Add("Device=" + kv.Key + "|" + r.DownKbps + "|" + r.UpKbps + "|" + (r.Blocked ? "1" : "0") + "|" + r.Name.Replace("\r", "").Replace("\n", ""));
                }
                File.WriteAllLines(FilePath, l.ToArray());
            }
            catch { }
        }

        public DeviceRule Rule(string mac)
        {
            DeviceRule r;
            if (mac == null) return new DeviceRule();
            if (!Devices.TryGetValue(mac, out r)) { r = new DeviceRule(); Devices[mac] = r; }
            return r;
        }
    }

    class ClientInfo
    {
        public string Ip;
        public string Mac;
        public string Name;
        public bool Online;
    }

    class HotspotEngine
    {
        public bool Running;
        Process svc;
        readonly object lk = new object();
        string svcMsg;
        readonly Dictionary<string, string> nameCache = new Dictionary<string, string>();

        // Starts a Wi-Fi Direct legacy access point (same technique MyPublicWiFi uses),
        // shares the chosen modem connection to it (ICS) and stays alive while the hotspot runs.
        // Like MyPublicWiFi's ICS mode it also: turns DHCP back on for the Wi-Fi Direct adapters before
        // sharing (a static address left from an earlier session breaks ICS), and keeps watching the
        // hotspot adapter: if it loses its ICS address (192.168.137.1) the address is put back with netsh,
        // and if Windows moves the hotspot to another Wi-Fi Direct adapter, sharing moves with it.
        const string ServiceScript = @"
param([string]$Ssid,[string]$Pass,[string]$Pub,[string]$Mode)
$ErrorActionPreference='Stop'
$p=$null; $tm=$null; $m=$null
$mobile = ($Mode -eq 'mobile')
# The app asks for a clean stop by creating this file (so the clean-up below runs, Mobile Hotspot included).
$stopFile = Join-Path $env:TEMP 'mh_stop.flag'
Remove-Item $stopFile -Force -ErrorAction SilentlyContinue
try {
  Add-Type -AssemblyName System.Runtime.WindowsRuntime
  $null=[Windows.Devices.WiFiDirect.WiFiDirectAdvertisementPublisher,Windows.Devices.WiFiDirect,ContentType=WindowsRuntime]
  $null=[Windows.Security.Credentials.PasswordCredential,Windows.Security.Credentials,ContentType=WindowsRuntime]
  function Wfd { @(Get-NetAdapter -IncludeHidden -ErrorAction SilentlyContinue | Where-Object { $_.InterfaceDescription -like '*Wi-Fi Direct Virtual*' }) }
  $before=@{}
  foreach($a in Wfd){
    $before[[string]$a.InterfaceGuid]=[string]$a.Status; Write-Output ('LOG before: ' + $a.Name + ' | ' + $a.InterfaceDescription + ' | ' + $a.Status)
    if($a.Status -eq 'Disabled'){ try { Enable-NetAdapter -Name $a.Name -Confirm:$false -ErrorAction Stop; Write-Output ('LOG enabled adapter: ' + $a.Name) } catch {} }
    try {
      $ipi = Get-NetIPInterface -InterfaceIndex $a.ifIndex -AddressFamily IPv4 -ErrorAction Stop
      if($ipi.Dhcp -ne 'Enabled'){ Set-NetIPInterface -InterfaceIndex $a.ifIndex -AddressFamily IPv4 -Dhcp Enabled -ErrorAction Stop; Write-Output ('LOG DHCP turned back on: ' + $a.Name) }
    } catch {}
  }
  if($mobile){
    # Windows' own Mobile Hotspot (Settings > Network > Mobile hotspot), shared from the chosen connection.
    $null=[Windows.Networking.Connectivity.NetworkInformation,Windows.Networking.Connectivity,ContentType=WindowsRuntime]
    $null=[Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager,Windows.Networking.NetworkOperators,ContentType=WindowsRuntime]
    $asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
    $asAction = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and -not $_.IsGenericMethod })[0]
    function Await($op, $type){ $t = $asTask.MakeGenericMethod($type).Invoke($null, @($op)); $t.Wait(-1) | Out-Null; $t.Result }
    function AwaitAction($op){ $t = $asAction.Invoke($null, @($op)); $t.Wait(-1) | Out-Null }
    $guid = [string](Get-NetAdapter -Name $Pub -ErrorAction Stop).InterfaceGuid
    $prof = $null
    foreach($cp in [Windows.Networking.Connectivity.NetworkInformation]::GetConnectionProfiles()){
      try { if($cp.NetworkAdapter -and ('{' + $cp.NetworkAdapter.NetworkAdapterId.ToString() + '}') -eq $guid){ $prof = $cp; break } } catch {}
    }
    if(-not $prof){ throw ('No Windows connection profile for ' + $Pub + '. Is it connected?') }
    $tm = [Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager]::CreateFromConnectionProfile($prof)
    if([string]$tm.TetheringOperationalState -eq 'On'){ $null = Await ($tm.StopTetheringAsync()) ([Windows.Networking.NetworkOperators.NetworkOperatorTetheringOperationResult]) }
    $ap = New-Object Windows.Networking.NetworkOperators.NetworkOperatorTetheringAccessPointConfiguration
    $ap.Ssid = $Ssid; $ap.Passphrase = $Pass
    AwaitAction ($tm.ConfigureAccessPointAsync($ap))
    $res = Await ($tm.StartTetheringAsync()) ([Windows.Networking.NetworkOperators.NetworkOperatorTetheringOperationResult])
    Write-Output ('LOG mobile hotspot: ' + $res.Status + ' ' + $res.AdditionalErrorMessage + ' (max devices ' + $tm.MaxClientCount + ')')
    if([string]$res.Status -ne 'Success'){ $tm=$null; throw ('Mobile Hotspot could not start: ' + $res.Status + ' ' + $res.AdditionalErrorMessage + '. Try the Wi-Fi Direct type in Settings.') }
  } else {
  $p = New-Object Windows.Devices.WiFiDirect.WiFiDirectAdvertisementPublisher
  $p.Advertisement.IsAutonomousGroupOwnerEnabled = $true
  $p.Advertisement.LegacySettings.IsEnabled = $true
  $p.Advertisement.LegacySettings.Ssid = $Ssid
  $c = New-Object Windows.Security.Credentials.PasswordCredential
  $c.Password = $Pass
  $p.Advertisement.LegacySettings.Passphrase = $c
  $p.Start()
  $ok=$false
  for($i=0;$i -lt 40;$i++){
    Start-Sleep -Milliseconds 250
    if([int]$p.Status -eq 1){ $ok=$true; break }
    if([int]$p.Status -eq 3){ break }
  }
  if(-not $ok){ throw ('Wi-Fi Direct hotspot could not start (status ' + $p.Status + '). Make sure WiFi is turned ON.') }
  }

  # The adapter of THIS access point: the Wi-Fi Direct adapter that appeared or came up after Start().
  # (Windows keeps several; sharing the wrong one gives devices an address but no internet.)
  $priv=$null
  for($i=0;$i -lt 60 -and -not $priv;$i++){
    $new = @(Wfd | Where-Object { $_.Status -eq 'Up' -and ((-not $before.ContainsKey([string]$_.InterfaceGuid)) -or $before[[string]$_.InterfaceGuid] -ne 'Up') })
    if($new.Count -ge 1){ $priv=$new[0].Name; Write-Output ('LOG hotspot adapter (came up): ' + $priv + ' | ' + $new[0].InterfaceDescription) }
    else { Start-Sleep -Milliseconds 250 }
  }
  if(-not $priv){
    $a = Wfd | Sort-Object @{Expression={$_.Status -eq 'Up'};Descending=$true} | Select-Object -First 1
    if($a){ $priv=$a.Name; Write-Output ('LOG hotspot adapter (guess, none came up): ' + $priv + ' | ' + $a.Status) }
  }
  foreach($a in Wfd){ Write-Output ('LOG after: ' + $a.Name + ' | ' + $a.InterfaceDescription + ' | ' + $a.Status) }
  if(-not $priv){ throw 'Wi-Fi Direct virtual adapter not found.' }

  try { $m = New-Object -ComObject HNetCfg.HNetShare } catch { regsvr32 /s hnetcfg.dll; Start-Sleep -Milliseconds 300; $m = New-Object -ComObject HNetCfg.HNetShare }
  function All { foreach($c2 in $m.EnumEveryConnection){ [pscustomobject]@{N=$m.NetConnectionProps.Invoke($c2).Name;C=$c2} } }
  if(-not $mobile){
  foreach($x in @(All)){ $g=$m.INetSharingConfigurationForINetConnection.Invoke($x.C); if($g.SharingEnabled){ Write-Output ('LOG was shared before: ' + $x.N + ' (type ' + $g.SharingConnectionType + ')'); $g.DisableSharing()} }
  $pc = @(All) | Where-Object { $_.N -eq $Pub } | Select-Object -First 1
  $qc = @(All) | Where-Object { $_.N -eq $priv } | Select-Object -First 1
  if(-not $pc){ throw ('Modem connection not found: ' + $Pub) }
  if(-not $qc){ throw ('Hotspot adapter not found in sharing list: ' + $priv + '. Available: ' + ((@(All) | ForEach-Object { $_.N }) -join ', ')) }
  $m.INetSharingConfigurationForINetConnection.Invoke($pc.C).EnableSharing(0)
  $m.INetSharingConfigurationForINetConnection.Invoke($qc.C).EnableSharing(1)
  Write-Output ('LOG sharing: ' + $Pub + ' -> ' + $priv)
  }

  # The address ICS gives the hotspot side (normally 192.168.137.1/24).
  $scope = '192.168.137.1'; $mask = '255.255.255.0'
  try {
    $par = Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters' -ErrorAction Stop
    if($par.ScopeAddress){ $scope = [string]$par.ScopeAddress }
  } catch {}
  function HotspotIp($alias){ (Get-NetIPAddress -InterfaceAlias $alias -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.IPAddress -notlike '169.254.*' } | Select-Object -First 1).IPAddress }
  function EnsureIp($alias){
    if(HotspotIp $alias){ return $false }
    $idx = (Get-NetAdapter -Name $alias -IncludeHidden -ErrorAction SilentlyContinue).ifIndex
    if(-not $idx){ return $false }
    netsh interface ipv4 add address $idx addr=$scope mask=$mask | Out-Null
    return $true
  }
  $ip=$null
  $pre3 = ($scope -split '\.')[0..2] -join '.'
  function InScope(){ Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.IPAddress -like ($pre3 + '.*') } | Select-Object -First 1 }
  for($i=0;$i -lt ($(if($mobile){40}else{20})) -and -not $ip;$i++){
    $ip = HotspotIp $priv
    if(-not $ip -and $mobile){
      # Windows' Mobile Hotspot may put the address on another adapter than the one that came up
      $o = InScope
      if($o){ Write-Output ('LOG hotspot adapter (has the address): ' + $o.InterfaceAlias); $priv = $o.InterfaceAlias; $ip = $o.IPAddress }
    }
    if(-not $ip){ Start-Sleep -Milliseconds 250 }
  }
  if(-not $ip){
    if(EnsureIp $priv){ Start-Sleep -Seconds 1; $ip = HotspotIp $priv; Write-Output ('LOG hotspot address was missing, added ' + $scope + ' -> now ' + $ip) }
  }
  Write-Output ('LOG hotspot address: ' + $ip + ' (ICS scope ' + $scope + ')')
  Write-Output 'READY'
  # facts for the diagnostics log, after READY: the hotspot is already usable
  $cfg = Get-NetIPConfiguration -InterfaceAlias $Pub -ErrorAction SilentlyContinue
  if($cfg){ Write-Output ('LOG internet adapter: ' + $Pub + ' | ' + $cfg.InterfaceDescription + ' | IPv4 ' + (($cfg.IPv4Address | ForEach-Object { $_.IPAddress }) -join ',') + ' | gateway ' + (($cfg.IPv4DefaultGateway | ForEach-Object { $_.NextHop }) -join ',') + ' | DNS ' + (($cfg.DNSServer | Where-Object { $_.AddressFamily -eq 2 } | ForEach-Object { $_.ServerAddresses }) -join ',')) }
  $def = Get-NetRoute -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue | Sort-Object RouteMetric,InterfaceMetric | Select-Object -First 1
  if($def){ Write-Output ('LOG default route via: ' + $def.InterfaceAlias + ' (' + $def.NextHop + ')') }
  $svcState = (Get-Service SharedAccess -ErrorAction SilentlyContinue).Status
  Write-Output ('LOG ICS service: ' + $svcState)
  # Name lookups through the hotspot address are what phones use (ICS DNS proxy).
  if($ip){
    try { $r = Resolve-DnsName -Name 'www.msftconnecttest.com' -Server $ip -DnsOnly -QuickTimeout -ErrorAction Stop | Where-Object { $_.Type -eq 'A' } | Select-Object -First 1; Write-Output ('LOG DNS through hotspot (' + $ip + '): OK ' + $r.IPAddress) }
    catch { Write-Output ('LOG DNS through hotspot (' + $ip + '): FAILED ' + $_.Exception.Message) }
  }

  # Watch the hotspot while it runs (log only what changes).
  $clients=@{}; $tick=0
  $quit = $false
  while(-not $quit){
    for($w=0;$w -lt 15;$w++){ Start-Sleep -Milliseconds 200; if(Test-Path $stopFile){ $quit = $true; break } }
    if($quit){ break }
    $tick++
    $t = (Get-Date).ToString('HH:mm:ss')
    $pa = Get-NetAdapter -Name $priv -IncludeHidden -ErrorAction SilentlyContinue
    if(-not $mobile -and (-not $pa -or $pa.Status -ne 'Up')){
      $moved = @(Wfd | Where-Object { $_.Status -eq 'Up' -and $_.Name -ne $priv }) | Select-Object -First 1
      if($moved){
        Write-Output ('LOG ' + $t + ' hotspot moved: ' + $priv + ' -> ' + $moved.Name + '; sharing again')
        try {
          foreach($x in @(All)){ $g=$m.INetSharingConfigurationForINetConnection.Invoke($x.C); if($g.SharingEnabled){ $g.DisableSharing() } }
          $priv = $moved.Name
          $pc = @(All) | Where-Object { $_.N -eq $Pub } | Select-Object -First 1
          $qc = @(All) | Where-Object { $_.N -eq $priv } | Select-Object -First 1
          if($pc -and $qc){
            $m.INetSharingConfigurationForINetConnection.Invoke($pc.C).EnableSharing(0)
            $m.INetSharingConfigurationForINetConnection.Invoke($qc.C).EnableSharing(1)
          }
        } catch { Write-Output ('LOG ' + $t + ' sharing again failed: ' + $_.Exception.Message) }
      }
      continue
    }
    if(-not $mobile -and (EnsureIp $priv)){ Write-Output ('LOG ' + $t + ' hotspot address was lost, put back ' + $scope) }
    if(-not $ip){
      $ip = HotspotIp $priv
      if(-not $ip){ $o = InScope; if($o){ $priv = $o.InterfaceAlias; $ip = $o.IPAddress; Write-Output ('LOG hotspot adapter (has the address): ' + $priv) } }
      if(-not $ip -and $mobile -and (EnsureIp $priv)){ Start-Sleep -Milliseconds 500; $ip = HotspotIp $priv; if($ip){ Write-Output ('LOG ' + $t + ' hotspot address was missing, added ' + $scope) } }
      if($ip){ Write-Output ('LOG hotspot address: ' + $ip + ' (came later)') }
    }
    if($tick % 2 -eq 0){
      $now=@{}
      foreach($n in @(Get-NetNeighbor -InterfaceAlias $priv -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.State -ne 'Unreachable' -and $_.State -ne 'Permanent' -and $_.IPAddress -notlike '*.255' -and $_.LinkLayerAddress -ne '00-00-00-00-00-00' })){ $now[$n.IPAddress]=$n.LinkLayerAddress }
      foreach($k in $now.Keys){ if(-not $clients.ContainsKey($k)){ Write-Output ('LOG ' + $t + ' device: ' + $k + ' (' + $now[$k] + ')') } }
      $clients=$now
    }
  }
} catch {
  Write-Output ('ERR ' + $_.Exception.Message)
  exit 1
} finally {
  if($p -ne $null){ try { $p.Stop() } catch {} }
  if($tm -ne $null){ try { $t2 = $asTask.MakeGenericMethod([Windows.Networking.NetworkOperators.NetworkOperatorTetheringOperationResult]).Invoke($null, @($tm.StopTetheringAsync())); $t2.Wait(10000) | Out-Null; Write-Output ('LOG mobile hotspot off: ' + $t2.Result.Status + ' ' + $t2.Result.AdditionalErrorMessage) } catch { Write-Output ('LOG mobile hotspot off failed: ' + $_.Exception.Message) } }
  if($m -ne $null){
    try { foreach($c3 in $m.EnumEveryConnection){ $g3=$m.INetSharingConfigurationForINetConnection.Invoke($c3); if($g3.SharingEnabled){ $g3.DisableSharing() } }; Write-Output 'LOG sharing off' } catch {}
  }
  Remove-Item $stopFile -Force -ErrorAction SilentlyContinue
}
";

        const string ResetScript = @"
param([string]$Mode)
$ErrorActionPreference='SilentlyContinue'
# Windows Mobile Hotspot first (it rides on sharing): the service is killed on stop, so its own clean-up never runs.
if($Mode -eq 'mobile'){
  try {
    Add-Type -AssemblyName System.Runtime.WindowsRuntime
    $null=[Windows.Networking.Connectivity.NetworkInformation,Windows.Networking.Connectivity,ContentType=WindowsRuntime]
    $null=[Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager,Windows.Networking.NetworkOperators,ContentType=WindowsRuntime]
    $asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
    $rt = [Windows.Networking.NetworkOperators.NetworkOperatorTetheringOperationResult]
    $profs = @([Windows.Networking.Connectivity.NetworkInformation]::GetInternetConnectionProfile()) + @([Windows.Networking.Connectivity.NetworkInformation]::GetConnectionProfiles())
    $done = $false
    foreach($cp in $profs){
      if($cp -eq $null){ continue }
      try {
        $tm = [Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager]::CreateFromConnectionProfile($cp)
        $st = [string]$tm.TetheringOperationalState
        if($st -eq 'On' -or $st -eq 'InTransition'){
          $t = $asTask.MakeGenericMethod($rt).Invoke($null, @($tm.StopTetheringAsync())); $t.Wait(15000) | Out-Null
          Write-Output ('LOG mobile hotspot off (' + $cp.ProfileName + '): ' + $t.Result.Status + ' ' + $t.Result.AdditionalErrorMessage)
          $done = $true
        }
      } catch {}
    }
    if(-not $done){ Write-Output 'LOG mobile hotspot off: no running Mobile Hotspot found' }
  } catch { Write-Output ('LOG mobile hotspot off failed: ' + $_.Exception.Message) }
}
regsvr32 /s hnetcfg.dll
$m = New-Object -ComObject HNetCfg.HNetShare
foreach($c in $m.EnumEveryConnection){ $g=$m.INetSharingConfigurationForINetConnection.Invoke($c); if($g.SharingEnabled){$g.DisableSharing()} }
";

        // ---------- powershell helpers ----------
        static ProcessStartInfo PsInfo(string file, string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo("powershell.exe",
                "-NoProfile -ExecutionPolicy Bypass -File \"" + file + "\" " + args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            return psi;
        }

        static string RunPs(string fileName, string content, string args)
        {
            try
            {
                string path = Path.Combine(Path.GetTempPath(), fileName);
                File.WriteAllText(path, content, new UTF8Encoding(true));
                Process p = Process.Start(PsInfo(path, args));
                string o = p.StandardOutput.ReadToEnd();
                p.WaitForExit(20000);
                return o;
            }
            catch (Exception ex) { return "ERR " + ex.Message; }
        }

        // ---------- adapters ----------
        public static bool IsHotspotAdapterDesc(string d)
        {
            return d.IndexOf("Wi-Fi Direct Virtual", StringComparison.OrdinalIgnoreCase) >= 0
                || d.IndexOf("Hosted Network Virtual", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static IPAddress GetIPv4(NetworkInterface ni)
        {
            try
            {
                foreach (UnicastIPAddressInformation u in ni.GetIPProperties().UnicastAddresses)
                {
                    if (u.Address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                    byte[] b = u.Address.GetAddressBytes();
                    if (b[0] == 169 && b[1] == 254) continue;
                    return u.Address;
                }
            }
            catch { }
            return null;
        }

        // The hotspot adapter and address as the service reported them ("hotspot adapter (came up): NAME | ...",
        // "hotspot address: IP ..."). Looking adapters up by description alone picked the wrong Wi-Fi Direct
        // adapter on the owner's PC (no address -> no limiter, no device list).
        volatile string hotspotName, hotspotIpText, hotspotScope;
        bool startedMobile;
        volatile bool sharingOff;   // the service turned sharing off while stopping

        void NoteHotspot(string line)
        {
            const string a = "hotspot adapter (came up): ", b = "hotspot address: ", c = "hotspot moved: ", d = "hotspot adapter (has the address): ";
            int sc = line.IndexOf("(ICS scope ");
            if (sc >= 0) hotspotScope = line.Substring(sc + 11).TrimEnd(')', ' ');
            if (line.StartsWith(a)) hotspotName = line.Substring(a.Length).Split('|')[0].Trim();
            else if (line.StartsWith(d)) hotspotName = line.Substring(d.Length).Trim();
            else if (line.StartsWith(b)) { string ip = line.Substring(b.Length).Split(' ')[0].Trim(); IPAddress t; if (IPAddress.TryParse(ip, out t)) hotspotIpText = ip; }
            else if (line.IndexOf(c) >= 0) { int i = line.IndexOf(" -> "); if (i > 0) hotspotName = line.Substring(i + 4).Split(';')[0].Trim(); }
        }

        public NetworkInterface HotspotNic()
        {
            string name = hotspotName;
            if (!string.IsNullOrEmpty(name))
                try { foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces()) if (n.Name == name) return n; } catch { }
            // an adapter that has the hotspot address
            string ip = hotspotIpText;
            if (!string.IsNullOrEmpty(ip))
                try
                {
                    foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
                        foreach (UnicastIPAddressInformation u in n.GetIPProperties().UnicastAddresses)
                            if (u.Address.ToString() == ip) return n;
                }
                catch { }
            return FindHotspotAdapter();
        }

        public IPAddress HotspotIp()
        {
            NetworkInterface n = HotspotNic();
            IPAddress a = n == null ? null : GetIPv4(n);
            if (a != null) return a;
            IPAddress t;
            if (hotspotIpText != null && IPAddress.TryParse(hotspotIpText, out t)) return t;
            // any adapter with an address in the sharing subnet (192.168.137.x)
            string sc = hotspotScope;
            if (!string.IsNullOrEmpty(sc) && sc.LastIndexOf('.') > 0)
            {
                string pre = sc.Substring(0, sc.LastIndexOf('.') + 1);
                try
                {
                    foreach (NetworkInterface x in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (x.OperationalStatus != OperationalStatus.Up) continue;
                        foreach (UnicastIPAddressInformation u in x.GetIPProperties().UnicastAddresses)
                            if (u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && u.Address.ToString().StartsWith(pre))
                            { hotspotName = x.Name; return u.Address; }
                    }
                }
                catch { }
            }
            return null;
        }

        public static NetworkInterface FindHotspotAdapter()
        {
            NetworkInterface fallback = null;
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (!IsHotspotAdapterDesc(ni.Description)) continue;
                if (GetIPv4(ni) != null) return ni;
                if (fallback == null || ni.OperationalStatus == OperationalStatus.Up) fallback = ni;
            }
            return fallback;
        }

        // ---------- start / stop ----------
        // Returns null on success, otherwise an error message.
        // Diagnostics of the last start, %AppData%\ModemHotspot.log (Settings > Diagnostics log).
        readonly List<string> log = new List<string>();
        public static string LogPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ModemHotspot.log"); }
        }

        public void Log(string line)
        {
            lock (lk) { log.Add(line); }
            WriteLog();
        }

        void WriteLog()
        {
            try { lock (lk) { File.WriteAllLines(LogPath, log.ToArray()); } } catch { }
        }

        public string Start(string ssid, string pass, string modem, bool mobile, Action pump)
        {
            hotspotName = null; hotspotIpText = null; hotspotScope = null; startedMobile = mobile; ttlNoted = false; ttlFailed = false;
            lock (lk)
            {
                svcMsg = null;
                log.Clear();
                log.Add("Modem Hotspot " + AppInfo.Version + "  -  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                log.Add("Windows " + Environment.OSVersion.Version + "  -  internet from: " + modem + "  -  " + (mobile ? "Mobile Hotspot" : "Wi-Fi Direct"));
            }
            string path = Path.Combine(Path.GetTempPath(), "mh_svc.ps1");
            try { File.WriteAllText(path, ServiceScript, new UTF8Encoding(true)); }
            catch (Exception ex) { return ex.Message; }

            svc = new Process();
            svc.StartInfo = PsInfo(path, "-Ssid \"" + ssid.Replace("\"", "") + "\" -Pass \"" + pass.Replace("\"", "") + "\" -Pub \"" + modem + "\" -Mode " + (mobile ? "mobile" : "direct"));
            svc.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
            {
                if (e.Data == null) return;
                lock (lk)
                {
                    if (e.Data.StartsWith("LOG ")) { log.Add(e.Data.Substring(4)); NoteHotspot(e.Data.Substring(4)); if (e.Data == "LOG sharing off") sharingOff = true; }
                    else if (e.Data.StartsWith("READY") || e.Data.StartsWith("ERR")) svcMsg = e.Data;
                }
                if (Running && e.Data.StartsWith("LOG ")) WriteLog();   // watcher lines while the hotspot runs
            };
            try { svc.Start(); svc.BeginOutputReadLine(); }
            catch (Exception ex) { svc = null; return ex.Message; }

            DateTime end = DateTime.Now.AddSeconds(40);
            while (DateTime.Now < end)
            {
                lock (lk) { if (svcMsg != null) break; }
                if (svc.HasExited) break;
                if (pump != null) pump();
                Thread.Sleep(100);
            }

            string msg;
            lock (lk) { msg = svcMsg; }
            if (msg == null || !msg.StartsWith("READY"))
            {
                KillSvc();
                ResetSharing();
                string err = msg != null ? msg.Replace("ERR ", "") : "No response from the hotspot service.";
                Log("FAILED: " + err);
                return err;
            }
            Log("Started.");
            Running = true;
            shareFrom = modem;
            StartTtlRepair(modem);
            return null;
        }

        // ---------- ad blocker, social block, sites log (see DnsGuard in Guard.cs) ----------
        public readonly DnsGuard Guard = new DnsGuard();
        public string GuardError;

        // Starts, reconfigures or stops the guard. Returns null when it is as asked.
        public string SetGuard(bool on, HashSet<string> ads, HashSet<string> social, bool logSites, SiteLog sites)
        {
            Guard.Configure(ads, social, logSites);
            Guard.Sites = sites;
            if (!on) { if (Guard.Running) Guard.Stop(); GuardError = null; return null; }
            if (Guard.Running) return null;
            IPAddress ip = HotspotIp();
            if (ip == null) { GuardError = "Hotspot network address not found."; return GuardError; }
            byte[] b = ip.GetAddressBytes();
            string pre = b[0] + "." + b[1] + "." + b[2] + ".";
            string before = GuardError;
            GuardError = Guard.Start(pre + "1", pre + "254", ip.ToString());
            if (GuardError == null) Log("Site guard: on");
            else if (GuardError != before) Log("Site guard: failed - " + GuardError);   // once, not on every retry
            return GuardError;
        }

        // ---------- replies with TTL 1 (see TtlRepair in Shaper.cs) ----------
        public readonly TtlRepair TtlFix = new TtlRepair();
        string shareFrom;   // the internet adapter of the running hotspot

        bool ttlNoted, ttlFailed;

        // Called every few seconds: starts what could not start yet (the hotspot address can come late).
        public void Retry()
        {
            if (Running && !TtlFix.Running && !ttlFailed && shareFrom != null) StartTtlRepair(shareFrom);
        }

        void StartTtlRepair(string modem)
        {
            try
            {
                NetworkInterface wan = null;
                foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
                    if (n.Name == modem) { wan = n; break; }
                IPAddress wanIp = wan == null ? null : GetIPv4(wan);
                IPAddress lanIp = HotspotIp();
                if (wanIp == null || lanIp == null) { if (!ttlNoted) Log("TTL repair: waiting for the addresses"); ttlNoted = true; return; }
                int idx = wan.GetIPProperties().GetIPv4Properties().Index;
                byte[] b = lanIp.GetAddressBytes();
                string pre = b[0] + "." + b[1] + "." + b[2] + ".";
                TtlFix.FirstRepair = delegate(string line) { Log(line); };
                string err = TtlFix.Start(idx, wanIp.ToString(), pre + "1", pre + "254");
                Log(err == null ? "TTL repair: watching " + modem + " (only replies with TTL 0 or 1)" : "TTL repair: failed - " + err);
                ttlFailed = err != null;
            }
            catch (Exception ex) { Log("TTL repair: failed - " + ex.Message); ttlFailed = true; }
        }

        // Asks the service to stop by itself (its clean-up turns Mobile Hotspot off), then kills it if it hangs.
        void StopSvc()
        {
            Process p = svc;
            if (p == null) return;
            string flag = Path.Combine(Path.GetTempPath(), "mh_stop.flag");
            try
            {
                if (!p.HasExited)
                {
                    File.WriteAllText(flag, "stop");
                    p.WaitForExit(15000);
                    if (p.HasExited) p.WaitForExit();   // lets the last output lines arrive
                }
            }
            catch { }
            KillSvc();
            try { File.Delete(flag); } catch { }
        }

        void KillSvc()
        {
            try { if (svc != null && !svc.HasExited) svc.Kill(); } catch { }
            svc = null;
        }

        void ResetSharing()
        {
            string o = RunPs("mh_reset.ps1", ResetScript, startedMobile ? "-Mode mobile" : "");
            foreach (string l in (o ?? "").Split('\n'))
            {
                string t = l.Trim();
                if (t.StartsWith("LOG ")) Log(t.Substring(4));
                else if (t.StartsWith("ERR ")) Log("reset: " + t.Substring(4));
            }
        }

        public void Stop()
        {
            if (TtlFix.Running)
            {
                long n = TtlFix.Repaired;
                TtlFix.Stop();
                Log("TTL repair: " + n + " replies repaired this session.");
            }
            if (Guard.Running) { Log("Site guard: " + Guard.Blocked + " lookups blocked this session."); Guard.Stop(); }
            Shaper.Stop();
            sharingOff = false;
            StopSvc();
            if (!sharingOff) ResetSharing();   // the service could not clean up by itself
            Running = false;
        }

        // ---------- speed limit ----------
        public readonly Shaper Shaper = new Shaper();
        public string ShaperError;   // why limits/blocking are not active, null when they are

        // Starts the speed limiter on the hotspot subnet. Returns null on success.
        public string StartShaper()
        {
            Shaper.Note = delegate(string l) { Log(l); };
            IPAddress ip = HotspotIp();
            if (ip == null)
            {
                if (ShaperError == null) Log("Speed limiter: hotspot address not found (adapter " + hotspotName + ", address " + hotspotIpText + ")");
                ShaperError = "Hotspot network address not found."; return ShaperError;
            }
            byte[] b = ip.GetAddressBytes();
            string pre = b[0] + "." + b[1] + "." + b[2] + ".";
            int wanIdx = 0; string wanIp = null;
            try
            {
                foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
                    if (n.Name == shareFrom)
                    {
                        IPAddress a = GetIPv4(n);
                        if (a != null) { wanIp = a.ToString(); wanIdx = n.GetIPProperties().GetIPv4Properties().Index; }
                        break;
                    }
            }
            catch { }
            string before = ShaperError;
            ShaperError = Shaper.Start(pre + "1", pre + "254", ip.ToString(), wanIdx, wanIp);
            if (ShaperError == null) Log("Speed limiter: on, hotspot " + ip + (wanIdx > 0 ? ", downloads at " + shareFrom + " " + wanIp : ""));
            else if (ShaperError != before) Log("Speed limiter: failed - " + ShaperError);   // once, not on every retry
            return ShaperError;
        }

        // ---------- connected clients ----------
        [DllImport("iphlpapi.dll")]
        static extern int GetIpNetTable(IntPtr table, ref int size, bool order);

        static List<ClientInfo> ReadArp(int ifIndex, IPAddress own)
        {
            List<ClientInfo> list = new List<ClientInfo>();
            int size = 0;
            GetIpNetTable(IntPtr.Zero, ref size, false);
            if (size <= 0) return list;
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                if (GetIpNetTable(buf, ref size, false) != 0) return list;
                int n = Marshal.ReadInt32(buf);
                int off = 4;
                for (int i = 0; i < n; i++)
                {
                    int index = Marshal.ReadInt32(buf, off);
                    int len = Marshal.ReadInt32(buf, off + 4);
                    byte[] mac = new byte[8];
                    Marshal.Copy(new IntPtr(buf.ToInt64() + off + 8), mac, 0, 8);
                    byte[] ipb = new byte[4];
                    Marshal.Copy(new IntPtr(buf.ToInt64() + off + 16), ipb, 0, 4);
                    int type = Marshal.ReadInt32(buf, off + 20);
                    off += 24;

                    if (index != ifIndex || len != 6 || (type != 3 && type != 4)) continue;
                    IPAddress ip = new IPAddress(ipb);
                    if (ip.Equals(own) || ipb[0] >= 224 || ipb[3] == 255) continue;

                    bool zero = true;
                    for (int k = 0; k < 6; k++) if (mac[k] != 0) { zero = false; break; }
                    if (zero) continue;   // entry without a MAC yet (or a device that cannot be reached)

                    ClientInfo c = new ClientInfo();
                    c.Ip = ip.ToString();
                    c.Mac = BitConverter.ToString(mac, 0, 6).Replace('-', ':');
                    list.Add(c);
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            return list;
        }

        [DllImport("iphlpapi.dll")]
        static extern int ResolveIpNetEntry2(byte[] row, IntPtr source);

        // Sends a fresh ARP request (not the cached entry) and tells whether the device answered.
        static bool ArpAnswers(string ip, int ifIndex)
        {
            try
            {
                byte[] row = new byte[88];                       // MIB_IPNET_ROW2
                row[0] = 2;                                      // AF_INET
                byte[] a = IPAddress.Parse(ip).GetAddressBytes();
                Buffer.BlockCopy(a, 0, row, 4, 4);               // sin_addr
                BitConverter.GetBytes(ifIndex).CopyTo(row, 28);  // InterfaceIndex
                return ResolveIpNetEntry2(row, IntPtr.Zero) == 0;
            }
            catch { return false; }
        }

        readonly Dictionary<string, DateTime> lastArp = new Dictionary<string, DateTime>();

        bool ArpDue(string ip)
        {
            lock (lastArp)
            {
                DateTime t, now = DateTime.Now;
                if (lastArp.TryGetValue(ip, out t) && (now - t).TotalSeconds < 15) return false;
                lastArp[ip] = now;
                return true;
            }
        }

        public List<ClientInfo> ScanClients()
        {
            List<ClientInfo> rows = new List<ClientInfo>();
            NetworkInterface ni = HotspotNic();
            if (ni == null) return rows;
            int idx;
            try { idx = ni.GetIPProperties().GetIPv4Properties().Index; }
            catch { return rows; }
            IPAddress own = GetIPv4(ni);
            if (own == null) return rows;

            rows = ReadArp(idx, own);

            List<Task> tasks = new List<Task>();
            foreach (ClientInfo row in rows)
            {
                ClientInfo c = row;
                tasks.Add(Task.Factory.StartNew(delegate
                {
                    try
                    {
                        using (Ping p = new Ping())
                        {
                            PingReply r = p.Send(c.Ip, 800);
                            c.Online = r.Status == IPStatus.Success;
                        }
                        // an idle phone often ignores pings but still answers ARP while it is connected. The
                        // ARP check re-resolves the address (a moment without it), so at most every 15 s per device.
                        if (!c.Online && ArpDue(c.Ip)) c.Online = ArpAnswers(c.Ip, idx);
                    }
                    catch { }
                }));
            }
            try { Task.WaitAll(tasks.ToArray()); } catch { }

            foreach (ClientInfo row in rows)
            {
                ClientInfo c = row;
                string name;
                lock (nameCache)
                {
                    if (!nameCache.TryGetValue(c.Ip, out name))
                    {
                        nameCache[c.Ip] = null;
                        string ipCopy = c.Ip;
                        ThreadPool.QueueUserWorkItem(delegate
                        {
                            string n = "Unknown device";
                            try
                            {
                                string h = Dns.GetHostEntry(ipCopy).HostName;
                                if (!string.IsNullOrEmpty(h) && h != ipCopy)
                                {
                                    int dot = h.IndexOf('.');
                                    n = dot > 0 ? h.Substring(0, dot) : h;
                                }
                            }
                            catch { }
                            lock (nameCache) { nameCache[ipCopy] = n; }
                        });
                    }
                }
                c.Name = name ?? "Resolving...";
            }
            return rows;
        }
    }
}
