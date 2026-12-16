using System.Text.Json;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace DuCom.Services;

internal sealed partial class AbStation
{
    // Keep each run isolated. Only a verified subset of the last successful build
    // crosses into a new workspace. Never import linker output or generated scripts.
    internal sealed record ObjectIndex(string Context, Dictionary<string,string> Units, Dictionary<string,string> Objects);
    private string ProjectDir => Path.GetDirectoryName(Path.Combine(Run,ProjectSuffix))!;
    private string ObjectDir => Path.Combine(ProjectDir,"Output","obj");
    private string IndexPath => Path.Combine(Run,"objects.json");
    private string? _indexDigest;
    private ObjectIndex? _snapshot;

    internal static IEnumerable<string> SafeFiles(string folder, CancellationToken token)
    {
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("LINK_NOT_ALLOWED");
        foreach (var entry in Directory.EnumerateFileSystemEntries(folder).Order(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("LINK_NOT_ALLOWED");
            if ((attributes & FileAttributes.Directory) == 0) yield return entry;
            else foreach (var file in SafeFiles(entry,token)) yield return file;
        }
    }
    internal static ObjectIndex Snapshot(string app, AbBuildGate gate, CancellationToken token)
    {
        using var context = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var units = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in SafeFiles(app,token))
        {
            gate.Wait(token);
            string rel = Path.GetRelativePath(app,path);
            var digest = Hash(path);
            bool unit = Path.GetExtension(path).ToLowerInvariant() is ".c" or ".cpp" or ".cc" or ".s" or ".asm";
            context.AppendData(Encoding.UTF8.GetBytes(rel + "\0"));
            if (unit) units.Add(rel,digest);
            else context.AppendData(Convert.FromHexString(digest));
        }
        return new(Convert.ToHexString(context.GetHashAndReset()),units,new());
    }
    internal static HashSet<string> Reusable(ObjectIndex old, ObjectIndex next)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (old.Context != next.Context || old.Units.Count != next.Units.Count || old.Units.Keys.Any(k=>!next.Units.ContainsKey(k))) return result;
        var changed = next.Units.Where(p=>old.Units[p.Key]!=p.Value).Select(p=>p.Key).ToArray();
        if (changed.Length == 0 || changed.Any(p=>!p.EndsWith(".c",StringComparison.OrdinalIgnoreCase))) return result;
        var ambiguous = old.Objects.Keys.GroupBy(Path.GetFileNameWithoutExtension,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var group in next.Units.GroupBy(p=>Path.GetFileNameWithoutExtension(p.Key),StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count()!=1 || ambiguous.Contains(group.Key)) continue;
            var unit = group.Single();
            if (old.Units[unit.Key]==unit.Value && unit.Key.EndsWith(".c",StringComparison.OrdinalIgnoreCase)) result.Add(group.Key);
        }
        return result;
    }
    private void SeedObjects(AbStation? prior, AbBuildGate gate, AbTrace trace, CancellationToken token)
    {
        var app = Path.Combine(Run,"app");
        _snapshot = Snapshot(app,gate,token);
        if (prior?._indexDigest == null || prior._ideDigest!=_ideDigest || prior._projectHash!=_projectHash || prior._choice.Path!=_choice.Path || prior._choice.Target!=_choice.Target || prior._tools!=_tools) return;
        ObjectIndex? old;
        try
        {
            AbProfile.Local(prior.IndexPath,"objects.json");
            if (new FileInfo(prior.IndexPath).Length>8388608) return;
            var data = File.ReadAllBytes(prior.IndexPath);
            if (Convert.ToHexString(SHA256.HashData(data))!=prior._indexDigest) return;
            old = JsonSerializer.Deserialize<ObjectIndex>(data);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { trace.Mark("objects.miss"); return; }
        if (old is null || !Directory.Exists(prior.ObjectDir)) return;
        var reuse = Reusable(old,_snapshot);
        if (reuse.Count==0) return;
        // A C file can itself be included by another unit. In that case rebuild cleanly.
        foreach (var path in SafeFiles(app,token))
        {
            gate.Wait(token);
            if (Path.GetExtension(path).ToLowerInvariant() is not (".c" or ".h" or ".hpp" or ".cpp" or ".inc" or ".s" or ".cc")) continue;
            if (File.ReadLines(path,Encoding.Latin1).Any(line=>line.Contains("include",StringComparison.Ordinal) && line.Contains(".c",StringComparison.OrdinalIgnoreCase))) return;
        }
        int count=CopyVerifiedObjects(prior.ObjectDir,ObjectDir,old,reuse,gate,token);
        trace.Mark("objects.seed",$"count={count} total={old.Objects.Count}");
    }
    internal static int CopyVerifiedObjects(string previous,string destination,ObjectIndex old,HashSet<string> reuse,AbBuildGate gate,CancellationToken token)
    {
        int count=0;
        foreach (var file in SafeFiles(previous,token))
        {
            gate.Wait(token);
            var rel = Path.GetRelativePath(previous,file);
            if (!file.EndsWith(".o",StringComparison.OrdinalIgnoreCase) || !reuse.Contains(Path.GetFileNameWithoutExtension(file)) || !old.Objects.TryGetValue(rel,out var digest) || Hash(file)!=digest) continue;
            var dest = Path.Combine(destination,rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file,dest,false);
            Verify(dest,digest);
            count++;
        }
        return count;
    }
    private void SaveObjects(AbTrace trace,CancellationToken token)
    {
        if (_snapshot == null || !Directory.Exists(ObjectDir)) return;
        foreach (var file in SafeFiles(ObjectDir,token))
            if (file.EndsWith(".o",StringComparison.OrdinalIgnoreCase) && new FileInfo(file).Length>0)
                _snapshot.Objects.Add(Path.GetRelativePath(ObjectDir,file),Hash(file));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(_snapshot);
        if (bytes.Length>8388608) return;
        using var output = new FileStream(IndexPath,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        output.Write(bytes);
        _indexDigest = Convert.ToHexString(SHA256.HashData(bytes));
        trace.Mark("objects.saved",$"count={_snapshot.Objects.Count}");
    }
}
