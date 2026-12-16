using System.Diagnostics;
using System.Windows.Automation;
using System.Runtime.InteropServices;

namespace DuCom.Services;

// No focus changes, synthetic keystrokes, screen coordinates or repeated invocation.
internal static partial class AbStartButton
{
    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint after, string? className, string title);
    internal static nint Window(Process process)
    {
        if (process.HasExited) return 0;
        nint found = 0, after = 0;
        for (int i = 0; i < 64; i++)
        {
            after = FindWindowEx(0,after,null,"Downloader v3.6.1");
            if (after == 0) return found;
            if (GetWindowThreadProcessId(after,out var pid) == 0 || pid != process.Id) continue;
            if (found != 0) return 0;
            found = after;
        }
        return 0;
    }
    internal static void Background(Process process, bool minimize, AbTrace trace)
    {
        try
        {
            process.Refresh();
            var handle = Window(process);
            if (handle == 0) return;
            if (GetWindowThreadProcessId(handle, out var pid) == 0 || pid != process.Id) return;
            bool changed = IsIconic(handle) != minimize && ShowWindowAsync(handle, minimize ? 7 : 4);
            trace.Mark("window.mode", $"minimize={minimize} requested={changed}");
        }
        catch (Exception e) when (e is not OutOfMemoryException) { trace.Fault(e); }
    }
    internal static int? Normalize(double value, double min, double max)
    {
        if (!double.IsFinite(value) || !double.IsFinite(min) || !double.IsFinite(max) || max <= min || value < min || value > max) return null;
        return (int)Math.Floor((value-min)*100/(max-min));
    }
    internal static int? ReadPercent(Process tool)
    {
        try
        {
            var handle = Window(tool);
            if (handle == 0) return null;
            var window = AutomationElement.FromHandle(handle);
            if (window.Current.ProcessId != tool.Id) return null;
            var bars = window.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ProgressBar));
            if (bars.Count != 1 || bars[0].Current.ProcessId != tool.Id || !bars[0].TryGetCurrentPattern(RangeValuePattern.Pattern,out var raw) || raw is not RangeValuePattern range) return null;
            var info = range.Current;
            return Normalize(info.Value,info.Minimum,info.Maximum);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }
    internal static string ActionName(string? caption) => (caption ?? "").Trim().Replace("&","",StringComparison.Ordinal).TrimEnd('▼','▾',' ').Trim();
    internal static bool IsStart(string? caption) => ActionName(caption) is "开始" or "Start" or "开始(S)" or "开始下载" or "Start Download";
    internal static bool IsStop(string? caption) => ActionName(caption) is "停止" or "Stop" or "停止(S)" or "停止下载" or "Stop Download";

    internal static bool SingleTarget(IEnumerable<(string Name, bool? Checked)> choices,string port)
    {
        int matched = 0;
        foreach (var (name,state) in choices)
        {
            var label = name.Trim();
            if (!label.StartsWith("COM",StringComparison.OrdinalIgnoreCase) || label.Length < 4 || !char.IsAsciiDigit(label[3]))
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(label,@"\bCOM\s*\d",System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)) return false;
                continue;
            }
            var end = 4;
            while (end < label.Length && char.IsAsciiDigit(label[end])) end++;
            if (end < label.Length && (char.IsLetterOrDigit(label[end]) || label[end..].Contains("COM",StringComparison.OrdinalIgnoreCase))) return false;
            if (state == null) return false;
            if (state == false) continue;
            if (!string.Equals(label[..end],port,StringComparison.OrdinalIgnoreCase)) return false;
            matched++;
        }
        return matched == 1;
    }
    private static bool VerifySelection(AutomationElement window,int pid,string port)
    {
        var boxes = window.FindAll(TreeScope.Descendants,new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.CheckBox),
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem)));
        var choices = new List<(string,bool?)>();
        foreach (AutomationElement box in boxes)
        {
            if (box.Current.ProcessId != pid) return false;
            bool? selected = null;
            if (box.TryGetCurrentPattern(TogglePattern.Pattern,out var raw) && raw is TogglePattern toggle)
                selected = toggle.Current.ToggleState switch { ToggleState.On => true, ToggleState.Off => false, _ => null };
            choices.Add((box.Current.Name,selected));
        }
        return SingleTarget(choices,port);
    }
    internal static string TryOnce(Process tool, Func<bool> stillIdle, AbTrace trace, string port, string firmware, Func<bool>? mayUpdate = null, Func<string>? native = null)
    {
        bool sent = false;
        try
        {
            tool.Refresh();
            var handle = Window(tool);
            if (handle == 0) { trace.Mark("start.window_unavailable"); return "Ab.WindowMissing"; }
            trace.Mark("probe.window",$"minimized={IsIconic(handle)}");
            if (IsIconic(handle))
            {
                if (!ShowWindowAsync(handle,4)) return "Ab.Manual";
                for (int i=0; i<12 && IsIconic(handle); i++) Thread.Sleep(40);
                if (Window(tool)!=handle || IsIconic(handle)) return "Ab.Manual";
                trace.Mark("probe.visible");
            }
            var window = AutomationElement.FromHandle(handle);
            if (window.Current.ProcessId != tool.Id || !window.Current.IsEnabled) return "Ab.Manual";
            trace.Mark("probe.buttons");
            var buttons = window.FindAll(TreeScope.Descendants,new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.SplitButton),
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.MenuItem)));
            trace.Mark("start.controls", $"count={buttons.Count} split={buttons.Cast<AutomationElement>().Count(b=>b.Current.ControlType==ControlType.SplitButton)}");
            AutomationElement? start = null;
            foreach (AutomationElement candidate in buttons)
            {
                if (candidate.Current.ProcessId != tool.Id) return "Ab.Manual";
                if (IsStop(candidate.Current.Name) && candidate.Current.IsEnabled) return "Ab.Started";
                if (!IsStart(candidate.Current.Name)) continue;
                if (start != null) { trace.Mark("start.ambiguous"); return "Ab.Manual"; }
                start = candidate;
            }
            if (start == null) { trace.Mark("start.not_found"); return "Ab.Manual"; }
            if (native != null && start.Current.IsEnabled && VerifySelection(window,tool.Id,port))
            {
                var auto = window.FindAll(TreeScope.Descendants,new OrCondition(new PropertyCondition(AutomationElement.NameProperty,"自动"),new PropertyCondition(AutomationElement.NameProperty,"Auto")));
                if (auto.Count == 1 && auto[0].Current.ProcessId == tool.Id && auto[0].TryGetCurrentPattern(TogglePattern.Pattern,out var toggle) &&
                    toggle is TogglePattern mode && mode.Current.ToggleState == ToggleState.On && Window(tool)==handle && start.Current.IsEnabled && IsStart(start.Current.Name))
                {
                    trace.Mark("probe.native");
                    sent = true;
                    return native();
                }
            }
            start.TryGetCurrentPattern(InvokePattern.Pattern,out var pattern);
            var invoke = pattern as InvokePattern;
            nint button = start.Current.NativeWindowHandle;
            if ((invoke == null && !NativeButton(handle,button,tool.Id)) || (start.Current.IsOffscreen && !IsIconic(handle)) || !start.Current.IsEnabled)
            { trace.Mark("start.not_invokable"); return "Ab.Manual"; }
            trace.Mark("probe.selection");
            if (!VerifySelection(window,tool.Id,port)) { trace.Mark("start.port_unverified"); return "Ab.SingleOnly"; }
            var field = FirmwareControl(window,tool.Id,firmware,trace);
            if (field == null) return "Ab.FirmwareCheck";
            if (!SameFirmware(field.Current.Value,firmware))
            {
                if (mayUpdate == null || field.Current.IsReadOnly || Window(tool)!=handle || !start.Current.IsEnabled || !IsStart(start.Current.Name) || !mayUpdate()) return "Ab.FirmwareCheck";
                trace.Mark("firmware.set");
                field.SetValue(firmware);
            }
            if (!SameFirmware(field.Current.Value,firmware)) return "Ab.FirmwareCheck";
            foreach (AutomationElement control in buttons)
                if (IsStop(control.Current.Name) && control.Current.IsEnabled) return "Ab.Started";
            if (!VerifySelection(window,tool.Id,port) || !window.Current.IsEnabled || !IsStart(start.Current.Name) || !start.Current.IsEnabled ||
                start.Current.ProcessId != tool.Id || Window(tool) != handle || !SameFirmware(field.Current.Value,firmware) ||
                (invoke == null && !NativeButton(handle,button,tool.Id)) || !stillIdle()) return "Ab.Verify";
            sent = true;
            if (invoke != null) invoke.Invoke();
            else if (SendMessageTimeout(button,0x00F5,0,0,0x22,1000,out _) == 0) return "Ab.Verify";
            trace.Mark("start.invoke",invoke != null ? "api=uia" : "api=button");
            return "Ab.Started";
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            trace.Fault(e);
            return sent ? "Ab.Verify" : "Ab.Manual";
        }
    }
}
