using DuCom.Automation;

namespace DuCom.ViewModels;

public partial class MainViewModel
{
    private void AddPortCommandSpecs(List<CommandSpec> specs, List<AsyncCommand> asyncCommands)
    {
        specs.Add(new CommandSpec("port.hide", "port hide COMn", request =>
        {
            if (request.Arguments is not [string text] ||
                !SerialSnapshotCommands.TryParsePort(text, out string port, out _))
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (!IsKnownControlPort(port)) return Reply.Error(request, "PORT_NOT_FOUND");
            _hiddenPorts.Add(port);
            MarkSettingsDirty();
            RebuildPortItems(SelectedPort);
            SaveSettingsNow();
            return Reply.Ok(request, new { port, hidden = true });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("port.show", "port show COMn", request =>
        {
            if (request.Arguments is not [string text] ||
                !SerialSnapshotCommands.TryParsePort(text, out string port, out _))
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (!IsKnownControlPort(port) && !_hiddenPorts.Contains(port))
                return Reply.Error(request, "PORT_NOT_FOUND");
            bool changed = _hiddenPorts.Remove(port);
            if (changed)
            {
                MarkSettingsDirty();
                RebuildPortItems(SelectedPort);
                SaveSettingsNow();
            }
            return Reply.Ok(request, new { port, hidden = false });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("port.visibility", "port visibility <visible|all>", request =>
        {
            if (request.Arguments is not [string mode] || mode is not ("visible" or "all"))
                return Reply.Error(request, "INVALID_ARGUMENT");
            bool showHidden = mode == "all";
            if (ShowHiddenPorts != showHidden)
            {
                ShowHiddenPorts = showHidden;
                RebuildPortItems(SelectedPort);
                SaveSettingsNow();
            }
            return Reply.Ok(request, new { mode, showHiddenPorts = ShowHiddenPorts });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("port.restore-hidden", "port restore-hidden", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            _hiddenPorts.Clear();
            ShowHiddenPorts = false;
            MarkSettingsDirty();
            RebuildPortItems(SelectedPort);
            SaveSettingsNow();
            return Reply.Ok(request, new { restored = true, hiddenPorts = 0 });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("port.sort", "port sort <name-asc|name-desc|connected-first>", request =>
        {
            if (request.Arguments is not [string mode]) return Reply.Error(request, "INVALID_ARGUMENT");
            PortSortMode? parsed = mode switch
            {
                "name-asc" => PortSortMode.NameAscending,
                "name-desc" => PortSortMode.NameDescending,
                "connected-first" => PortSortMode.ConnectedFirst,
                _ => null,
            };
            if (parsed is null) return Reply.Error(request, "INVALID_ARGUMENT");
            PortSortMode = parsed.Value;
            RebuildPortItems(SelectedPort);
            SaveSettingsNow();
            return Reply.Ok(request, new { sort = mode });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("port.filter", "port filter <serial|virtual> <on|off>", request =>
        {
            if (request.Arguments is not [string kind, string state] || kind is not ("serial" or "virtual") ||
                state is not ("on" or "off"))
                return Reply.Error(request, "INVALID_ARGUMENT");
            bool enabled = state == "on";
            if (kind == "serial") ShowSerialPorts = enabled;
            else ShowVirtualPorts = enabled;
            RebuildPortItems(SelectedPort);
            SaveSettingsNow();
            return Reply.Ok(request, new
            {
                showSerialPorts = ShowSerialPorts,
                showVirtualPorts = ShowVirtualPorts,
            });
        }, CommandAccess.Write));

        asyncCommands.Add(new AsyncCommand("port.refresh", "port refresh", CommandAccess.Write, async (request, token) =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            await _portRefreshCoordinator.RequestRefreshAsync().WaitAsync(token);
            return Reply.Ok(request, new
            {
                refreshed = true,
                portCount = _livePortNames.Length,
                visibleCount = AvailablePorts.Count(port => !port.IsHidden),
            });
        }));
    }

    private bool IsKnownControlPort(string canonicalPort) =>
        _discoveredPortNames.Contains(canonicalPort, StringComparer.OrdinalIgnoreCase) ||
        _livePortNames.Contains(canonicalPort, StringComparer.OrdinalIgnoreCase) ||
        AvailablePorts.Any(port => string.Equals(port.PortName, canonicalPort, StringComparison.OrdinalIgnoreCase));
}
