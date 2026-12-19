using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace DuCom.Services;

internal sealed record AbSettingOption(string Label, string Value);

internal sealed record AbSettingField(string Key, string Group, string Label, string Hint, string Kind,
    IReadOnlyList<AbSettingOption> Options, long? Min, long? Max, int? MaxBytes)
{
    internal string? DependsOn { get; init; }
    internal bool DependsOnValue { get; init; } = true;
    internal string? GroupDependsOn { get; init; }

    internal bool Accepts(string value)
    {
        if (value == null || value.Any(char.IsControl)) return false;
        switch (Kind)
        {
            case "bool": return value is "True" or "False";
            case "choice": return Options.Any(o => o.Value == value);
            case "number":
                return long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)
                    && n >= Min && n <= Max && value == n.ToString(CultureInfo.InvariantCulture);
            case "text":
                if (string.IsNullOrWhiteSpace(value) || value.Length > MaxBytes) return false;
                try { return Encoding.UTF8.GetByteCount(XmlConvert.VerifyXmlChars(value)) <= MaxBytes; }
                catch (XmlException) { return false; }
            default: return false;
        }
    }
}

// xcfg.xm is an XMaker script. Read declarations only; never expand symbols or run commands.
internal static class AbSettingSchema
{
    private const int MaxLength = 1024 * 1024;
    private static readonly Regex Keep = new(@"^config\s*\(\s*(KEEP|KEEPEND)\s*\)\s*;?\s*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Header = new(@"^config\s*\(\s*(\w+)\s*,\s*""([^""]*)""\s*,\s*""([^""]*)""\s*,\s*([a-zA-Z_]\w*)\s*,\s*",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Section = new(@"^config\s*\(\s*SUB\s*,\s*""([^""]*)""\s*,\s*""[^""]*""\s*(?:,\s*(\w+)\s*)?\)\s*;?\s*$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Relation = new(@"^config\s*\(\s*RELATE\s*(?:,\s*(\w+)\s*,\s*([01])\s*)?\)\s*;?\s*$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Parts = new(@"\G[\s,]*(?:""(?<text>[^""]*)""|\(\s*""(?<label>[^""]+)""\s*,\s*(?<value>-?[0-9]+)\s*\)|(?<atom>-?\w+))",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    internal static IReadOnlyDictionary<string, AbSettingField> Load(string path)
    {
        var fields = new Dictionary<string, AbSettingField>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return fields;
        AbProfile.Local(path, "xcfg.xm");
        using var input = File.OpenRead(path);
        if (input.Length > MaxLength) throw new InvalidDataException("XCFG_SIZE");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        string source;
        try { source = new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException)
        {
            var gbk = CodePagesEncodingProvider.Instance.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;
            try { source = gbk.GetString(bytes); }
            catch (DecoderFallbackException ex) { throw new InvalidDataException("XCFG_ENCODING", ex); }
        }

        void Add(AbSettingField field)
        {
            if (!fields.TryAdd(field.Key, field)) fields[field.Key] = field with { Kind = "readonly", Options = [] };
        }

        string group = "";
        string? groupParent = null, parent = null;
        bool required = true, keep = false, inComment = false;
        using var reader = new StringReader(source.TrimStart('\uFEFF'));
        while (reader.ReadLine() is { } raw)
        {
            var line = raw.Trim();
            if (line.StartsWith("/*", StringComparison.Ordinal)) inComment = true;
            if (inComment) { inComment = !line.Contains("*/", StringComparison.Ordinal); continue; }
            if (!line.StartsWith("config", StringComparison.Ordinal)) continue;
            if (line.Length > 32768 || fields.Count > 4096) throw new InvalidDataException("XCFG_SIZE");
            if (Keep.Match(line) is { Success: true } marker) { keep = marker.Groups[1].Value == "KEEP"; continue; }
            if (Section.Match(line) is { Success: true } section)
            {
                group = section.Groups[1].Value;
                groupParent = section.Groups[2].Success ? section.Groups[2].Value : null;
                parent = null;
                required = true;
                continue;
            }
            if (Relation.Match(line) is { Success: true } relation)
            {
                parent = relation.Groups[1].Success ? relation.Groups[1].Value : null;
                required = relation.Groups[2].Value != "0";
                continue;
            }
            var m = Header.Match(line);
            if (!m.Success) continue;
            var type = m.Groups[1].Value;
            var field = new AbSettingField(m.Groups[4].Value, group, m.Groups[2].Value, m.Groups[3].Value,
                "readonly", [], null, null, null) { DependsOn = parent, DependsOnValue = required, GroupDependsOn = groupParent };
            // Composite keys carry independent settings which cannot safely be edited as one scalar.
            if (type is "MAC" or "LED")
            {
                (string Suffix, string Label)[] parts = type == "LED"
                    ? [("REDPAT", "红灯模式"), ("BLUEPAT", "蓝灯模式"), ("UNIT", "时间单位"), ("CYCLE", "周期")]
                    : [("MODE", "模式"), ("START", "起始地址"), ("STEP", "步长"), ("END", "结束地址")];
                foreach (var part in parts) Add(field with { Key = field.Key + "_" + part.Suffix, Label = field.Label + " · " + part.Label });
            }
            if (!keep && !field.Key.EndsWith("_KEY", StringComparison.OrdinalIgnoreCase) &&
                !field.Key.Contains("SECRET", StringComparison.OrdinalIgnoreCase) &&
                type is ("CHECK" or "LIST" or "LISTVAL" or "BYTE" or "S8" or "SHORT" or "BIT" or "TEXT"))
                field = Describe(field, type, line[m.Length..]);
            Add(field);
        }
        return fields;
    }

    private static AbSettingField Describe(AbSettingField field, string type, string tail)
    {
        // The SDK occasionally omits a comma or repeats one. Parse whole tokens and
        // require exact counts, including each (label, value) pair and optional switch.
        var tokens = new List<Match>();
        int end = 0;
        foreach (Match match in Parts.Matches(tail))
        {
            if (tokens.Count == 1024 || (end > 0 && tail[end] != ',' && !char.IsWhiteSpace(tail[end]))) return field;
            tokens.Add(match);
            end = match.Index + match.Length;
        }
        var suffix = tail[end..].Trim();
        if (suffix is not (")" or ");") && !(type == "LISTVAL" && suffix == ";")) return field;
        if (tokens.Count == 0) return field;
        var dependency = tokens[^1].Groups["atom"].Value;
        if (dependency.Length > 0 && (char.IsAsciiLetter(dependency[0]) || dependency[0] == '_'))
        {
            if (field.DependsOn != null) return field;
            field = field with { DependsOn = dependency };
            tokens.RemoveAt(tokens.Count - 1);
        }

        string Atom(int i) => tokens[i].Groups["atom"].Value;
        bool Number(int i, out int n) => int.TryParse(Atom(i), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n);
        int count = tokens.Count;
        if (type == "CHECK" && count == 1 && Atom(0) is "0" or "1")
            return field with { Kind = "bool", Options = [new("开启", "True"), new("关闭", "False")] };
        if (type == "TEXT" && count == 2 && Number(0, out var length) && length is > 0 and <= 4096 && tokens[1].Groups["text"].Success)
            return field with { Kind = "text", MaxBytes = length };
        if (type is "BYTE" or "S8" or "SHORT" or "BIT")
        {
            int start = type == "BIT" ? 1 : 0;
            if (count != start + 3 || !Number(start, out int min) || !Number(start + 1, out int max) ||
                !Number(start + 2, out int initial) || initial < min || initial > max) return field;
            bool valid = type switch
            {
                "BIT" => Number(0, out var width) && width is >= 1 and <= 32 && min >= 0 && max < (1L << width),
                "BYTE" => min >= 0 && max <= byte.MaxValue,
                "S8" => min >= sbyte.MinValue && max <= sbyte.MaxValue,
                _ => min >= 0 && max <= ushort.MaxValue
            };
            return valid ? field with { Kind = "number", Min = min, Max = max } : field;
        }
        var options = new List<AbSettingOption>();
        if (type == "LIST" && count >= 3 && Number(0, out var size) && size == count - 2 &&
            Number(count - 1, out int index) && index >= 0 && index < size)
        {
            for (int i = 1; i <= size; i++)
            {
                var text = tokens[i].Groups["text"].Value;
                if (text.Length == 0) return field;
                options.Add(new(text, text));
            }
        }
        else if (type == "LISTVAL" && count >= 4)
        {
            int start = Atom(0) == "BIT" ? 4 : 3;
            if (!Number(start - 1, out int n) || n <= 0 || count != n + start || !Number(start - 2, out _)) return field;
            long limit = Atom(0) switch
            {
                "BIT" when Number(1, out int bits) && bits is >= 1 and <= 32 => (1L << bits) - 1,
                "BYTE" => byte.MaxValue,
                "SHORT" => ushort.MaxValue,
                _ => -1
            };
            for (int i = start; i < count; i++)
            {
                var token = tokens[i];
                if (!long.TryParse(token.Groups["value"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long value) || value > limit) return field;
                options.Add(new(token.Groups["label"].Value, value.ToString(CultureInfo.InvariantCulture)));
            }
        }
        if (options.Count == 0 || options.DistinctBy(x => x.Value).Count() != options.Count || options.DistinctBy(x => x.Label).Count() != options.Count)
            return field;
        return field with { Kind = "choice", Options = options.AsReadOnly() };
    }
}
