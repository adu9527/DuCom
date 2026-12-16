using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace DuCom.Services;

internal sealed class AbTrace(Action<string>? info = null, Action<string>? warning = null)
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    internal string Id { get; } = Guid.NewGuid().ToString("N")[..12];
    internal string Stage { get; private set; } = "init";
    internal void Mark(string stage, string fields = "")
    {
        Stage = stage;
        info?.Invoke(FormattableString.Invariant($"[AB] task={Id} ms={_clock.ElapsedMilliseconds} event={stage} {fields}"));
    }
    internal static string Reason(Exception ex) => ex is InvalidDataException or InvalidOperationException && Regex.IsMatch(ex.Message, @"\A[A-Z][A-Za-z0-9_.-]{1,70}\z", RegexOptions.CultureInvariant) ? ex.Message : ex.GetType().Name;
    internal void Fault(Exception ex) => warning?.Invoke(string.Create(CultureInfo.InvariantCulture, $"[AB] task={Id} ms={_clock.ElapsedMilliseconds} event=fault stage={Stage} code={Reason(ex)} hr={ex.HResult:X8}"));
}
