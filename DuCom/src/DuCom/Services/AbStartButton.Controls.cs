using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace DuCom.Services;

internal static partial class AbStartButton
{
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    private static extern int GetClassName(nint hwnd, [Out] char[] buffer, int limit);
    [DllImport("user32.dll")]
    private static extern bool IsChild(nint parent, nint child);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    private static extern nint SendMessageTimeout(nint hwnd,uint msg,nint w,nint l,uint flags,uint timeout,out nuint result);

    private static bool NativeButton(nint root,nint button,int pid)
    {
        if (button == 0 || !IsChild(root,button) || GetWindowThreadProcessId(button,out var owner)==0 || owner!=pid) return false;
        var name = new char[128];
        int length = GetClassName(button,name,name.Length);
        return length > 0 && name.AsSpan(0,length).Equals("Button",StringComparison.OrdinalIgnoreCase);
    }
    internal static bool FirmwareField(string id,string label) => id is "DownFile" or "DownFile1" or "txtDownFile" ||
        label.Trim().TrimEnd(':','：') is "固件路径" or "下载文件" or "Firmware path" or "Download file";
    internal static bool SameFirmware(string value,string expected) => Path.IsPathFullyQualified(expected) &&
        Path.GetExtension(expected).Equals(".dcf",StringComparison.OrdinalIgnoreCase) && (string.Equals(value,expected,StringComparison.OrdinalIgnoreCase) || AbStation.EquivalentDcf(value,expected));

    private static ValuePattern? FirmwareControl(AutomationElement window,int pid,string expected,AbTrace trace)
    {
        trace.Mark("probe.firmware");
        var edits = window.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit));
        var fields = new List<ValuePattern>();
        foreach (AutomationElement edit in edits)
        {
            var info = edit.Current;
            if (info.ProcessId != pid || info.IsPassword || !edit.TryGetCurrentPattern(ValuePattern.Pattern,out var raw) || raw is not ValuePattern field) continue;
            var value = field.Current.Value;
            if (FirmwareField(info.AutomationId,info.Name) || SameFirmware(value,expected)) fields.Add(field);
            else if (value.EndsWith(".dcf",StringComparison.OrdinalIgnoreCase)) return null;
        }
        trace.Mark("probe.fields",$"edits={edits.Count} firmware={fields.Count}");
        return fields.Count == 1 ? fields[0] : null;
    }
}
