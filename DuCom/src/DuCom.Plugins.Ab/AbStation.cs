using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace DuCom.Services;

internal sealed partial class AbStation
{
    private readonly AbProfile _tools;
    private readonly AbChoice? _project;
    private AbChoice _choice => _project ?? throw new InvalidOperationException("NO_PROJECT");
    private readonly string _projectHash = "";
    private readonly string _ideDigest = "";
    private readonly string? _selectedFirmware;
    private string Ide => _tools.Ide;
    private string Downloader => _tools.Downloader;
    private string Vendor => Path.GetDirectoryName(Downloader)!;
    private string Config => Path.Combine(Vendor, "Downloader.config");
    private string Sandbox => Path.GetDirectoryName(Run)!;
    private string ProjectSuffix { get; } = "";
    internal string Run { get; }
    internal bool Launched { get; private set; }
    internal bool Exited { get; private set; }
    internal bool ConfigPending { get; private set; }
    internal string? Digest => _digest;
    internal AbStation(AbProfile tools, AbChoice choice, string id)
    {
        _tools = tools; _project = choice;
        AbProfile.Local(Ide,"codeblocks.exe");
        _ideDigest = Hash(Ide);
        var chip = Directory.GetParent(choice.Path)!;
        if (chip.Parent?.Name.Equals("projects", StringComparison.OrdinalIgnoreCase) != true ||
            chip.Parent.Parent?.Parent == null ||
            !chip.Name.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '+')) throw new InvalidDataException("UNSUPPORTED_LAYOUT");
        ProjectSuffix = Path.Combine("app", "projects", chip.Name, "app.cbp");
        _projectHash = Hash(choice.Path);
        if (!AbProfile.Targets(choice.Path).Contains(choice.Target, StringComparer.Ordinal)) throw new InvalidDataException("TARGET_CHANGED");
        // Keep legacy helper paths short, independent of SDK nesting and permissions.
        Run = Path.Combine(AbProfile.Home, "DuComRuns", id);
        var relativeRun=Path.GetRelativePath(SourceRoot,Run);
        if (!Path.IsPathFullyQualified(relativeRun) && !relativeRun.StartsWith(@"..\",StringComparison.Ordinal))
            throw new InvalidDataException("UNSUPPORTED_LAYOUT");
    }
    // A file selected by the user is a separate, one-shot input, never a build cache entry.
    private AbStation(AbProfile tools, string file, string runDirectory, CancellationToken token)
    {
        _tools = tools;
        Run = runDirectory;
        token.ThrowIfCancellationRequested();
        AbProfile.Local(file,Path.GetFileName(file));
        if (new FileInfo(file).Length == 0) throw new InvalidDataException("INVALID_FIRMWARE");
        _selectedFirmware = file;
        _digest = Hash(file);
        _settingsDigest = SettingsDigest(file,token);
    }
    internal static AbStation FromFirmware(AbProfile tools, string file, AbTrace trace, CancellationToken token) =>
        new(tools,file,Path.Combine(AbProfile.Home,"DuComRuns",trace.Id),token);
    internal string Firmware => _selectedFirmware ?? Path.Combine(Run, Path.GetDirectoryName(ProjectSuffix)!, @"Output\bin\app.dcf");
    internal void VerifyFirmware()
    {
        AbProfile.Local(Firmware,Path.GetFileName(Firmware));
        if (_digest == null || Hash(Firmware) != _digest) throw new InvalidDataException("INVALID_FIRMWARE");
    }
    private string? _digest;
    private int _started;
    internal static string Hash(string file)
    {
        using var input = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(input));
    }
    private static int CountProcesses(string name)
    {
        var processes = Process.GetProcessesByName(name);
        foreach (var p in processes) p.Dispose();
        return processes.Length;
    }
    private static void Verify(string file, string expected)
    {
        if (Hash(file) != expected) throw new InvalidDataException("PROFILE_CHANGED_" + Path.GetFileName(file));
    }
    internal static Process? Resident(AbProfile tools)
    {
        var all = Process.GetProcessesByName("Downloader");
        if (all.Length == 0) return null;
        try
        {
            using var host = Process.GetCurrentProcess();
            if (all.Length == 1 && !all[0].HasExited && all[0].SessionId == host.SessionId &&
                string.Equals(all[0].MainModule?.FileName,tools.Downloader,StringComparison.OrdinalIgnoreCase)) return all[0];
            throw new InvalidOperationException("CLOSE_DOWNLOADER");
        }
        catch { foreach (var item in all) item.Dispose(); throw; }
    }
    internal void Preflight(string port, Process? resident = null)
    {
        _tools.CheckDownloader();
        if (_digest is null || CountProcesses("Downloader") != (resident == null ? 0 : 1) || resident?.HasExited == true) throw new InvalidOperationException("CLOSE_DOWNLOADER");
        if (File.Exists(Config + ".ducom-pending")) throw new InvalidOperationException("RECOVERY_REQUIRED");
        Verify(_choice.Path, _projectHash); Verify(Firmware, _digest);
        if (_inputs == null || _inputs != BuildFingerprint(new AbBuildGate(),CancellationToken.None)) throw new InvalidOperationException("INPUTS_CHANGED");
        if (resident == null) PrepareConfig(XDocument.Load(Config),port,Firmware);
        else ValidateResident(XDocument.Load(Config),port);
    }
    private string? _inputs;
    internal static string BuildFlag(bool rebuild) => rebuild ? "--rebuild" : "--build";
    private string CachePath => Path.Combine(AbProfile.Home,"build-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        "ab108\0" + _choice.Path + "\0" + _choice.Target + "\0" + Ide + "\0" + _ideDigest))) + ".cache");
    internal void StoreBuild(AbTrace trace, bool invalidate = false)
    {
        try
        {
            var temp = CachePath + "." + trace.Id;
            File.WriteAllLines(temp,invalidate ? ["invalid"] : [Path.GetFileName(Run),_projectHash,_inputs!,_digest!,_indexDigest ?? "0",_settingsDigest ?? "0"]);
            File.Move(temp,CachePath,true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { trace.Mark("cache.write_failed"); }
    }
    internal AbStation? PreviousBuild(AbTrace trace)
    {
        try
        {
            if (!File.Exists(CachePath) || new FileInfo(CachePath).Length > 512) return null;
            AbProfile.Local(CachePath,Path.GetFileName(CachePath));
            var fields = File.ReadAllLines(CachePath);
            if (fields.Length is not (4 or 5 or 6) || fields[0].Length != 12 || fields[1] != _projectHash || fields[2].Length != 64 || fields[3].Length != 64 || !fields.All(f => f.All(char.IsAsciiHexDigit))) return null;
            if (fields.Length==6 && fields[5]!="0" && fields[5].Length!=64) return null;
            var previous = new AbStation(_tools,_choice,fields[0]) { _inputs=fields[2], _digest=fields[3], _indexDigest=fields.Length>=5 && fields[4].Length==64 ? fields[4] : null, _settingsDigest=fields.Length==6 && fields[5].Length==64 ? fields[5] : null };
            if (previous._ideDigest != _ideDigest) return null;
            if (fields.Length<6 && Directory.Exists(Path.Combine(Path.GetDirectoryName(_choice.Path)!,"Output","bin","Settings"))) return null;
            AbProfile.Local(previous.Firmware,"app.dcf");
            return previous;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { trace.Mark("cache.unavailable"); return null; }
    }
    private string SourceRoot => Directory.GetParent(_choice.Path)!.Parent!.Parent!.FullName;
    private string SourceFirmware => Path.Combine(Path.GetDirectoryName(_choice.Path)!,"Output","bin","app.dcf");
    private string BuildFingerprint(AbBuildGate gate,CancellationToken token,string? dest=null) =>
        Fingerprint(SourceRoot,gate,token,dest,Path.Combine(Path.GetDirectoryName(SourceFirmware)!,"Settings"));
    internal static string Fingerprint(string source, AbBuildGate gate, CancellationToken token, string? dest = null,string? settings=null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        VisitInputs(source,dest,gate,hash,"",settings,token);
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    internal bool Reuse(AbStation previous, AbBuildGate gate, CancellationToken token)
    {
        if (previous._inputs == null || previous._digest == null || previous._tools != _tools || previous._ideDigest != _ideDigest ||
            previous._choice.Path != _choice.Path || previous._choice.Target != _choice.Target || previous._projectHash != _projectHash ||
            !File.Exists(previous.Firmware) || previous._digest != Hash(previous.Firmware) ||
            BuildFingerprint(gate,token) != previous._inputs) return false;
        gate.Wait(token);
        AbProfile.Local(previous.Firmware,"app.dcf");
        if (SettingsDigest(previous.Firmware,token)!=previous._settingsDigest) return false;
        if (Directory.Exists(Run) || (File.GetAttributes(Sandbox) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("INVALID_RUN");
        Directory.CreateDirectory(Path.GetDirectoryName(Firmware)!);
        File.Copy(previous.Firmware,Firmware,false);
        Verify(Firmware,previous._digest);
        // A .setting is a Downloader input, not a compiler input. Always stage the
        // current project files, even when reusing a verified DCF for download only.
        _settingsDigest=SettingsDigest(SourceFirmware,token);
        CopySettings(SourceFirmware,Firmware,_settingsDigest,gate,token);
        _inputs = previous._inputs;
        _digest = previous._digest;
        return true;
    }
    private static void VisitInputs(string source, string? dest, AbBuildGate gate, IncrementalHash hash, string relative, string? settings,CancellationToken token)
    {
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("LINK_NOT_ALLOWED");
        if (dest != null) Directory.CreateDirectory(dest);
        foreach (string entry in Directory.EnumerateFileSystemEntries(source).Order(StringComparer.Ordinal))
        {
            gate.Wait(token);
            var name = Path.GetFileName(entry);
            string rel = Path.Combine(relative, name);
            var attr = File.GetAttributes(entry);
            if ((attr & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("LINK_NOT_ALLOWED");
            if (name is ".git" or ".workbuddy" || rel.EndsWith(@"\Output\obj", StringComparison.OrdinalIgnoreCase)) continue;
            string? target = dest == null ? null : Path.Combine(dest, name);
            if ((attr & FileAttributes.Directory) != 0)
            {
                hash.AppendData(Encoding.UTF8.GetBytes("D" + rel + "\0"));
                VisitInputs(entry,target,gate,hash,rel,settings,token);
            }
            else if (name.ToLowerInvariant() is not ("app.dcf" or "app.rv32" or "app.bin" or "app.depend" or "app.layout" or "appxm.o"))
            {
                if (target != null) File.Copy(entry,target,false);
                if (source.Equals(settings,StringComparison.OrdinalIgnoreCase) && Path.GetExtension(name).Equals(".setting",StringComparison.OrdinalIgnoreCase)) continue;
                hash.AppendData(Encoding.UTF8.GetBytes("F" + rel + "\0"));
                using var input = File.OpenRead(target ?? entry);
                hash.AppendData(SHA256.HashData(input));
            }
        }
    }
    internal static void ConfigureBuildEnvironment(ProcessStartInfo start, string run)
    {
        // Code::Blocks and all SDK subprocesses inherit this environment, never the
        // other way around. A PyInstaller one-file helper needs a writable short path.
        var folder=Path.Combine(AbProfile.Home,"tmp",Path.GetFileName(run));
        try
        {
            Directory.CreateDirectory(folder);
            using var probe=new FileStream(Path.Combine(folder,".probe"),FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
            probe.WriteByte(0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("BUILD_TEMP_UNAVAILABLE",ex);
        }
        start.Environment["TEMP"]=start.Environment["TMP"]=start.Environment["TMPDIR"]=folder;
        start.Environment["PYINSTALLER_RESET_ENVIRONMENT"]="1";
    }
    internal async Task BuildAsync(bool rebuild, AbTrace trace, AbBuildGate gate, CancellationToken token, AbStation? prior = null)
    {
        trace.Mark("build.validate", $"rebuild={rebuild} project={_projectHash[..12]} targetIndex={Array.IndexOf(AbProfile.Targets(_choice.Path),_choice.Target)}");
        if (Directory.Exists(Run)) throw new InvalidOperationException("RUN_EXISTS");
        if (CountProcesses("codeblocks") != 0) throw new InvalidOperationException("CLOSE_IDE");
        trace.Mark("build.tool",$"ideVersion={AbProfile.ToolVersion(Ide)}");
        var project = _choice.Path;
        trace.Mark("build.copy");
        if (Directory.Exists(Sandbox) && (File.GetAttributes(Sandbox) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("LINK_NOT_ALLOWED");
        _inputs = BuildFingerprint(gate,token,Path.Combine(Run,"app"));
        string cbp = Path.Combine(Run, ProjectSuffix);
        string bin = Path.GetDirectoryName(Firmware)!;
        Verify(cbp, _projectHash);
        trace.Mark("hooks.verify");
        ValidateHooks(XDocument.Load(cbp));
        AbBuildScripts.Prepare(bin);
        if (File.Exists(Firmware)) throw new InvalidDataException("STALE_DCF");
        SeedObjects(rebuild ? null : prior,gate,trace,token);
        var start = new ProcessStartInfo(Ide) { WorkingDirectory = Path.GetDirectoryName(cbp)!, UseShellExecute = false,
            CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("--no-splash-screen");
        start.ArgumentList.Add(BuildFlag(rebuild));
        start.ArgumentList.Add("--target=" + _choice.Target);
        start.ArgumentList.Add(cbp);
        ConfigureBuildEnvironment(start,Run);
        token.ThrowIfCancellationRequested();
        gate.Wait(token);
        // Check only against the user's executable at the start of this task, not a release allowlist.
        AbProfile.Local(Ide,"codeblocks.exe");
        Verify(Ide,_ideDigest);
        token.ThrowIfCancellationRequested();
        var began = DateTime.UtcNow;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("IDE_START_FAILED");
        trace.Mark("build.start", $"pid={process.Id} flag={BuildFlag(rebuild)}");
        await using var stdout = File.Create(Path.Combine(Run, "build.log"));
        await using var stderr = File.Create(Path.Combine(Run, "build-errors.log"));
        await Task.WhenAll(process.WaitForExitAsync(token), process.StandardOutput.BaseStream.CopyToAsync(stdout,token),
            process.StandardError.BaseStream.CopyToAsync(stderr,token)).WaitAsync(TimeSpan.FromMinutes(6),token).ConfigureAwait(false);
        trace.Mark("build.exit", $"exit={process.ExitCode} stdout={stdout.Length} stderr={stderr.Length}");
        if (process.ExitCode != 0)
        {
            await stdout.FlushAsync(token).ConfigureAwait(false);
            await stderr.FlushAsync(token).ConfigureAwait(false);
            foreach (var stream in new[] { stdout, stderr })
            {
                stream.Position = 0;
                using var errors = new StreamReader(stream,Encoding.UTF8,leaveOpen:true);
                int seen = 0;
                while (await errors.ReadLineAsync(token).ConfigureAwait(false) is { } line && seen < 4)
                {
                    var category = BuildIssue(line);
                    if (category == null) continue;
                    trace.Mark("build.issue", "category=" + category);
                    seen++;
                }
            }
        }
        var preflight = Path.Combine(bin,AbBuildScripts.PreMarker);
        if (!File.Exists(preflight) && File.Exists(Path.Combine(bin,AbBuildScripts.PreStarted))) throw new InvalidDataException("PREBUILD_INCOMPLETE");
        if (process.ExitCode != 0) throw new InvalidOperationException($"BUILD_EXIT_{process.ExitCode}");
        if (!File.Exists(preflight) || new FileInfo(preflight).Length > 16 || File.ReadAllText(preflight).Trim() != "ok")
            throw new InvalidDataException("PREBUILD_INCOMPLETE");
        await gate.WaitAsync(token).ConfigureAwait(false);
        foreach (var file in new[] { "app.rv32", "app.bin", "app.dcf" })
        {
            var info = new FileInfo(Path.Combine(bin, file));
            if (!info.Exists || info.Length == 0 || info.LastWriteTimeUtc < began.AddSeconds(-2)) throw new InvalidDataException("NO_FRESH_" + file);
        }
        if (_inputs != BuildFingerprint(gate,token)) throw new InvalidOperationException("INPUTS_CHANGED");
        _digest = Hash(Firmware);
        _settingsDigest = SettingsDigest(Firmware,token);
        SaveObjects(trace,token);
        trace.Mark("build.ok", $"dcfBytes={new FileInfo(Firmware).Length} sha256prefix={_digest[..12]}");
    }

    internal static string? BuildIssue(string line)
    {
        foreach (var (text, category) in new[] { ("undefined reference", "LINK_SYMBOL"), ("No such file", "MISSING_FILE"), ("Permission denied", "ACCESS"), ("not found", "NOT_FOUND"), ("fatal error", "FATAL"), ("error:", "COMPILE"), ("failed", "FAILED") })
            if (line.Contains(text,StringComparison.OrdinalIgnoreCase)) return category;
        return null;
    }
    internal static void ValidateHooks(XDocument doc)
    {
        if (doc.Descendants().Any(x => x.Name.LocalName is "Script" or "MakeCommands" or "Makefile")) throw new InvalidDataException("CUSTOM_BUILD");
        if (doc.Descendants("Project").Elements("Option").Attributes("title").Any(a=>!a.Value.Equals("app",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("CUSTOM_BUILD");
        foreach (var attr in doc.Descendants().Attributes("buildCommand"))
        {
            if (attr.Value.Trim() is not ("" or "$compiler $options $includes -E -P -x c -c $file -o $(TARGET_OUTPUT_DIR)appxm.o" or "$compiler $options $includes -E -P -x c -c $file -o $(TARGET_OBJECT_DIR)ram.o"))
                throw new InvalidDataException("CUSTOM_BUILD");
        }
        foreach (var attr in doc.Descendants().Attributes().Where(a => a.Name.LocalName is "before" or "after" && a.Parent?.Name.LocalName == "Add"))
        {
            var cmd = attr.Value.Trim().Replace('/','\\');
            if (cmd is @"Output\bin\copy_tone.bat" or @"Output\bin\anc.bat" or @"Output\bin\prebuild.bat $(PROJECT_NAME)" or @"Output\bin\postbuild.bat $(PROJECT_NAME)") continue;
            if (!System.Text.RegularExpressions.Regex.IsMatch(cmd, "^\\$compiler \\$options \\$includes -E -P -x c -c \"\\$\\(PROJECT_DIR\\)[Oo]utput\\\\bin\\\\(copy_tone|anc|res|res_user|flash_usage)\\.xm\" -o \"\\$\\(PROJECT_DIR\\)[Oo]utput\\\\bin\\\\\\1\\.(bat|ps1)\"$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)) throw new InvalidDataException("UNVERIFIED_HOOK");
        }
    }
    internal static void CheckInterrupted(AbProfile tools, AbTrace trace)
    {
        if (CountProcesses("Downloader") != 0) throw new InvalidOperationException("CLOSE_DOWNLOADER");
        var config = Path.Combine(Path.GetDirectoryName(tools.Downloader)!, "Downloader.config");
        if (!File.Exists(config + ".ducom-pending")) return;
        trace.Mark("recovery.check");
        RecoverConfig(tools,manual:false);
        trace.Mark("recovery.restored");
    }
    internal static void RecoverConfig(AbProfile tools, bool manual = true)
    {
        tools.CheckDownloader();
        var config = Path.Combine(Path.GetDirectoryName(tools.Downloader)!, "Downloader.config");
        var pending = config + ".ducom-pending";
        AbProfile.Local(pending, "Downloader.config.ducom-pending");
        if (CountProcesses("Downloader") != 0) throw new InvalidOperationException("CLOSE_DOWNLOADER");
        var currentHash = Hash(config);
        var backupHash = Hash(pending);
        var current = XDocument.Load(config);
        var firmware = current.Descendants("add").Single(x => (string?)x.Attribute("key") == "DownFile").Attribute("value")?.Value;
        if (string.IsNullOrEmpty(firmware) || !firmware.Contains(@"\DuComRuns\",StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("RECOVERY_CHANGED");
        var run = Directory.GetParent(firmware)?.Parent?.Parent?.Parent?.Parent?.Parent;
        if (run?.Parent?.Name != "DuComRuns" || run.Name.Length != 12 || !run.Name.All(char.IsAsciiHexDigit) ||
            !Path.IsPathFullyQualified(firmware) || firmware.StartsWith(@"\\",StringComparison.Ordinal) ||
            !System.Text.RegularExpressions.Regex.IsMatch(Path.GetRelativePath(run.FullName,firmware), @"\Aapp\\projects\\[A-Za-z0-9_-]+\\Output\\bin\\app\.dcf\z",System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)) throw new InvalidOperationException("RECOVERY_CHANGED");
        var before = Path.Combine(run.FullName,"Downloader.config.before");
        if (!File.Exists(before)) throw new InvalidOperationException("RECOVERY_CHANGED");
        AbProfile.Local(before,"Downloader.config.before");
        if (Hash(before) != backupHash) throw new InvalidOperationException("RECOVERY_CHANGED");
        var selected = current.Descendants("add").Where(x => TryCanonicalPort((string?)x.Attribute("key") ?? "",out _) && string.Equals((string?)x.Attribute("value"),"True",StringComparison.OrdinalIgnoreCase)).ToArray();
        if (!manual)
        {
            if (selected.Length != 1) throw new InvalidOperationException("RECOVERY_CHANGED");
            var original = XDocument.Load(pending);
            var port = selected[0].Attribute("key")!.Value;
            var expected = PrepareConfig(original,port,firmware);
            if (!XNode.DeepEquals(expected.Root,current.Root))
            {
                var originalPorts = original.Descendants("add").Where(x => TryCanonicalPort((string?)x.Attribute("key") ?? "",out _) && string.Equals((string?)x.Attribute("value"),"True",StringComparison.OrdinalIgnoreCase)).ToArray();
                if (originalPorts.Length != 1 || (string?)originalPorts[0].Attribute("key") != port || !MatchesInterrupted(expected,current))
                    throw new InvalidOperationException("RECOVERY_CHANGED");
            }
        }
        if (CountProcesses("Downloader") != 0) throw new InvalidOperationException("CLOSE_DOWNLOADER");
        var snapshot = Path.Combine(run.FullName,"Downloader.config.recovery-" + Guid.NewGuid().ToString("N"));
        File.Copy(config,snapshot,false);
        if (Hash(snapshot) != currentHash || Hash(config) != currentHash || Hash(pending) != backupHash || Hash(before) != backupHash)
            throw new InvalidOperationException("RECOVERY_CHANGED");
        if (CountProcesses("Downloader") != 0) throw new InvalidOperationException("CLOSE_DOWNLOADER");
        File.Replace(pending,config,null);
        if (Hash(config) != backupHash) throw new InvalidOperationException("RECOVERY_CHANGED");
    }
    internal static bool MatchesInterrupted(XDocument expected, XDocument current)
    {
        if (XNode.DeepEquals(expected.Root,current.Root)) return true;
        // Accept only the observed paired rewrite. Never ignore arbitrary USB or mode changes.
        var normalized = new XDocument(current);
        var settings = normalized.Root?.Element("appSettings");
        if (settings == null) return false;
        var usb = settings.Elements("add").Where(e => (string?)e.Attribute("key") == "usbEnable").ToArray();
        var config = settings.Elements("add").Where(e => (string?)e.Attribute("key") == "ConfigEnable").ToArray();
        if (usb.Length != 1 || usb[0].HasElements || usb[0].Value.Length != 0 || usb[0].Attributes().Count() != 2 ||
            (string?)usb[0].Attribute("value") != "True" || config.Length != 1 || (string?)config[0].Attribute("value") != "False") return false;
        usb[0].Remove();
        config[0].SetAttributeValue("value","True");
        return XNode.DeepEquals(expected.Root,normalized.Root);
    }
    private static bool TryCanonicalPort(string value, out string canonical)
    {
        canonical = value.ToUpperInvariant();
        return canonical is { Length: >= 4 and <= 12 } && canonical.StartsWith("COM",StringComparison.Ordinal) && canonical[3] != '0' && canonical[3..].All(char.IsAsciiDigit);
    }
    internal static XDocument PrepareConfig(XDocument original, string port, string firmware)
    {
        if (!TryCanonicalPort(port, out var canonical) || canonical != port) throw new InvalidDataException("INVALID_PORT");
        var doc = new XDocument(original);
        var section = doc.Root?.Elements("appSettings").SingleOrDefault() ?? throw new InvalidDataException("CONFIG_MISSING");
        if (section.HasAttributes || section.Elements().Any(e=>e.Name != "add")) throw new InvalidDataException("CONFIG_FORMAT");
        bool found = false;
        foreach (var e in section.Elements("add"))
        {
            string key = (string?)e.Attribute("key") ?? "";
            if (TryCanonicalPort(key, out _))
            {
                if (key == port) found = true;
                e.SetAttributeValue("value", key == port ? "True" : "False");
            }
            if (key.StartsWith("DownFile", StringComparison.OrdinalIgnoreCase)) e.SetAttributeValue("value", key is "DownFile" or "DownFile1" ? firmware : "");
        }
        if (!found) section.Add(new XElement("add", new XAttribute("key",port),new XAttribute("value","True")));
        ValidateConfig(doc,firmware,port);
        return doc;
    }
    internal static bool ManualMode(XDocument doc)
    {
        var keys = doc.Root?.Element("appSettings")?.Elements("add").Select(e => (string?)e.Attribute("key")).ToArray() ?? [];
        return !keys.Contains("AutoStart",StringComparer.OrdinalIgnoreCase) && !keys.Contains("StartDownMode",StringComparer.OrdinalIgnoreCase);
    }
    internal static void ValidateResident(XDocument doc,string port)
    {
        var settings = doc.Root?.Elements("appSettings").SingleOrDefault()?.Elements("add").ToDictionary(
            e => (string?)e.Attribute("key") ?? "",e => (string?)e.Attribute("value") ?? "",StringComparer.OrdinalIgnoreCase) ?? throw new InvalidDataException("CONFIG_MISSING");
        if (!TryCanonicalPort(port,out _) || !string.Equals(settings.GetValueOrDefault(port),"True",StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(settings.GetValueOrDefault("COMEnable"),"True",StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(settings.GetValueOrDefault("DebugMode"),"True",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("CONFIG_MODE");
        if (settings.Any(p => p.Key.StartsWith("COM",StringComparison.OrdinalIgnoreCase) && p.Key != port && p.Key != "COMEnable" && !p.Value.Equals("False",StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException("MULTIPLE_PORTS");
    }
    internal static void ValidateConfig(XDocument doc, string expected, string port = "COM3")
    {
        var settings = doc.Root?.Element("appSettings")?.Elements("add").ToDictionary(
            e => (string?)e.Attribute("key") ?? "", e => (string?)e.Attribute("value") ?? "", StringComparer.OrdinalIgnoreCase)
            ?? throw new InvalidDataException("CONFIG_MISSING");
        foreach (var key in ManualMode(doc) ? new[] { port, "COMEnable", "DebugMode" } : new[] { port, "COMEnable", "AutoStart", "StartDownMode", "DebugMode" })
            if (!string.Equals(settings.GetValueOrDefault(key), "True", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("CONFIG_MODE");
        foreach (var pair in settings)
        {
            if (pair.Key.StartsWith("COM", StringComparison.OrdinalIgnoreCase) && pair.Key != port && pair.Key != "COMEnable" &&
                !pair.Value.Equals("False", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("MULTIPLE_PORTS");
            if (pair.Key.StartsWith("DownFile", StringComparison.OrdinalIgnoreCase) && pair.Value.Length != 0 &&
                !pair.Value.Equals(expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("OTHER_DCF");
        }
        if (settings.GetValueOrDefault("DownFile") != expected || settings.GetValueOrDefault("DownFile1") != expected)
            throw new InvalidDataException("WRONG_DCF");
    }

    internal static string Outcome(string log, string port = "COM3")
    {
        bool scanning = false, started = false, finished = false;
        foreach (var raw in log.Split('\n').SkipLast(1))
        {
            var line = raw.TrimEnd('\r');
            if (!line.StartsWith("[COM", StringComparison.OrdinalIgnoreCase)) continue;
            if (!line.StartsWith("[" + port + "] ", StringComparison.Ordinal)) return "UNKNOWN";
            if (line.Contains("失败", StringComparison.Ordinal) || line.Contains("错误", StringComparison.Ordinal) || line.Contains("超时", StringComparison.Ordinal)) return "FAILED";
            if (line.EndsWith(": 开始擦除", StringComparison.Ordinal) || line.Contains("停止", StringComparison.Ordinal)) return "UNKNOWN";
            if (line.EndsWith(": 扫描中...", StringComparison.Ordinal) || line.EndsWith(": Scan...", StringComparison.Ordinal))
            {
                if (started) return "UNKNOWN";
                scanning = true;
            }
            if (line.Contains(": 开始:", StringComparison.Ordinal)) scanning = false;
            if (line.EndsWith(": 开始下载", StringComparison.Ordinal))
            {
                if (started) return "UNKNOWN";
                started = true;
            }
            if (line.EndsWith(": 完成", StringComparison.Ordinal))
            {
                if (!started || finished) return "UNKNOWN";
                finished = true;
            }
        }
        return finished ? "DOWNLOADED" : started ? "WRITING" : scanning ? "SCANNING" : "WAITING";
    }

    internal async Task<string> DownloadOnceAsync(string port, Func<bool> sameDevice, Action<string> progress, AbTrace trace,
        Func<Process, Func<bool>, AbTrace, string> startOnce, Action<Process,bool,AbTrace> background, Func<Process,nint> window, AbStartGate startGate,
        Func<Process,int?> readPercent, Action<int> percent, CancellationToken token)
    {
        if (_digest is null || Interlocked.Exchange(ref _started, 1) != 0) throw new InvalidOperationException("NO_FRESH_BUILD");
        _tools.CheckDownloader();
        var downloaderDigest = Hash(Downloader);
        trace.Mark("download.prepare", $"port={port} build={Path.GetFileName(Run)} hash={_digest[..12]}");
        Preflight(port);
        if (!sameDevice()) throw new InvalidOperationException("DEVICE_CHANGED");
        var logs = Directory.CreateDirectory(Path.Combine(Vendor, "DebugDatas")).FullName;
        var old = Directory.GetFiles(logs, "Log_*.txt").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existing = old.Select(p=>new FileInfo(p)).Select(f=>(File:f,Size:f.Length,Write:f.LastWriteTimeUtc)).ToArray();
        bool OriginalLogsUnchanged() => existing.All(item=>
        {
            var info = new FileInfo(item.File.FullName);
            return info.Exists && info.Length == item.Size && info.LastWriteTimeUtc == item.Write;
        });
        var backup = Path.Combine(Run, "Downloader.config.before");
        var pending = Config + ".ducom-pending";
        if (File.Exists(pending)) throw new InvalidOperationException("RECOVERY_REQUIRED");
        File.Copy(Config, backup, false);
        var doc = PrepareConfig(XDocument.Load(backup,LoadOptions.PreserveWhitespace),port,Firmware);
        string next = Config + "." + trace.Id + ".tmp";
        doc.Save(next, SaveOptions.DisableFormatting);
        ValidateConfig(XDocument.Load(next), Firmware, port);
        Verify(Firmware, _digest);
        if (File.Exists(pending) || Hash(backup) != Hash(Config) || !sameDevice() || CountProcesses("Downloader") != 0)
            throw new InvalidOperationException("CONFIG_CHANGED");
        File.Replace(next, Config, pending);
        Process? tool = null;
        bool automatic = _tools.AutoStart;
        bool quiet = automatic && _tools.Quiet;
        bool minimized = false;
        try
        {
            ValidateConfig(XDocument.Load(Config), Firmware, port);
            Verify(Firmware, _digest);
            if (!sameDevice()) throw new InvalidOperationException("DEVICE_CHANGED");
            trace.Mark("config.single_port", $"port={port} auto={automatic}");
            token.ThrowIfCancellationRequested();
            VerifyDownloaderCopy(Downloader,downloaderDigest);
            tool = Process.Start(new ProcessStartInfo(Downloader) { WorkingDirectory = Vendor, UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Normal })
                ?? throw new InvalidOperationException("START_FAILED");
            Launched = true;
            trace.Mark("downloader.start", $"pid={tool.Id} quiet={quiet}");
            Task<string>? attempt = null;
            TimeSpan probeAt = default;
            progress("Ab.Probing");
            var timer = Stopwatch.StartNew();
            var encoding = CodePagesEncodingProvider.Instance.GetEncoding(936) ?? throw new InvalidOperationException("GBK");
            TimeSpan? writingAt = null;
            Task<int?>? sample = null;
            int reported = -1;
            bool attemptClosed = !automatic;
            string? logPath = null;
            string previous = string.Empty;
            string last = "Ab.Waiting";
            void Report(string key)
            {
                if (key == last) return;
                last = key;
                if (key is "Ab.Scan" or "Ab.Writing" or "Ab.Finished") startGate.Withdraw();
                trace.Mark(key);
                progress(key);
            }
            using var revoke = token.Register(() => startGate.Withdraw());
            if (attemptClosed) Report("Ab.Manual");
            bool StillIdle()
            {
                if (!startGate.Pending || token.IsCancellationRequested || timer.Elapsed > TimeSpan.FromSeconds(18) || !sameDevice() || CountProcesses("Downloader") != 1 || tool.HasExited) return false;
                var live = XDocument.Load(Config);
                if (ManualMode(live) != ManualMode(doc)) return false;
                ValidateConfig(live, Firmware, port);
                Verify(Firmware, _digest);
                return OriginalLogsUnchanged() && !Directory.GetFiles(logs, "Log_*.txt").Except(old, StringComparer.OrdinalIgnoreCase).Any()
                    && timer.Elapsed < TimeSpan.FromSeconds(18) && !tool.HasExited && !token.IsCancellationRequested && startGate.Pending;
            }
            while (writingAt.HasValue ? timer.Elapsed - writingAt.Value < TimeSpan.FromMinutes(3) : timer.Elapsed < TimeSpan.FromMinutes(15))
            {
                await Task.Delay(300,token).ConfigureAwait(false);
                var paths = Directory.GetFiles(logs, "Log_*.txt").Where(x => !old.Contains(x)).ToArray();
                if (quiet && paths.Length > 0 && !minimized && !tool.HasExited)
                {
                    tool.Refresh();
                    if (window(tool) != 0)
                    {
                        background(tool,true,trace); minimized = true;
                    }
                }
                if (paths.Length > 0) startGate.Withdraw();
                if (attempt is { IsCompleted:true })
                {
                    string state = await attempt.ConfigureAwait(false);
                    attempt = null;
                    if (paths.Length == 0)
                    {
                        trace.Mark("start.result",$"answer={state} committed={startGate.Committed}");
                        if (state == "Ab.WindowMissing") return "WINDOW_MISSING";
                        if (!startGate.Committed && state != "Ab.Started")
                        {
                            startGate.Withdraw(); automatic = false;
                            Report(state is "Ab.FirmwareCheck" or "Ab.SingleOnly" ? state : "Ab.Manual");
                        }
                        else Report("Ab.Started");
                    }
                }
                bool committed = startGate.Committed;
                var elapsed = attempt != null && !committed ? timer.Elapsed - probeAt : timer.Elapsed;
                if (!automatic && paths.Length == 0 && timer.Elapsed.TotalMinutes >= 3) return "NO_DOWNLOAD_LOG";
                if (automatic && paths.Length == 0 && AbStartGate.Timeout(attempt != null,committed,elapsed) is { } reason)
                {
                    if (reason == "PROBE_TIMEOUT" && !startGate.Withdraw() && startGate.Committed) continue;
                    trace.Mark("start.timeout", $"reason={reason} committed={startGate.Committed}");
                    if (reason != "PROBE_TIMEOUT") return reason;
                    attempt = null; automatic = false;
                    Report("Ab.Manual");
                }
                if (paths.Length > 1 || CountProcesses("Downloader") > 1 || logPath != null && paths.FirstOrDefault() != logPath) return "LOG_AMBIGUOUS";
                if (!tool.HasExited && !writingAt.HasValue)
                {
                    try { ValidateConfig(XDocument.Load(Config),Firmware,port); }
                    catch (InvalidDataException e) { trace.Fault(e); Report("Ab.Verify"); return "CONFIG_DRIFT"; }
                }
                if (!attemptClosed && paths.Length == 0 && timer.Elapsed >= TimeSpan.FromSeconds(2))
                {
                    tool.Refresh();
                    if (tool.HasExited) return "UNKNOWN";
                    if (window(tool) != 0 || timer.Elapsed >= TimeSpan.FromSeconds(10))
                    {
                        attemptClosed = true;
                        if (!StillIdle()) return "UNKNOWN";
                        trace.Mark("start.probe");
                        probeAt = timer.Elapsed;
                        attempt = Task.Run(() => startOnce(tool, () => StillIdle() && !token.IsCancellationRequested && startGate.TryCommit(), trace),token);
                    }
                }
                if (paths.Length == 1)
                {
                    attemptClosed = true;
                    if (logPath == null) { logPath = paths[0]; trace.Mark("log.new"); }
                    string text;
                    using (var input = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        if (input.Length > 1048576) return "LOG_LIMIT";
                        using var reader = new StreamReader(input, encoding);
                        text = await reader.ReadToEndAsync(token).ConfigureAwait(false);
                    }
                    if (!text.StartsWith(previous,StringComparison.Ordinal)) return "LOG_CHANGED";
                    previous = text[..(text.LastIndexOf('\n')+1)];
                    var outcome = Outcome(text,port);
                    if (outcome == "WRITING")
                    {
                        writingAt ??= timer.Elapsed;
                        Report("Ab.Writing");
                        if (sample is { IsCompletedSuccessfully:true } && sample.Result is int value && value > reported && value is >= 0 and < 100)
                        {
                            reported = value;
                            percent(value);
                        }
                        if (sample == null || sample.IsCompleted) sample = Task.Run(() => readPercent(tool),token);
                    }
                    if (writingAt.HasValue && outcome is "WAITING" or "SCANNING") return "UNKNOWN";
                    if (outcome == "SCANNING")
                    {
                        if (!sameDevice()) return "UNKNOWN";
                        Report("Ab.Scan");
                        if (quiet && !minimized) { background(tool,true,trace); minimized = true; }
                    }
                    if (outcome == "WAITING")
                    {
                        if (timer.Elapsed >= TimeSpan.FromSeconds(automatic ? 25 : 180)) return "NO_DOWNLOAD_LOG";
                        Report("Ab.Started");
                    }
                    token.ThrowIfCancellationRequested();
                    if (outcome is "DOWNLOADED" or "FAILED")
                    {
                        trace.Mark("download.result", "state=" + outcome);
                        if (outcome == "DOWNLOADED") { Report("Ab.Finished"); percent(100); }
                        if (!tool.HasExited && !tool.CloseMainWindow()) return outcome + "_CLOSE_TOOL";
                        if (!tool.WaitForExit(5000)) return outcome + "_CLOSE_TOOL";
                        trace.Mark("downloader.exit", $"exit={tool.ExitCode}");
                        return outcome;
                    }
                    if (outcome == "UNKNOWN") return outcome;
                }
                if (tool.HasExited) return "UNKNOWN";
            }
            return writingAt.HasValue ? "WRITE_TIMEOUT" : "SCAN_TIMEOUT";
        }
        finally
        {
            startGate.Withdraw();
            Exited = (tool is null || tool.HasExited) && CountProcesses("Downloader") == 0;
            tool?.Dispose();
            ConfigPending = true;
            try
            {
                if (Exited && Hash(pending) == Hash(backup))
                {
                    ValidateConfig(XDocument.Load(Config), Firmware, port);
                    File.Copy(Config, Path.Combine(Run, "Downloader.config.after"), false);
                    File.Replace(pending, Config, null);
                    ConfigPending = false;
                    trace.Mark("config.restored");
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException) { trace.Fault(e); }
            if (ConfigPending) trace.Mark("config.pending", $"toolExited={Exited}");
        }
    }
}
