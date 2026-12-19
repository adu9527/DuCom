using System.IO;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using System.Diagnostics;

namespace DuCom.Services;

internal sealed record AbChoice(string Path, string Target)
{
    public string? Remark { get; init; }
    internal string Name => string.IsNullOrWhiteSpace(Remark) ? System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(Path))?.ToUpperInvariant() ?? "" : Remark.Trim();
    internal string Label => Name + " / " + Target;
}
internal sealed record AbProfile(string Ide, string Downloader, bool AutoStart, bool Restore, bool Remember, AbChoice[] Recent)
{
    public bool Reopen { get; init; } = true;
    // Older profiles already support flashing. This setting never starts a task.
    public bool FlashEnabled { get; init; } = true;
    internal bool AllowsMode(string? mode) => mode is "build" or "rebuild" || (FlashEnabled && mode is ("flash" or "rebuild-flash" or "only" or "firmware"));
    [System.Text.Json.Serialization.JsonPropertyName("MinimizeAfterScan")]
    public bool Quiet { get; init; }
    internal static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DuCom", "AB");
    private static string Settings => Path.Combine(Home, "tools.json");
    internal static AbProfile Load()
    {
        try
        {
            if (File.Exists(Settings) && new FileInfo(Settings).Length < 65536 && JsonSerializer.Deserialize<AbProfile>(File.ReadAllBytes(Settings)) is { Ide: not null, Downloader: not null, Recent: { Length: <= 8 } } p && p.Recent.All(x => x is { Path: not null, Target: not null })) return p;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { Trace.TraceWarning("[AB] settings.invalid " + e.GetType().Name); }
        return new("", "", true, true, true, []);
    }
    internal AbProfile WithProject(AbChoice choice) => this with { Reopen = true, Recent = [choice, .. Recent.Where(x => !x.Path.Equals(choice.Path, StringComparison.OrdinalIgnoreCase)).Take(7)] };
    internal AbProfile WithoutProjects(IEnumerable<AbChoice> removed)
    {
        var paths=removed.Select(c=>c.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return this with
        {
            Recent=Recent.Where(c=>!paths.Contains(c.Path)).ToArray(),
            // Never silently restore the next entry when the last-opened project disappears.
            Reopen=Reopen && Recent.Length>0 && !paths.Contains(Recent[0].Path)
        };
    }
    internal static bool IsMissingProject(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\",StringComparison.Ordinal)) return false;
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.Directory);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // A disconnected drive is not evidence of a deleted project.
            return Directory.Exists(Path.GetPathRoot(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }
    internal void Save()
    {
        Directory.CreateDirectory(Home);
        var temp = Settings + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(Remember ? this : this with { Recent = [] }));
        File.Move(temp, Settings, true);
    }
    internal static void Local(string path, string file)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || !Path.GetFileName(path).Equals(file, StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) throw new InvalidDataException("CHECK_" + file);
        for (FileSystemInfo? entry = new FileInfo(path); entry != null; entry = entry is FileInfo f ? f.Directory : ((DirectoryInfo)entry).Parent)
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("LINK_NOT_ALLOWED");
    }
    internal void CheckTools()
    {
        if (Ide.Length == 0 && Downloader.Length == 0) throw new InvalidDataException("TOOLS_MISSING");
        if (Ide.Length != 0) Local(Ide, "codeblocks.exe");
        if (Downloader.Length != 0) Local(Downloader, "Downloader.exe");
    }
    internal void CheckDownloader()
    {
        Local(Downloader, "Downloader.exe");
        Local(Path.Combine(Path.GetDirectoryName(Downloader)!, "Downloader.config"), "Downloader.config");
    }
    internal static string ToolVersion(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return FormattableString.Invariant($"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return "unknown"; }
    }
    internal static string[] Targets(string path)
    {
        Local(path, "app.cbp");
        if (new FileInfo(path).Length > 262144) throw new InvalidDataException("CBP_SIZE");
        using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 262144 });
        return ParseTargets(XDocument.Load(reader));
    }
    internal static string[] ParseTargets(XDocument xml)
    {
        var project = xml.Element("CodeBlocks_project_file")?.Elements("Project").SingleOrDefault() ?? throw new InvalidDataException("CBP_STRUCTURE");
        var targets = project.Elements("Build").Single().Elements("Target").ToArray();
        if (targets.Length is 0 or > 64) throw new InvalidDataException("TARGET_COUNT");
        var names = new List<string>();
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in targets)
        {
            var name = (string?)t.Attribute("title") ?? "";
            if (name.Length is 0 or > 80 || name.Trim() != name || !name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.') || !unique.Add(name)) throw new InvalidDataException("TARGET_INVALID");
            string? Option(XElement x, string key) => x.Elements("Option").Attributes(key).SingleOrDefault()?.Value;
            var compiler=(Option(t,"compiler") ?? Option(project,"compiler"))?.ToLowerInvariant();
            if (compiler is not ("riscv32" or "riscv32-v1" or "riscv32-v2" or "riscv32-v3") ||
                !string.Equals(Option(t,"output")?.Replace('\\','/'), "Output/bin/app.rv32", StringComparison.OrdinalIgnoreCase)) continue;
            names.Add(name);
        }
        return names.Count > 0 ? names.ToArray() : throw new InvalidDataException("UNSUPPORTED_LAYOUT");
    }
}
