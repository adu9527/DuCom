using System.Runtime.InteropServices;
using System.Windows;

namespace DuCom.Services;

/// <summary>
/// Selects one of four density tiers from the logical primary work area. WPF's PerMonitorV2
/// manifest continues to scale DIPs for each monitor; this only tunes typography and control
/// dimensions so 1K/2K/4K desktops stay comfortable without stretching or raster scaling.
/// </summary>
public static class DensityService
{
    public static double DpiScale { get; private set; } = 1.0;
    public static int PhysicalWidth { get; private set; }
    public static int PhysicalHeight { get; private set; }
    public static string Mode { get; private set; } = "Standard";
    public static double Factor { get; private set; } = 1.0;

    public static void Apply(ResourceDictionary resources)
    {
        ArgumentNullException.ThrowIfNull(resources);
        Apply(resources, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight, QuerySystemDpiScale());
    }

    internal static void Apply(ResourceDictionary resources, double logicalWidth, double logicalHeight, double dpiScale)
    {
        double safeScale = dpiScale > 0 ? dpiScale : 1.0;
        double safeWidth = logicalWidth > 0 ? logicalWidth : 1920;
        double safeHeight = logicalHeight > 0 ? logicalHeight : 1080;
        DpiScale = safeScale;
        PhysicalWidth = (int)Math.Round(safeWidth * safeScale);
        PhysicalHeight = (int)Math.Round(safeHeight * safeScale);
        Mode = SelectTier(safeWidth, safeHeight);
        Factor = 1.0;

        DensityTokens tokens = Mode switch
        {
            "Compact" => new DensityTokens(11, 12, 13, 12, 18, 11, 10, 28, 28, 28, 30, 44, 200, 6, 8, 10, 4, 6, 10, 14, 20),
            "Comfortable" => new DensityTokens(12, 14, 15, 14, 22, 12, 11, 30, 32, 32, 34, 52, 240, 7, 11, 14, 4, 8, 14, 18, 26),
            "Wide" => new DensityTokens(13, 15, 16, 15, 24, 13, 12, 32, 34, 34, 36, 56, 260, 8, 12, 16, 4, 10, 16, 20, 28),
            _ => new DensityTokens(12, 13, 14, 13, 20, 12, 11, 28, 30, 30, 32, 48, 224, 6, 10, 12, 4, 8, 12, 16, 24),
        };

        resources["Fs.Xs"] = (double)tokens.FsXs;
        resources["Fs.Small"] = (double)tokens.FsSmall;
        resources["Fs.Body"] = (double)tokens.FsBody;
        resources["Fs.Log"] = (double)tokens.FsLog;
        resources["Fs.Title"] = (double)tokens.FsTitle;
        resources["Fs.Caption"] = (double)tokens.FsCaption;
        resources["Fs.Micro"] = (double)tokens.FsMicro;
        resources["Density.Factor"] = Factor;
        resources["Size.ControlCompact"] = (double)tokens.ControlCompact;
        resources["Size.ToolbarControl"] = (double)tokens.ToolbarControl;
        resources["Size.IconButton"] = (double)tokens.IconButton;
        resources["Size.ControlDefault"] = (double)tokens.FormControl;
        resources["Size.FormControl"] = (double)tokens.FormControl;
        resources["Size.SendEditor"] = (double)tokens.SendEditor;
        resources["Size.ConnectionColumn"] = new GridLength(tokens.ConnectionColumn);
        resources["Radius.Small"] = new CornerRadius(tokens.RadiusSmall);
        resources["Radius.Medium"] = new CornerRadius(tokens.RadiusMedium);
        resources["Radius.Large"] = new CornerRadius(tokens.RadiusLarge);
        resources["Space.1"] = new Thickness(tokens.Space1);
        resources["Space.2"] = new Thickness(tokens.Space2);
        resources["Space.3"] = new Thickness(tokens.Space3);
        resources["Space.4"] = new Thickness(tokens.Space4);
        resources["Space.6"] = new Thickness(tokens.Space6);
    }

    internal static string SelectTier(double logicalWidth, double logicalHeight)
    {
        if (logicalWidth < 1600 || logicalHeight < 860)
        {
            return "Compact";
        }

        if (logicalWidth < 2200)
        {
            return "Standard";
        }

        return logicalWidth < 3200 ? "Comfortable" : "Wide";
    }

    private static double QuerySystemDpiScale()
    {
        try
        {
            uint dpi = GetDpiForSystem();
            return dpi >= 96 ? dpi / 96.0 : 1.0;
        }
        catch
        {
            return 1.0;
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    private readonly record struct DensityTokens(
        int FsXs,
        int FsSmall,
        int FsBody,
        int FsLog,
        int FsTitle,
        int FsCaption,
        int FsMicro,
        int ControlCompact,
        int ToolbarControl,
        int IconButton,
        int FormControl,
        int SendEditor,
        int ConnectionColumn,
        int RadiusSmall,
        int RadiusMedium,
        int RadiusLarge,
        int Space1,
        int Space2,
        int Space3,
        int Space4,
        int Space6);
}
