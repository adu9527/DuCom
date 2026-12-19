using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DuCom.Services;

// Only called on the isolated build copy. Match complete SDK command sequences,
// not prefixes: a second command on an otherwise valid line must never survive.
internal static class AbBuildScripts
{
    internal const string PreMarker = ".ducom-pre-ok";
    internal const string PreStarted = ".ducom-pre-started";
    private const string Maker = "riscv32-elf-xmaker -b ";
    private const string Check = " || goto err";
    private const string Download = Maker + "download.xm" + Check;
    private const string Copy = "riscv32-elf-objcopy -O binary %proj_name%.rv32 %proj_name%.bin";
    private const string Dump = """if exist "C:\Program Files (x86)\RV32-Toolchain\RV32-V3\bin\riscv32-elf-objdump.exe" (riscv32-elf-objdump -h -d -t %proj_name%.rv32 > %proj_name%.lst || goto err)""";
    private static readonly string[] End = ["exit /b 0", ":err", "if \"%1\"==\"\" pause", "exit /b 1"];

    internal static void Prepare(string bin)
    {
        var before = Path.Combine(bin, "prebuild.bat");
        var after = Path.Combine(bin, "postbuild.bat");
        var pre = Read(before);
        var post = Read(after);
        // The HONOR pair additionally runs a code generator and a PowerShell report.
        // Only this reviewed pair may contain those operations, never a generic SDK.
        if (Digest(pre) != "EF49783266A8BCF10884393DD3BA19E2ADC7EB682DF0BA985E12C5A5AB6EEE1E" ||
            Digest(post) != "EAC249539AE6543FE69F90CB66C31B4F848DC15768A1F231F532D3B950DDE3F0")
        {
            ValidatePre(new Queue<string>(pre));
            ValidatePost(new Queue<string>(post));
        }
        foreach (var name in new[]{PreMarker,PreStarted})
        {
            var marker = Path.Combine(bin, name);
            if (File.Exists(marker)) File.Delete(marker);
        }
        Write(before, pre.Select(line => line switch
        {
            "cd /d %~dp0" => $"cd /d \"%~dp0\"{Check}\r\n>{PreStarted} echo started{Check}",
            "set \"exePath=../../../../modules/bluetooth/app/honor/honor_config/analyze_honor_json.exe\"" =>
                "for %%i in (\"..\\..\\..\\..\\modules\\bluetooth\\app\\honor\\honor_config\\analyze_honor_json.exe\") do set \"exePath=%%~fi\"",
            "if errorlevel 1 goto err" => "if not \"%errorlevel%\"==\"0\" goto err",
            "exit /b 0" => $">{PreMarker} echo ok{Check}\r\nexit /b 0",
            _ => line
        }));
        var build = post.Where(line => line != Download && !IsUpload(line));
        Write(after, post[^1] == Download ? build.Concat(End) : build);
    }

    private static string Digest(string[] lines) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(string.Join('\n', lines))));

    private static string[] Read(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length is 0 or > 65536 || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw Invalid();
        // Commands are ASCII. Read GBK/UTF-8 comments byte-for-byte and discard them;
        // never pass ignored text, control bytes, or line continuations to cmd.exe.
        var text = File.ReadAllText(path, Encoding.Latin1);
        var commands = new List<string>();
        foreach (var raw in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = string.Join(' ', raw.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries));
            if (line.Length == 0 || line.StartsWith("rem ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("::", StringComparison.Ordinal) || line is "@echo on" or "@echo off") continue;
            if (line.Any(c => c is < ' ' or > '~')) throw Invalid();
            commands.Add(line);
        }
        return commands.ToArray();
    }

    private static void Write(string path, IEnumerable<string> commands)
    {
        // Quote SDK paths (including older unquoted redirections) and fail closed
        // if a directory change fails before any relative write or cleanup.
        var lines = commands.Select(line => line switch
        {
            "cd /d %~dp0" => "cd /d \"%~dp0\"" + Check,
            @"cd ..\..\" or @"cd Output\bin\" or Copy => line + Check,
            _ when line.StartsWith("echo 1 > %cd%", StringComparison.Ordinal) => "echo 1 > \"" + line[9..] + "\"",
            _ => line
        });
        File.WriteAllText(path, "@echo off\r\n" + string.Join("\r\n", lines) + "\r\n", Encoding.ASCII);
    }

    private static void ValidatePre(Queue<string> lines)
    {
        Require(lines, "cd /d %~dp0");
        if (!Take(lines, Maker + "res.xm" + Check)) Require(lines, Maker + "res.bat" + Check);
        Take(lines, Maker + "res2.xm" + Check);
        Take(lines, Maker + "res_user.bat" + Check);
        Require(lines, Maker + "xcfg.xm" + Check);
        if (Take(lines, "if exist \"res_user\" ("))
        {
            Require(lines, "rd /s /q \"res_user\"" + Check);
            Require(lines, ")");
        }
        if (!lines.SequenceEqual(End)) throw Invalid();
    }

    private static void ValidatePost(Queue<string> lines)
    {
        Require(lines, "cd /d %~dp0");
        Require(lines, "set proj_name=app");
        Require(lines, @"cd ..\..\");
        Require(lines, "for %%a in (\"%cd%\") do (");
        foreach (var name in new[] { "ram", "app", "download", "res", "xcfg" })
        {
            var path = @"%cd%\Output\obj\projects\%%~nxa\" + (name == "ram" ? "" : @"Output\bin\") + name + ".o";
            if (!Take(lines, "echo 1 > " + path) && !Take(lines, "echo 1 > \"" + path + "\"") && name != "download") throw Invalid();
        }
        Require(lines, ")");
        Require(lines, @"cd Output\bin\");
        bool legacy = Take(lines, Copy);
        if (!legacy) Require(lines, Copy + Check);
        Require(lines, Maker + "appxm.o" + Check);
        if (lines.TryPeek(out var line) && IsUpload(line)) lines.Dequeue();
        Take(lines, Dump);
        Require(lines, Download);
        if (legacy ? lines.Count != 0 : !lines.SequenceEqual(End)) throw Invalid();
    }

    private static bool IsUpload(string line) => Regex.IsMatch(line,
        @"\Aif exist C:\\upload\\upload\.bat \(call C:\\upload\\upload\.bat -D [A-Za-z0-9_-]{1,32} (?:%proj_name%|dongle)\.dcf\)\z",
        RegexOptions.CultureInvariant);

    private static bool Take(Queue<string> lines, string expected)
    {
        if (!lines.TryPeek(out var line) || line != expected) return false;
        lines.Dequeue();
        return true;
    }

    private static void Require(Queue<string> lines, string expected)
    {
        if (!Take(lines, expected)) throw Invalid();
    }

    private static InvalidDataException Invalid() => new("HOOK_CHANGED");
}
