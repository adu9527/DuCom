using DuCom.Services;

namespace DuCom.ViewModels;

internal enum ProvisionalPortOutcome
{
    /// <summary>No remembered port was pending; the live snapshot is used as-is.</summary>
    None,
    /// <summary>The live snapshot contains every remembered port.</summary>
    Confirmed,
    /// <summary>Remembered ports are missing but the confirmation window is still open.</summary>
    Kept,
    /// <summary>Remembered ports are still missing once the window closed; treat them as removed.</summary>
    Expired,
}

/// <summary>
/// Decides whether remembered ports survive a live snapshot that does not contain them.
/// A cold or resume-time enumeration can beat the device's own enumeration, so a remembered
/// port missing from one pass is a timing artifact, not a removal.
/// </summary>
internal static class ProvisionalPortPolicy
{
    public static (ProvisionalPortOutcome Outcome, PortDiscoverySnapshot Snapshot, string[] Missing) Evaluate(
        PortDiscoverySnapshot live,
        IReadOnlyList<string> provisionalNames,
        IReadOnlyDictionary<string, DiscoveredPort> provisionalDetails,
        TimeSpan age,
        TimeSpan window)
    {
        if (provisionalNames.Count == 0)
        {
            return (ProvisionalPortOutcome.None, live, []);
        }

        string[] missing = [.. provisionalNames.Where(name => !live.Details.ContainsKey(name))];
        if (missing.Length == 0)
        {
            return (ProvisionalPortOutcome.Confirmed, live, []);
        }

        if (age >= window)
        {
            return (ProvisionalPortOutcome.Expired, live, missing);
        }

        Dictionary<string, DiscoveredPort> details = new(live.Details, StringComparer.OrdinalIgnoreCase);
        foreach (string name in missing)
        {
            if (provisionalDetails.TryGetValue(name, out DiscoveredPort? detail))
            {
                details[name] = detail;
            }
        }

        PortDiscoverySnapshot merged = new([.. details.Keys.Order(StringComparer.OrdinalIgnoreCase)], details);
        return (ProvisionalPortOutcome.Kept, merged, missing);
    }
}
