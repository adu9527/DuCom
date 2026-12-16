using DuCom.Automation;

namespace DuCom.ViewModels;

internal static class BottomSendViewCommand
{
    internal const string Id = "view.bottom-send";
    internal const string Usage = "view bottom-send get|on|off (global)";

    public static CommandSpec Create(Func<bool> read, Action<bool> write) =>
        ViewCommands.Boolean(Id, Usage, read, write);
}
