using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace DuCom.Services;

// Store only the selected filename, never a path supplied by another project.
internal sealed class AbSettingSelection(string project, string? preferences = null)
{
    internal string Bin { get; } = Path.Combine(Path.GetDirectoryName(project)!, "Output", "bin");
    private string Preference => Path.Combine(preferences ?? Path.Combine(AbProfile.Home,"DownloadSettings"),
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(project).ToUpperInvariant())))+".txt");

    internal static string[] Files(string bin)
    {
        var folder=Path.Combine(bin,"Settings");
        if (!Directory.Exists(folder)) return [];
        if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException("LINK_NOT_ALLOWED");
        var files=Directory.EnumerateFiles(folder,"*.setting",SearchOption.TopDirectoryOnly)
            .Where(f=>Path.GetExtension(f).Equals(".setting",StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(f)))
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var file in files) AbProfile.Local(file,Path.GetFileName(file));
        return files;
    }

    internal static string? Resolve(string[] files,string? remembered)
    {
        var name=remembered ?? "earphone.setting";
        return files.SingleOrDefault(f=>Path.GetFileName(f).Equals(name,StringComparison.OrdinalIgnoreCase))
            ?? (remembered==null && files.Length==1 ? files[0] : null);
    }

    internal string? Selected(string[] files)
    {
        var path=Preference;
        if (!File.Exists(path)) return Resolve(files,null);
        AbProfile.Local(path,Path.GetFileName(path));
        if (new FileInfo(path).Length>1024) return null;
        return Resolve(files,File.ReadAllText(path));
    }

    internal bool MissingConfiguration(bool rememberedOnly=false)
    {
        try
        {
            if (rememberedOnly && !File.Exists(Preference)) return false;
            var folder=Path.Combine(Bin,"Settings");
            if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) return false;
            var files=Files(Bin);
            // Multiple valid profiles with no initial choice require selection, not removal.
            return files.Length==0 || (File.Exists(Preference) && Selected(files)==null);
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException)
        {
            return Directory.Exists(Path.GetPathRoot(Bin));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
    }
    internal void Forget()
    {
        var path=Preference;
        if (!File.Exists(path)) return;
        AbProfile.Local(path,Path.GetFileName(path));
        File.Delete(path);
    }

    internal void Select(string file)
    {
        if (!Files(Bin).Contains(file,StringComparer.OrdinalIgnoreCase)) throw new InvalidDataException("SETTING_MISSING");
        var path=Preference;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp=path+"."+Guid.NewGuid().ToString("N");
        try { File.WriteAllText(tmp,Path.GetFileName(file)); File.Move(tmp,path,true); }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    internal string RequireName()
    {
        var files=Files(Bin);
        var selected=Selected(files) ?? throw new InvalidDataException("SETTING_MISSING");
        return Path.GetFileName(selected);
    }

    internal static string RequireStaged(string firmware,string name)
    {
        var file=Resolve(Files(Path.GetDirectoryName(firmware)!),name) ?? throw new InvalidDataException("SETTING_MISSING");
        _=AbSettingDocument.Load(file);
        return Path.GetFileNameWithoutExtension(file);
    }
}
