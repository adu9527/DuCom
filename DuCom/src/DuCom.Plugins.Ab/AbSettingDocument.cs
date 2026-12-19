using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Xml;

namespace DuCom.Services;

// The SDK consumes the original XML, not a normalized serialization. Keep the
// lexical range of each real value attribute (never matches in comments).
internal sealed class AbSettingDocument
{
    private const int MaxBytes = 1024 * 1024;
    private readonly string _path;
    private Snapshot _loaded;
    private readonly record struct Slot(string Key, int Start, int End, char Quote);
    private sealed record Snapshot(byte[] Bytes, Encoding Encoding, int Bom, string Text,
        ReadOnlyDictionary<string,string> Values, List<Slot> Slots);

    private AbSettingDocument(string path, Snapshot loaded) => (_path, _loaded) = (path, loaded);
    internal IReadOnlyDictionary<string,string> Values => _loaded.Values;

    internal static AbSettingDocument Load(string path)
    {
        if (!LocalPath(path) || !Path.GetExtension(path).Equals(".setting", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileNameWithoutExtension(path).Length == 0)
            throw new InvalidDataException("SETTING_PATH");
        try
        {
            path = Path.GetFullPath(path);
            return new(path, Parse(Read(path)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new InvalidDataException("SETTING_READ", ex);
        }
    }

    private static bool LocalPath(string path) => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path)
        && char.IsAsciiLetter(path[0]) && path[1] == ':' && !path.AsSpan(2).Contains(':');

    private static void CheckPath(string path)
    {
        for (string? entry = path; entry != null; entry = Path.GetDirectoryName(entry))
        {
            try
            {
                if (File.GetAttributes(entry).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException("SETTING_PATH");
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        }
    }

    private static byte[] Read(string path)
    {
        CheckPath(path);
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Read(file);
    }

    private static byte[] Read(FileStream file)
    {
        if (file.Length > MaxBytes) throw new InvalidDataException("SETTING_TOO_LARGE");
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    private static Snapshot Parse(byte[] bytes)
    {
        try
        {
            // A strict decoder and declaration check prevent replacement characters or
            // an incorrect declaration from changing unrelated data on save.
            Encoding encoding = bytes switch
            {
                [0xff,0xfe,..] or [0x3c,0,..] => new UnicodeEncoding(false,true,true),
                [0xfe,0xff,..] or [0,0x3c,..] => new UnicodeEncoding(true,true,true),
                _ => new UTF8Encoding(true,true)
            };
            int bom = bytes.AsSpan().StartsWith(encoding.Preamble) ? encoding.Preamble.Length : 0;
            var text = encoding.GetString(bytes,bom,bytes.Length-bom);
            var starts = new List<int>{0};
            for (int i=0; i<text.Length; i++)
            {
                if (text[i] == '\r' && i+1<text.Length && text[i+1]=='\n') i++;
                if (text[i] is '\n' or '\r') starts.Add(i+1);
            }
            var values = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var slots = new List<Slot>();
            using var xml = XmlReader.Create(new StringReader(text),new XmlReaderSettings
            {
                XmlResolver=null, DtdProcessing=DtdProcessing.Prohibit, MaxCharactersInDocument=MaxBytes,
                IgnoreComments=true, IgnoreWhitespace=true
            });
            bool section=false;
            while (xml.Read())
            {
                if (xml.NodeType==XmlNodeType.XmlDeclaration)
                {
                    if (xml.GetAttribute("encoding") is { } name && !name.Equals(encoding.WebName,StringComparison.OrdinalIgnoreCase) &&
                        !(encoding is UnicodeEncoding && name.Equals("utf-16",StringComparison.OrdinalIgnoreCase))) throw Invalid();
                    continue;
                }
                if (xml.NodeType==XmlNodeType.EndElement) continue;
                if (xml.NodeType!=XmlNodeType.Element || xml.NamespaceURI.Length!=0) throw Invalid();
                if (xml.Depth==0 && xml.Name=="configuration") continue;
                if (xml.Depth==1 && xml.Name=="appSettings" && !section && !xml.HasAttributes) {section=true;continue;}
                if (xml.Depth!=2 || xml.Name!="add" || !section || xml.AttributeCount!=2) throw Invalid();
                string? key = xml.GetAttribute("key");
                if (string.IsNullOrWhiteSpace(key) || key.Trim()!=key || !xml.MoveToAttribute("value")) throw Invalid();
                if (!values.TryAdd(key,xml.Value)) throw new InvalidDataException("SETTING_DUPLICATE");
                var pos = (IXmlLineInfo)xml;
                int offset = starts[pos.LineNumber-1]+pos.LinePosition-1;
                int start = text.IndexOf(xml.QuoteChar,offset)+1;
                int end = text.IndexOf(xml.QuoteChar,start);
                if (start==0 || end<start) throw Invalid();
                slots.Add(new(key,start,end,xml.QuoteChar));
                xml.MoveToElement();
            }
            if (slots.Count==0) throw Invalid();
            return new(bytes,encoding,bom,text,new(values),slots);
        }
        catch (Exception ex) when (ex is XmlException or DecoderFallbackException)
        {
            throw new InvalidDataException("SETTING_INVALID",ex);
        }
    }

    private static InvalidDataException Invalid() => new("SETTING_INVALID");

    private Snapshot Apply(IReadOnlyDictionary<string,string> changes)
    {
        var patch = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key,value) in changes)
        {
            if (!Values.TryGetValue(key,out var old) || value==null || value.Length>MaxBytes || !patch.TryAdd(key,value))
                throw new InvalidDataException("SETTING_VALUE");
            try { XmlConvert.VerifyXmlChars(value); }
            catch (XmlException ex) { throw new InvalidDataException("SETTING_VALUE",ex); }
            if (value==old) patch.Remove(key);
        }
        if (patch.Count==0) throw new InvalidDataException("SETTING_VALUE");
        var output = new StringBuilder();
        int from=0;
        foreach (var slot in _loaded.Slots)
        {
            if (!patch.TryGetValue(slot.Key,out var value)) continue;
            output.Append(_loaded.Text,from,slot.Start-from);
            var escaped=value.Replace("&","&amp;",StringComparison.Ordinal).Replace("<","&lt;",StringComparison.Ordinal)
                .Replace(">","&gt;",StringComparison.Ordinal).Replace("\r","&#xD;",StringComparison.Ordinal)
                .Replace("\n","&#xA;",StringComparison.Ordinal).Replace("\t","&#x9;",StringComparison.Ordinal);
            output.Append(slot.Quote=='"' ? escaped.Replace("\"","&quot;",StringComparison.Ordinal) : escaped.Replace("'","&apos;",StringComparison.Ordinal));
            if (output.Length>MaxBytes) throw new InvalidDataException("SETTING_TOO_LARGE");
            from=slot.End;
        }
        output.Append(_loaded.Text,from,_loaded.Text.Length-from);
        var text=output.ToString();
        var length=_loaded.Bom+_loaded.Encoding.GetByteCount(text);
        if (length>MaxBytes) throw new InvalidDataException("SETTING_TOO_LARGE");
        var bytes=new byte[length];
        _loaded.Bytes.AsSpan(0,_loaded.Bom).CopyTo(bytes);
        _loaded.Encoding.GetBytes(text,bytes.AsSpan(_loaded.Bom));
        var updated=Parse(bytes);
        if (updated.Values.Count!=Values.Count || Values.Any(p=>updated.Values.GetValueOrDefault(p.Key)!=patch.GetValueOrDefault(p.Key,p.Value))) throw Invalid();
        return updated;
    }

    internal string Save(IReadOnlyDictionary<string,string> changes) => Save(changes,Path.Combine(AbProfile.Home,"SettingBackups"));

    private readonly Lock _saveLock = new();
    internal string Save(IReadOnlyDictionary<string,string> changes,string backupRoot)
    {
        lock (_saveLock) return SaveCore(changes,backupRoot);
    }

    private string SaveCore(IReadOnlyDictionary<string,string> changes,string backupRoot)
    {
        if (!LocalPath(backupRoot)) throw new InvalidDataException("SETTING_PATH");
        var next=Apply(changes);
        var id=Guid.NewGuid().ToString("N");
        backupRoot=Path.GetFullPath(backupRoot);
        var folder=Path.Combine(backupRoot,id);
        string backup=Path.Combine(folder,Path.GetFileName(_path));
        string temp=Path.Combine(Path.GetDirectoryName(_path)!,id+".tmp");
        string error="SETTING_BACKUP";
        bool staged=false;
        try
        {
            CheckPath(backupRoot);
            Directory.CreateDirectory(backupRoot);
            var gatePath=Path.Combine(backupRoot,".save.lock");
            CheckPath(gatePath);
            // Serialize participating editors across processes. The source handle
            // also denies in-place writes until the atomic replacement completes.
            error="SETTING_CHANGED";
            using var gate = new FileStream(gatePath,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose);
            CheckPath(_path);
            using var original=File.Open(_path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            if (original.Length!=_loaded.Bytes.Length || !Read(original).AsSpan().SequenceEqual(_loaded.Bytes)) throw new InvalidDataException(error);
            error="SETTING_BACKUP";
            Directory.CreateDirectory(folder);
            CheckPath(folder);
            using (var copy=File.Open(backup,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                copy.Write(_loaded.Bytes);
                copy.Flush(true);
            }
            if (!Read(backup).AsSpan().SequenceEqual(_loaded.Bytes)) throw new InvalidDataException(error);
            error="SETTING_WRITE";
            using (var file=File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                staged=true;
                file.Write(next.Bytes);
                file.Flush(true);
            }
            // Windows ReplaceFile requires exclusive access to the staged file.
            if (!Read(temp).AsSpan().SequenceEqual(next.Bytes)) throw new InvalidDataException(error);
            error="SETTING_CHANGED";
            if (!Read(_path).AsSpan().SequenceEqual(_loaded.Bytes)) throw new InvalidDataException(error);
            error="SETTING_WRITE";
            File.Replace(temp,_path,null);
            staged=false;
            if (!Read(_path).AsSpan().SequenceEqual(next.Bytes)) throw new InvalidDataException(error);
            _loaded=next;
            return backup;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new InvalidDataException(error,ex);
        }
        finally
        {
            if (staged)
            {
                try {File.Delete(temp);}
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
