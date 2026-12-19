using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace DuCom.Services;

internal enum AbDownloadSpeed { Vendor, Low, Standard, High }

internal sealed partial class AbStation
{
    internal bool Released { get; private set; }
    internal bool EraseBeforeFlash { get; private set; }
    internal static XDocument BackgroundConfig(XDocument original, string port, string firmware, string? setting = null, bool eraseBeforeFlash = false, bool manual = false, AbDownloadSpeed speed = AbDownloadSpeed.Vendor)
    {
        if ((!manual && (!TryCanonicalPort(port,out var name) || name!=port)) || (manual && (port.Length!=0 || eraseBeforeFlash)) || string.IsNullOrWhiteSpace(firmware) || firmware.Contains('|')) throw new InvalidDataException("INVALID_PORT");
        var doc = new XDocument(original);
        if (doc.Root?.Name!="configuration" || doc.Root.Elements("appSettings").ToArray() is not [var root] || root.HasAttributes ||
            root.Elements().Any(e=>e.Name!="add" || e.HasElements || e.Value.Length!=0 || e.Attributes().Count()!=2 ||
                (string?)e.Attribute("key") is not {Length:>0} || e.Attribute("value")==null) ||
            root.Elements().Attributes("key").Select(a=>a.Value).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=root.Elements().Count())
            throw new InvalidDataException("CONFIG_FORMAT");
        var entries = root.Elements().ToDictionary(e=>(string)e.Attribute("key")!,StringComparer.OrdinalIgnoreCase);
        if (!entries.ContainsKey("DownFile") && !entries.ContainsKey("DownFile1")) throw new InvalidDataException("CONFIG_MISSING");
        void Set(string key,string value)
        {
            if (entries.TryGetValue(key,out var item)) item.SetAttributeValue("value",value);
            else root.Add(new XElement("add",new XAttribute("key",key),new XAttribute("value",value)));
        }
        foreach (var key in entries.Keys)
        {
            if (key.StartsWith("COM",StringComparison.OrdinalIgnoreCase) && !key.Equals("COMEnable",StringComparison.OrdinalIgnoreCase))
            {
                if (!TryCanonicalPort(key,out var canonical) || canonical!=key) throw new InvalidDataException("MULTIPLE_PORTS");
                Set(key,"False");
            }
            if (key.StartsWith("DownFile",StringComparison.OrdinalIgnoreCase)) Set(key,"");
        }
        Set("DownFile",firmware); Set("DownFile1",firmware);
        if (setting != null && (string.IsNullOrWhiteSpace(setting) || setting.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) throw new InvalidDataException("SETTING_NAME");
        Set("ConfigEnable",setting == null ? "False" : "True"); Set("ConfigFile",setting ?? "");
        if (!manual) Set(port,"True");
        Set("COMEnable",manual ? "False" : "True"); Set("DebugMode","False"); Set("usbEnable","False");
        if (entries.ContainsKey("StartPreTestMode")) Set("StartPreTestMode","False");
        Set("AutoStart","False"); Set("StartEraseMode",eraseBeforeFlash ? "True" : "False"); Set("StartDownMode","True");
        // Vendor mode must preserve even an absent or future, unrecognized value.
        if (speed!=AbDownloadSpeed.Vendor) Set("SpeedMode",speed switch
        {
            AbDownloadSpeed.Low => "LowSpeed",
            AbDownloadSpeed.Standard => "MidSpeed",
            AbDownloadSpeed.High => "HighSpeed",
            _ => throw new InvalidDataException("INVALID_SPEED")
        });
        return doc;
    }

    // A standalone DCF has no saved project selection.
    internal static string? FirstSetting(string firmware)
    {
        var files=AbSettingSelection.Files(Path.GetDirectoryName(firmware)!);
        return Path.GetFileNameWithoutExtension(AbSettingSelection.Resolve(files,null) ?? files.FirstOrDefault());
    }
    internal static string? SettingsDigest(string firmware, CancellationToken token)
    {
        var folder=Path.Combine(Path.GetDirectoryName(firmware)!,"Settings");
        if (!Directory.Exists(folder)) return null;
        using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (var file in SafeFiles(folder,token))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(folder,file)+"\0"));
            hash.AppendData(Convert.FromHexString(Hash(file)));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    internal static void CopySettings(string sourceFirmware,string targetFirmware,string? digest,AbBuildGate gate,CancellationToken token)
    {
        if (digest==null) return;
        var from=Path.Combine(Path.GetDirectoryName(sourceFirmware)!,"Settings");
        var to=Path.Combine(Path.GetDirectoryName(targetFirmware)!,"Settings");
        if (Directory.Exists(to)) throw new InvalidDataException("INVALID_RUN");
        Directory.CreateDirectory(to);
        foreach (var file in SafeFiles(from,token))
        {
            gate.Wait(token);
            var dest=Path.Combine(to,Path.GetRelativePath(from,file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file,dest,false);
        }
        if (SettingsDigest(targetFirmware,token)!=digest) throw new InvalidDataException("INPUTS_CHANGED");
    }
    private string? _settingsDigest;
    // Project and standalone runs share the same short, per-user workspace.
    private string Isolated => Path.Combine(Run,"downloader");
    internal string DownloadLogs => Path.Combine(Isolated,"DebugDatas");
    private string IsolatedExe => Path.Combine(Isolated,"Downloader.exe");
    private string IsolatedConfig => Path.Combine(Isolated,"Downloader.config");
    private string? _configDigest;
    private string? _downloaderDigest;
    private XDocument? _expectedConfig;
    internal static bool EquivalentSettings(XDocument expected,XDocument actual)
    {
        static XDocument? Normalize(XDocument doc)
        {
            var copy=new XDocument(doc);
            var sections=copy.Root?.Elements("appSettings").ToArray();
            if (sections is not [var section] || section.HasAttributes) return null;
            var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var values=new List<XElement>();
            foreach (var item in section.Elements())
            {
                if (item.Name!="add" || item.HasElements || item.Value.Length!=0 || item.Attributes().Count()!=2 ||
                    (string?)item.Attribute("key") is not {Length:>0} key || !keys.Add(key) || (string?)item.Attribute("value") is not { } value) return null;
                values.Add(new XElement("add",new XAttribute("key",key),new XAttribute("value",value)));
            }
            section.ReplaceNodes(values.OrderBy(x=>(string?)x.Attribute("key"),StringComparer.Ordinal));
            return copy;
        }
        return Normalize(expected) is { } original && Normalize(actual) is { } current && XNode.DeepEquals(original.Root,current.Root);
    }
    internal static IEnumerable<string> RuntimeFiles(string vendor,CancellationToken token)
    {
        foreach (var file in Directory.EnumerateFiles(vendor))
        {
            var name=Path.GetFileName(file);
            if (name.Equals("Downloader.config",StringComparison.OrdinalIgnoreCase)) continue;
            if (Path.GetExtension(file).ToLowerInvariant() is ".dll" or ".config" or ".manifest" ||
                name.Equals("Downloader.exe",StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Downloader.xml",StringComparison.OrdinalIgnoreCase)) yield return file;
        }
        foreach (var dir in Directory.EnumerateDirectories(vendor))
        {
            var name=Path.GetFileName(dir).ToLowerInvariant();
            bool locale=name.Length is 2 or 5 && name.All(c=>char.IsAsciiLetter(c) || c=='-') &&
                File.Exists(Path.Combine(dir,"Downloader.resources.dll"));
            if (!locale && name is not ("dlls" or "drivers" or "scangun" or "en" or "x86" or "x64" or "runtimes")) continue;
            foreach (var file in SafeFiles(dir,token))
            {
                // Some releases have another complete Downloader.exe in ScanGun.
                if (name=="scangun" && !file.EndsWith(".config",StringComparison.OrdinalIgnoreCase)) continue;
                yield return file;
            }
        }
    }
    internal void StageBackground(string port,CancellationToken token,bool eraseBeforeFlash=false,AbDownloadSpeed speed=AbDownloadSpeed.Vendor,string? settingName=null) =>
        StageDownloader(port,eraseBeforeFlash,manual:false,speed,settingName,token);

    private bool _manual;
    private void StageDownloader(string port,bool eraseBeforeFlash,bool manual,AbDownloadSpeed speed,string? settingName,CancellationToken token)
    {
        if (!_tools.FlashEnabled) throw new InvalidOperationException("FLASH_DISABLED");
        if (!manual && (!TryCanonicalPort(port,out var canonical) || canonical!=port)) throw new InvalidDataException("INVALID_PORT");
        AbProfile.Local(Downloader,"Downloader.exe");
        if (!File.Exists(Config) && !manual) throw new InvalidDataException("CONFIG_MISSING");
        if (File.Exists(Config)) _tools.CheckDownloader();
        if (_digest==null || CountProcesses("Downloader")!=0) throw new InvalidOperationException("CLOSE_DOWNLOADER");
        VerifyFirmware();
        if (_project != null)
        {
            Verify(_project.Path,_projectHash);
            if (_inputs!=BuildFingerprint(new AbBuildGate(),token) || _settingsDigest!=SettingsDigest(SourceFirmware,token)) throw new InvalidOperationException("INPUTS_CHANGED");
        }
        _downloaderDigest=Hash(Downloader);
        if (Directory.Exists(Isolated) || File.Exists(Config+".ducom-pending")) throw new InvalidOperationException("RECOVERY_REQUIRED");
        // Firmware paths are passed through XML, not the legacy IPC text encoding.
        Directory.CreateDirectory(Isolated);
        void Copy(string path)
        {
            token.ThrowIfCancellationRequested();
            AbProfile.Local(path,Path.GetFileName(path));
            var dest=Path.Combine(Isolated,Path.GetRelativePath(Vendor,path));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(path,dest,false);
            Verify(dest,Hash(path));
        }
        foreach (var file in RuntimeFiles(Vendor,token)) Copy(file);
        var setting=_project==null && settingName==null ? FirstSetting(Firmware) :
            AbSettingSelection.RequireStaged(Firmware,settingName ?? throw new InvalidDataException("SETTING_MISSING"));
        if (_settingsDigest!=SettingsDigest(Firmware,token)) throw new InvalidDataException("INPUTS_CHANGED");
        var original=File.Exists(Config) ? LoadVendorSettings(Config) :
            XDocument.Parse("<configuration><appSettings><add key='DownFile' value=''/></appSettings></configuration>");
        EraseBeforeFlash=eraseBeforeFlash;
        _manual=manual;
        var doc=BackgroundConfig(original,port,Firmware,setting,eraseBeforeFlash,manual,speed);
        doc.Save(IsolatedConfig);
        if (!XNode.DeepEquals(doc.Root,XDocument.Load(IsolatedConfig).Root)) throw new InvalidDataException("CONFIG_DRIFT");
        _expectedConfig=doc;
        _configDigest=Hash(IsolatedConfig);
        VerifyDownloaderCopy(IsolatedExe,_downloaderDigest);
    }
    internal static AbDownloadSpeed InitialSpeed(string downloader)
    {
        if (string.IsNullOrWhiteSpace(downloader)) return AbDownloadSpeed.Vendor;
        try
        {
            var path=Path.Combine(Path.GetDirectoryName(downloader)!,"Downloader.config");
            AbProfile.Local(path,"Downloader.config");
            var entry=LoadVendorSettings(path).Root?.Element("appSettings")?.Elements("add")
                .SingleOrDefault(e=>string.Equals((string?)e.Attribute("key"),"SpeedMode",StringComparison.OrdinalIgnoreCase));
            return ((string?)entry?.Attribute("value")) switch
            {
                "LowSpeed"=>AbDownloadSpeed.Low,
                "MidSpeed"=>AbDownloadSpeed.Standard,
                "HighSpeed"=>AbDownloadSpeed.High,
                _=>AbDownloadSpeed.Vendor
            };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            // Missing or unfamiliar settings stay untouched until a speed is selected.
            return AbDownloadSpeed.Vendor;
        }
    }
    private static XDocument LoadVendorSettings(string path)
    {
        try
        {
            using var reader=System.Xml.XmlReader.Create(path,new System.Xml.XmlReaderSettings
            { DtdProcessing=System.Xml.DtdProcessing.Prohibit,XmlResolver=null,IgnoreWhitespace=true,MaxCharactersInDocument=1024*1024 });
            return XDocument.Load(reader);
        }
        catch (System.Xml.XmlException ex) {throw new InvalidDataException("CONFIG_FORMAT",ex);}
    }
    internal void OpenManual(CancellationToken token)
    {
        StageDownloader("",false,manual:true,AbDownloadSpeed.Vendor,null,token);
        token.ThrowIfCancellationRequested();
        using var child=LaunchDownloader(new ProcessStartInfo(IsolatedExe){WorkingDirectory=Isolated,UseShellExecute=false});
    }
    internal static void VerifyDownloaderCopy(string copy,string? sourceDigest)
    {
        AbProfile.Local(copy,"Downloader.exe");
        if (sourceDigest == null || Hash(copy)!=sourceDigest) throw new InvalidDataException("DOWNLOADER_CHANGED");
    }
    internal static ProcessStartInfo BackMode(string exe,nint window)
    {
        if (window==0) throw new InvalidOperationException("WINDOW_MISSING");
        var start=new ProcessStartInfo(exe){WorkingDirectory=Path.GetDirectoryName(exe)!,UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
        start.ArgumentList.Add("BackMode"); start.ArgumentList.Add(window.ToString(CultureInfo.InvariantCulture)); start.ArgumentList.Add("-b");
        return start;
    }
    internal Process LaunchBackground(nint window)
    {
        if (_manual) throw new InvalidOperationException("CONFIG_MODE");
        return LaunchDownloader(BackMode(IsolatedExe,window));
    }
    private Process LaunchDownloader(ProcessStartInfo start)
    {
        if (!_tools.FlashEnabled) throw new InvalidOperationException("FLASH_DISABLED");
        if (_configDigest==null || _digest==null || Launched || CountProcesses("Downloader")!=0) throw new InvalidOperationException("CLOSE_DOWNLOADER");
        VerifyDownloaderCopy(IsolatedExe,_downloaderDigest);
        Verify(IsolatedConfig,_configDigest); VerifyFirmware();
        var child=Process.Start(start) ?? throw new InvalidOperationException("DOWNLOADER_START");
        Launched=true;
        return child;
    }
    internal void CheckBeforeSend()
    {
        VerifyFirmware();
        if (_settingsDigest!=SettingsDigest(Firmware,CancellationToken.None)) throw new InvalidDataException("INPUTS_CHANGED");
        if (_project!=null && _settingsDigest!=SettingsDigest(SourceFirmware,CancellationToken.None)) throw new InvalidDataException("INPUTS_CHANGED");
        if (Hash(IsolatedConfig)!=_configDigest)
        {
            // The vendor may rewrite XML formatting or key order at startup. Validate
            // the effective settings instead of treating cosmetic changes as a new task.
            var live=LoadVendorSettings(IsolatedConfig);
            if (_expectedConfig==null || !EquivalentSettings(_expectedConfig,live)) throw new InvalidDataException("CONFIG_DRIFT");
        }
        if (CountProcesses("Downloader")!=1) throw new InvalidOperationException("CLOSE_DOWNLOADER");
    }
    // Normalize only complete status tokens; do not turn arbitrary text containing
    // "success" into evidence or ignore an earlier English failure.
    internal static string NormalizeLog(string text)
    {
        var lines=text.Split('\n');
        for (int i=0;i<lines.Length;i++)
        {
            var line=lines[i].TrimEnd('\r');
            var sep=line.IndexOf(": ",StringComparison.Ordinal);
            if (sep<0) continue;
            var status=line[(sep+2)..].Trim().ToLowerInvariant();
            string? canonical=status switch
            {
                "scan..." or "scanning..." => "扫描中...",
                "start download" or "start downloading" => "开始下载",
                "finish" or "finished" or "complete" or "completed" or "download complete" or "download finished" => "完成",
                "start erase" or "start erasing" => "开始擦除",
                "erase complete" or "erase finished" => "擦除完成",
                _ when status.Contains("error",StringComparison.Ordinal) || status.Contains("fail",StringComparison.Ordinal) || status.Contains("timeout",StringComparison.Ordinal) || status.Contains("cancel",StringComparison.Ordinal) || status.Contains("stop",StringComparison.Ordinal) => "失败",
                _ => null
            };
            if (canonical!=null) lines[i]=line[..(sep+2)]+canonical;
        }
        return string.Join('\n',lines);
    }
    // This is the fresh per-run directory, never the global vendor log directory.
    internal static bool TargetScanLogged(string directory,string port) => ReadRunState(directory,port)=="SCANNING";
    internal static string ReadRunState(string directory,string port,bool eraseBeforeFlash=false)
    {
        try
        {
            if (!Directory.Exists(directory) || (File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0) return "UNKNOWN";
            var files=Directory.EnumerateFiles(directory,"Log_*.txt").Take(2).ToArray();
            if (files.Length!=1) return "UNKNOWN";
            AbProfile.Local(files[0],Path.GetFileName(files[0]));
            using var stream=new FileStream(files[0],FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
            if (stream.Length is <=0 or >65536) return "UNKNOWN";
            var bytes=new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            if (bytes[^1]!='\n' || stream.Length!=bytes.Length) return "UNKNOWN";
            var text=NormalizeLog(AbWire.DecodeText(bytes));
            var lines=text.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length==0 || lines.Any(line=>!line.StartsWith("["+port+"] ",StringComparison.Ordinal))) return "UNKNOWN";
            string last=lines[^1];
            if (last.Contains("串口发送错误",StringComparison.Ordinal)) return "IPC_SERIAL_TX_ERROR";
            if (last.Contains("串口接收错误",StringComparison.Ordinal)) return "IPC_SERIAL_RX_ERROR";
            var state=eraseBeforeFlash ? EraseRunOutcome(text,port) : Outcome(text,port);
            if (state=="SCANNING" && !last.EndsWith(": 扫描中...",StringComparison.Ordinal) && !last.EndsWith(": Scan...",StringComparison.Ordinal)) return "UNKNOWN";
            if (state=="FAILED" && !last.Contains("错误",StringComparison.Ordinal) && !last.Contains("失败",StringComparison.Ordinal) && !last.Contains("超时",StringComparison.Ordinal)) return "UNKNOWN";
            if (state=="DOWNLOADED" && !last.EndsWith(": 完成",StringComparison.Ordinal)) return "UNKNOWN";
            return state;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or DecoderFallbackException) { return "UNKNOWN"; }
    }
    // The optional erase can have its own '完成'. It never counts as a download.
    internal static string EraseRunOutcome(string text,string port)
    {
        bool erase=false, eraseEnd=false, download=false;
        var filtered=new StringBuilder();
        foreach (var raw in text.Split('\n').SkipLast(1))
        {
            string line=raw.TrimEnd('\r');
            if (line.Length==0) continue;
            if (!line.StartsWith("["+port+"] ",StringComparison.Ordinal)) return "UNKNOWN";
            if (line.Contains("错误",StringComparison.Ordinal) || line.Contains("失败",StringComparison.Ordinal) || line.Contains("超时",StringComparison.Ordinal)) return "FAILED";
            if (line.Contains("停止",StringComparison.Ordinal) || line.Contains("取消",StringComparison.Ordinal)) return "UNKNOWN";
            if (line.EndsWith(": 开始擦除",StringComparison.Ordinal))
            {
                if (erase || download) return "UNKNOWN";
                erase=true; continue;
            }
            if (line.EndsWith(": 擦除完成",StringComparison.Ordinal) || (erase && !download && line.EndsWith(": 完成",StringComparison.Ordinal)))
            {
                if (!erase || eraseEnd || download) return "UNKNOWN";
                eraseEnd=true; continue;
            }
            if (erase && (line.EndsWith(": 扫描中...",StringComparison.Ordinal) || line.EndsWith(": Scan...",StringComparison.Ordinal))) return "UNKNOWN";
            if (line.EndsWith(": 开始下载",StringComparison.Ordinal)) download=true;
            filtered.AppendLine(line);
        }
        return erase && !download ? "ERASING" : Outcome(filtered.ToString(),port);
    }
    internal void RecordRelease(bool exited,bool available) { Exited=exited; Released=available; }
}

internal sealed class AbWire(string port,bool eraseBeforeFlash=false)
{
    internal bool Erasing {get;private set;}
    internal static readonly Encoding Encoding936 = CodePagesEncodingProvider.Instance.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback)!;
    private static readonly UTF8Encoding StrictUtf8=new(false,true);
    internal static string DecodeText(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) return StrictUtf8.GetString(bytes[3..]);
        try {return StrictUtf8.GetString(bytes);}
        catch (DecoderFallbackException) {return Encoding936.GetString(bytes);}
    }
    private static readonly string[] Errors = ["失败","错误","fail","error","blockage","取消","cancel","超时","timeout","未完成","未成功","unsuccess"];
    private static readonly string[] Activity = ["初始化","扫描","校验","下载","烧录","download","verify","scan","init"];
    internal nint Window { get; private set; }
    // V1.7.5 keeps target presence and a ready status as separate flags.
    internal bool TargetSeen {get;private set;}
    private bool _readyStatus;
    internal bool Ready => TargetSeen && _readyStatus && !Sent && !Writing && !_startBlocked && !ScanPending && Result==null;
    private bool _startBlocked;
    private bool _portReported;
    internal bool TransferObserved {get;private set;}
    internal void BlockStart() { _startBlocked=true; _readyStatus=false; }
    internal static bool IsTransferText(string value) => value.Contains("写入",StringComparison.Ordinal) || value.Contains("下载",StringComparison.Ordinal) ||
        value.Contains("烧录",StringComparison.Ordinal) || value.Contains("校验",StringComparison.Ordinal) || value.Contains("擦除",StringComparison.Ordinal) ||
        value.Contains("download",StringComparison.OrdinalIgnoreCase) || value.Contains("verify",StringComparison.OrdinalIgnoreCase) ||
        value.Contains("erase",StringComparison.OrdinalIgnoreCase) || value.Contains("writing",StringComparison.OrdinalIgnoreCase);
    internal string Phase {get;private set;}="waiting";
    internal bool Sent {get;private set;}
    internal bool ScanPending {get;private set;}
    internal bool Adopted {get;private set;}
    internal bool InFlight => Sent || Adopted;
    internal bool AdoptScan(AbStartGate gate,bool targetLogConfirmed)
    {
        // Observing a scan is not a start request. Only Commit may spend the gate.
        if (!ScanPending || InFlight || Window==0 || Result!=null || (!TargetSeen && !targetLogConfirmed) || !gate.Pending) return false;
        TargetSeen=true;
        ScanPending=false;
        Adopted=true;
        Scanning=true;
        return true;
    }
    internal static bool ReportsFailure(string message,string port)
    {
        var p=message.Split('|',5);
        if (p[0]=="Error") return true;
        if (p.Length<4 || p[0]!="DownSta" || (p[1].Length!=0 && !p[1].Equals(port,StringComparison.OrdinalIgnoreCase))) return false;
        var status=p[3].ToLowerInvariant();
        var detail=p.Length==5 ? p[4].ToLowerInvariant() : "";
        return Errors.Any(status.Contains) || Errors.Any(detail.Contains);
    }
    internal bool TargetFailure {get;private set;}
    internal bool Scanning {get;private set;}
    internal bool Writing {get;private set;}
    internal bool DownloadObserved {get;private set;}
    internal bool HasCompletionEvidence => InFlight && TargetSeen && Writing && DownloadObserved && Phase=="complete";
    internal string? Result {get;private set;}
    internal decimal? Percent {get;private set;}
    internal bool Commit(AbStartGate gate)
    {
        if (!Ready || Window==0 || Sent || Result!=null || !gate.TryCommit()) return false;
        Sent=true; return true;
    }
    internal static string? Decode(byte[] data)
    {
        if (data.Length is 0 or >65536) return null;
        try
        {
            string text=DecodeText(data.AsSpan(0,data.Length-(data[^1]==0?1:0)));
            return text.Any(char.IsControl) ? null : text;
        }
        catch (DecoderFallbackException) {return null;}
    }
    internal bool Receive(string message,Func<nint,bool> owns)
    {
        if (Result!=null || message.Length>65536) return false;
        var p=message.Split('|',5);
        if (Window==0)
        {
            if (p.Length<2 || p[0]!="StartOK" || !long.TryParse(p[1],NumberStyles.None,CultureInfo.InvariantCulture,out long hwnd) || hwnd<=0 || !owns((nint)hwnd)) return false;
            Window=(nint)hwnd; return true;
        }
        if (!owns(Window)) { Result="IPC_WINDOW_CHANGED";return false; }
        if (p.Length>=3 && p[0]=="DevChange" && p[2].Equals(port,StringComparison.OrdinalIgnoreCase))
        {
            var change=p[1].Trim().ToLowerInvariant();
            if (change is "0" or "remove" or "removed" or "offline" or "disconnect" or "拔出" or "移除")
            {
                TargetSeen=false; _portReported=false; _readyStatus=false; Phase="removed";
                if (Adopted) BlockStart();
                return true;
            }
            _portReported=true;
            TargetSeen=true;
            return true;
        }
        if (p[0]=="Error") {_readyStatus=false;Result="IPC_VENDOR_ERROR";return true;}
        if (p.Length<4 || p[0]!="DownSta") return false;
        var named=p[1].Length>0;
        if (named && !p[1].Equals(port,StringComparison.OrdinalIgnoreCase)) return false;
        // An unscoped status cannot identify the target, but may precede DevChange.
        var status=p[3].Trim().ToLowerInvariant();
        var detail=p.Length==5 ? p[4].Trim().TrimEnd('|').Trim().ToLowerInvariant() : "";
        _readyStatus=false;
        Phase="other";
        if (Errors.Any(status.Contains) || Errors.Any(detail.Contains))
        {
            Phase="error"; TargetFailure=named || TargetSeen; Result="IPC_VENDOR_ERROR"; return true;
        }
        bool transfer=IsTransferText(status) || IsTransferText(detail);
        if (transfer) { TransferObserved=true; BlockStart(); }
        bool numeric=decimal.TryParse(p[2],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var raw);
        bool zero=numeric && raw==0;
        var label=status.TrimEnd('.', '…', ' ');
        bool scan=label is "扫描中" or "扫描" or "scan" or "scanning";
        bool ready=label is "就绪" or "ready" or "设备就绪" or "device ready" or "已就绪" or "设备已就绪";
        // A ready frame after StartDownload is a display signal only, never a
        // second start authorization. A matching init frame may have been omitted.
        if (Sent && Scanning && !Writing && !transfer && ready && zero && (named || _portReported) && detail is "" or "connected")
        {
            Phase="ready";
            return true;
        }
        if (!Sent && !Writing)
        {
            if (!transfer && scan && !InFlight)
            {
                TargetSeen |= named;
                Phase="early_scan"; ScanPending=true;
                return true;
            }
            if (status.Contains("未就绪") || status.Contains("not ready") || status.Contains("unready") || status.Contains("未准备") || detail.Contains("未就绪") || detail.Contains("not ready"))
            { Phase="unready"; return false; }
            if (!transfer && ready)
            {
                Phase="ready";
                TargetSeen |= named;
                _readyStatus=zero && (!Adopted || ((named || _portReported) && detail is "" or "connected"));
                return _readyStatus;
            }
            if (!InFlight)
            {
                if (status.Contains("扫描") || status.Contains("scan") || transfer) Result="IPC_UNEXPECTED_ACTIVITY";
                return false;
            }
            if (numeric && raw>0) BlockStart();
        }
        if ((!named && !TargetSeen) || !numeric || raw<0 || raw>10000) return false;
        var done=status is "完成" or "成功" or "下载完成" or "下载成功" or "烧录完成" or "烧录成功" or "success" or "finish" or "finished" or "done" or "download success" or "download complete" or "download finished" or "download done";
        if (eraseBeforeFlash && !DownloadObserved && (status.Contains("擦除") || status.Contains("eras") || detail.Contains("擦除") || detail.Contains("eras") || done))
        {
            // Erase-only completion is an intermediate state, even at 100%.
            BlockStart(); TransferObserved=true; Erasing=true; Scanning=false; Phase="erase";
            return true;
        }
        if (done)
        {
            Phase="complete";
            Result=Writing && raw==10000 && !eraseBeforeFlash ? "DOWNLOADED" : "IPC_UNCONFIRMED";
            return true;
        }
        if (!Activity.Any(status.Contains)) return false;
        Phase=scan ? "scan" : transfer ? "transfer" : "init";
        if (status.Contains("扫描") || status.Contains("scan"))
        {
            if (Writing || Erasing) return false;
            Scanning=true;
        }
        else if (status.Contains("下载") || status.Contains("烧录") || status.Contains("download") || status.Contains("verify") || status.Contains("校验"))
        {
            Erasing=false;
            DownloadObserved |= status.Contains("下载") || status.Contains("烧录") || status.Contains("download");
            Writing=true; Scanning=false;
        }
        Percent=raw/100m;return true;
    }
}
