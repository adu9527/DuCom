using System.Globalization;

namespace DuCom.Core.Parsing;

internal static class DisplayTimestamp
{
    public static string Format(DateTimeOffset timestamp, string format) =>
        $"[{timestamp.ToLocalTime().ToString(format, CultureInfo.InvariantCulture)}] ";
}
