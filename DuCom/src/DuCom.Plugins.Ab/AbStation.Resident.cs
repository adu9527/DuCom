using System.Diagnostics;
using System.IO;
using System.Text;
using System.Xml.Linq;

namespace DuCom.Services;

internal sealed partial class AbStation
{
    internal static bool ResidentFirmwareMatches(XDocument doc,string expected)
    {
        var files = doc.Descendants("add").Where(e=>((string?)e.Attribute("key"))?.StartsWith("DownFile",StringComparison.OrdinalIgnoreCase)==true).ToArray();
        return files.Count(e=>(string?)e.Attribute("key")=="DownFile" && string.Equals((string?)e.Attribute("value"),expected,StringComparison.OrdinalIgnoreCase)) == 1 &&
            files.All(e=>e.Attribute("value") is { } a && (a.Value.Length == 0 || a.Value.Equals(expected,StringComparison.OrdinalIgnoreCase)));
    }
    internal static bool EquivalentDcf(string? file, string expected)
    {
        if (string.IsNullOrWhiteSpace(file) || !Path.IsPathFullyQualified(file) || file.StartsWith(@"\\",StringComparison.Ordinal) ||
            file.AsSpan(2).Contains(':') || !Path.GetExtension(file).Equals(".dcf",StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            if (new DriveInfo(Path.GetPathRoot(file)!).DriveType != DriveType.Fixed) return false;
            AbProfile.Local(file,Path.GetFileName(file));
            AbProfile.Local(expected,Path.GetFileName(expected));
            var size = new FileInfo(expected).Length;
            return size > 0 && new FileInfo(file).Length == size && Hash(file) == Hash(expected);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException) { return false; }
    }
    internal static bool VerifiedSelection(XDocument doc,string expected)
    {
        if (ResidentFirmwareMatches(doc,expected)) return true;
        var entries = doc.Root?.Element("appSettings")?.Elements("add").Where(x=>((string?)x.Attribute("key"))?.StartsWith("DownFile",StringComparison.OrdinalIgnoreCase)==true).ToArray() ?? [];
        if (entries.Length > 64 || entries.Count(x=>(string?)x.Attribute("key")=="DownFile" && !string.IsNullOrEmpty((string?)x.Attribute("value"))) != 1) return false;
        var files = entries.Select(e=>(string?)e.Attribute("value")).Where(v=>v != "").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return files.Length is > 0 and <= 8 && files.All(f=>EquivalentDcf(f,expected));
    }
    internal static string FreshOutcome(string text, string baseline, string port)
    {
        if (!text.StartsWith(baseline,StringComparison.Ordinal) || (baseline.Length != 0 && baseline[^1] != '\n')) return "UNKNOWN";
        return Outcome(text[baseline.Length..],port);
    }

    // Borrowed process: never replace vendor configuration or close the user's window.
    internal async Task<string> ObserveResidentAsync(Process tool,string port,Func<bool> sameDevice,Action<string> progress,
        AbTrace trace,Func<Process,int?> readPercent,Action<int> percent,AbStartGate gate,
        Func<Func<bool>,Func<bool>,Func<string>?,string> start,CancellationToken token)
    {
        if (Interlocked.Exchange(ref _started,1) != 0) throw new InvalidOperationException("NO_FRESH_BUILD");
        Preflight(port,tool);
        if (!sameDevice()) return "DEVICE_CHANGED";
        var dir = Path.Combine(Vendor,"DebugDatas");
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(936) ?? throw new InvalidOperationException("GBK");
        Dictionary<string,long> Snapshot() => Directory.Exists(dir) ? Directory.EnumerateFiles(dir,"Log_*.txt").ToDictionary(p=>p,p=>new FileInfo(p).Length,StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase);
        var old = Snapshot();
        var timer = Stopwatch.StartNew();
        TimeSpan? writing = null;
        string? path = null;
        string last = "WAITING", seen = "";
        Task<int?>? sample = null;
        int reported = -1;
        token.ThrowIfCancellationRequested();
        Launched = true;
        using var revoke = token.Register(() => gate.Withdraw());
        bool Idle(bool commit,bool native = false)
        {
            if (!gate.Pending || token.IsCancellationRequested || timer.Elapsed.TotalSeconds >= 8 || tool.HasExited || !sameDevice() || CountProcesses("Downloader") != 1) return false;
            var config = XDocument.Load(Config);
            ValidateResident(config,port);
            if (native && !NativeMode(config)) return false;
            if (commit && !native && !VerifiedSelection(config,Firmware)) { trace.Mark("probe.config_mismatch"); return false; }
            if (Hash(Firmware) != _digest || File.Exists(Config + ".ducom-pending")) return false;
            var current = Snapshot();
            if (current.Count != old.Count || old.Any(kv=>!current.TryGetValue(kv.Key,out var size) || size != kv.Value)) return false;
            return !tool.HasExited && timer.Elapsed.TotalSeconds < 8 && !token.IsCancellationRequested && (commit ? gate.TryCommit() : gate.Pending);
        }
        progress(_tools.AutoStart ? "Ab.Probing" : "Ab.Resident");
        Func<string>? native = NativeAvailable ? () => TriggerNative(()=>Idle(true,true),trace) : null;
        Task<string>? attempt = _tools.AutoStart ? Task.Run(()=>start(()=>Idle(true),()=>Idle(false),native),token) : null;
        bool awaitingLog = false;
        trace.Mark("resident.wait",$"auto={_tools.AutoStart}");
        while (writing.HasValue ? timer.Elapsed-writing.Value < TimeSpan.FromMinutes(3) : timer.Elapsed < TimeSpan.FromMinutes(5))
        {
            await Task.Delay(400,token).ConfigureAwait(false);
            if (tool.HasExited || CountProcesses("Downloader") != 1 || !sameDevice()) return "RESIDENT_UNVERIFIED";
            var now = Snapshot();
            var changed = now.Where(kv=>kv.Value != old.GetValueOrDefault(kv.Key)).ToArray();
            if (changed.Length == 0 && path == null)
            {
                if (attempt is { IsCompleted:true })
                {
                    var answer = await attempt.ConfigureAwait(false);
                    attempt = null;
                    gate.Withdraw();
                    awaitingLog = gate.Committed || answer == "Ab.Started";
                    trace.Mark("resident.probe",$"answer={answer} committed={gate.Committed}");
                    progress(awaitingLog ? "Ab.Started" : answer == "Ab.Verify" ? "Ab.FirmwareCheck" : answer is "Ab.SingleOnly" or "Ab.FirmwareCheck" ? answer : "Ab.Resident");
                }
                if (attempt != null && timer.Elapsed.TotalSeconds >= 8)
                {
                    gate.Withdraw(); attempt = null;
                    trace.Mark("resident.timeout",$"committed={gate.Committed}");
                    awaitingLog = gate.Committed;
                    progress(awaitingLog ? "Ab.Started" : "Ab.Resident");
                }
                if (awaitingLog && timer.Elapsed.TotalSeconds >= 25) return "NO_DOWNLOAD_LOG";
                continue;
            }
            gate.Withdraw(); attempt = null;
            if (changed.Length != 1 || path != null && path != changed[0].Key) return "LOG_AMBIGUOUS";
            path = changed[0].Key;
            long offset = old.GetValueOrDefault(path);
            if (changed[0].Value < offset || changed[0].Value-offset > 1048576) return "LOG_CHANGED";
            using var stream = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
            if (offset > 0) { stream.Position = offset-1; if (stream.ReadByte() != 10) return "LOG_CHANGED"; }
            using var reader = new StreamReader(stream,encoding);
            var text = await reader.ReadToEndAsync(token).ConfigureAwait(false);
            if (!text.StartsWith(seen,StringComparison.Ordinal)) return "LOG_CHANGED";
            seen = text[..(text.LastIndexOf('\n')+1)];
            var state = FreshOutcome(text,"",port);
            if (state is "UNKNOWN" or "FAILED") return state;
            if (writing.HasValue && state is "WAITING" or "SCANNING") return "RESIDENT_UNVERIFIED";
            if (state != last)
            {
                trace.Mark("resident.state","state="+state);
                last = state;
                if (state == "SCANNING") progress("Ab.Scan");
                if (state == "WRITING") { writing = timer.Elapsed; progress("Ab.Writing"); }
            }
            if (state == "WRITING")
            {
                if (sample is {IsCompletedSuccessfully:true} && sample.Result is int value && value > reported && value is >= 0 and < 100) { reported = value; percent(value); }
                if (sample == null || sample.IsCompleted) sample = Task.Run(()=>readPercent(tool),token);
            }
            if (state != "DOWNLOADED") continue;
            var config = XDocument.Load(Config);
            ValidateResident(config,port);
            bool verified = VerifiedSelection(config,Firmware) && Hash(Firmware) == _digest;
            trace.Mark("resident.verify",$"samePath={ResidentFirmwareMatches(config,Firmware)} verified={verified}");
            if (!verified) return "RESIDENT_UNVERIFIED";
            progress("Ab.Finished"); percent(100);
            return "DOWNLOADED";
        }
        return writing.HasValue ? "WRITE_TIMEOUT" : "NO_DOWNLOAD_LOG";
    }
}
