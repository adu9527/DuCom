using System.Diagnostics;
using System.IO;
using System.Xml.Linq;

namespace DuCom.Services;

internal sealed partial class AbStation
{
    private const string Maker = @"C:\Program Files (x86)\RV32-Toolchain\RV32-V3\bin\riscv32-elf-xmaker.exe";
    private const string MakerHash = "E0B1BA1A0E36D233AA58DD60B967445B42DCD19D5FBA05289B5BC38EA826C58C";
    internal static ProcessStartInfo DownloadCommand(string folder)
    {
        var info = new ProcessStartInfo(Maker) { WorkingDirectory=folder, UseShellExecute=false, CreateNoWindow=true };
        info.ArgumentList.Add("-b"); info.ArgumentList.Add("download.xm");
        return info;
    }
    private static readonly string[] NativeKeys = ["AutoStart","StartDownMode"];
    internal static bool NativeMode(XDocument config) => NativeKeys.All(key=>
        config.Root?.Element("appSettings")?.Elements("add").SingleOrDefault(e=>(string?)e.Attribute("key")==key)?.Attribute("value")?.Value == "True");

    internal bool NativeAvailable => _tools.AutoStart && File.Exists(Maker) && NativeMode(XDocument.Load(Config));
    internal string TriggerNative(Func<bool> commit,AbTrace trace)
    {
        var folder = Path.GetDirectoryName(Firmware)!;
        var script = Path.Combine(folder,"download.xm");
        AbProfile.Local(Maker,"riscv32-elf-xmaker.exe");
        Verify(Maker,MakerHash);
        if (!File.Exists(script))
        {
            using var fresh = new FileStream(script,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            fresh.Write("download"u8);
        }
        AbProfile.Local(script,"download.xm");
        Verify(script,"68FF63FB82E0E5DFEC2A8496BF9AFEF608AD639ED552E740268EB537FA52067F");
        if (_digest == null || !NativeMode(XDocument.Load(Config)) || Hash(Firmware)!=_digest || CountProcesses("Downloader")!=1 || !commit()) return "Ab.Verify";
        trace.Mark("native.send");
        using var child = Process.Start(DownloadCommand(folder));
        if (child == null || !child.WaitForExit(4000)) return "Ab.Verify";
        trace.Mark("native.exit",$"exit={child.ExitCode}");
        return child.ExitCode == 0 ? "Ab.Started" : "Ab.Verify";
    }
}
