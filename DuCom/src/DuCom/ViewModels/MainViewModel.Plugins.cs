using System.Windows;
using CommunityToolkit.Mvvm.Input;
using DuCom.PluginHost;
using DuCom.PluginHost.Core;
using DuCom.Services.Plugins;

namespace DuCom.ViewModels;

public partial class MainViewModel
{
    public PluginManagerViewModel PluginManager { get; }

    public Services.Plugins.PluginSystemHost? PluginSystem { get; private set; }

    public event Action? PluginMenuChanged;

    public bool IsLogPackagePluginActive => PluginSystem?.Service.BuildManagerRows().Any(row =>
        row.Id == "com.ducom.log-package" && row.State == PluginRuntimeState.Active) == true;

    internal bool IsHostMemoryPressureActive { get; private set; }

    internal void AttachPluginSystem(Services.Plugins.PluginSystemHost pluginSystem)
    {
        ArgumentNullException.ThrowIfNull(pluginSystem);
        PluginSystem = pluginSystem;
        pluginSystem.MemoryPressureChanged += OnMemoryPressureChanged;
        pluginSystem.MemoryPressureMaintenanceRequested += OnMemoryPressureMaintenanceRequested;
        OnPropertyChanged(nameof(PluginSystem));
        PluginManager.AttachPluginSystem(pluginSystem);
        pluginSystem.Ui.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(IsLogPackagePluginActive));
            PluginMenuChanged?.Invoke();
        };
        pluginSystem.Service.Changed += () => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            OnPropertyChanged(nameof(IsLogPackagePluginActive));
        });
        PluginMenuChanged?.Invoke();
    }

    private void OnMemoryPressureChanged(bool active, long totalPrivateBytes) =>
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            IsHostMemoryPressureActive = active;
            foreach (SessionViewModel session in Workspace.Sessions.Concat(Workspace.RightSessions).Distinct())
            {
                session.SetMemoryPressure(active);
            }
            Program.DiagnosticLog?.Warning(
                $"Memory pressure display limits {(active ? "enabled" : "disabled")}. TotalPrivateMiB={totalPrivateBytes / 1024d / 1024d:0.0}; EnterMiB=800; ExitMiB=550");
            if (active)
            {
                _ = Task.Run(CompactReleasedDisplayMemory);
            }
        });

    private static void CompactReleasedDisplayMemory()
    {
        // Display-history eviction has already released the memory. A blocking, compacting
        // large-object-heap collection here adds a peak of its own: moving the heap asks the
        // runtime for fresh segments before the old ones go back, and the budget governor
        // samples that peak one second later. That is how healthy plugins used to get stopped
        // for a host spike. Release pages in the background and leave defragmentation out;
        // fragmentation is not the incident being handled.
        try
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: false);
            Program.DiagnosticLog?.Information(
                "Memory pressure background collection requested after display-history eviction.");
        }
        catch (Exception exception)
        {
            Program.DiagnosticLog?.Warning("Memory pressure background collection failed.", exception);
        }
    }

    private void OnMemoryPressureMaintenanceRequested(PluginBudgetSample sample) =>
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            foreach (SessionViewModel session in Workspace.Sessions.Concat(Workspace.RightSessions).Distinct())
            {
                session.SetMemoryPressure(active: true);
            }
            Program.DiagnosticLog?.Warning(
                $"Memory pressure maintenance requested. TotalPrivateMiB={sample.TotalPrivateBytes / 1024d / 1024d:0.0}; TargetExitMiB=550");
            _ = Task.Run(CompactReleasedDisplayMemory);
        });

    public IReadOnlyList<Services.Plugins.PluginMenuEntry> BuildPluginMenuEntries() =>
        PluginSystem?.Ui.BuildMenuEntries() ?? [];

    public async void InvokePluginMenu(Services.Plugins.PluginMenuEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        PluginSystemHost? system = PluginSystem;
        if (system is null)
        {
            return;
        }

        if (entry.PageId is { Length: > 0 })
        {
            // Let the plugin refresh page state (e.g. prefill the reproduction time) before the window opens.
            if (entry.CommandId is { Length: > 0 })
            {
                try
                {
                    await InvokePluginCommandAsync(entry.PluginId, entry.CommandId, values: new Dictionary<string, string>());
                }
                catch (Exception exception)
                {
                    Program.DiagnosticLog?.Warning($"Plugin menu command '{entry.CommandId}' failed: {exception.Message}");
                }
            }

            system.Ui.OpenToolPage(entry.PluginId, entry.PageId, (commandId, values) => InvokePluginCommandAsync(entry.PluginId, commandId, values));
            return;
        }

        _ = InvokePluginCommandAsync(entry.PluginId, entry.CommandId, values: new Dictionary<string, string>());
    }

    private async Task<bool> InvokePluginCommandAsync(string pluginId, string commandId, IReadOnlyDictionary<string, string> values)
    {
        PluginRuntimeController? controller = PluginSystem?.Service.GetOrCreateController(pluginId);
        if (controller is null || !controller.IsActive)
        {
            StatusMessage = GetResourceString("Plugins.NotActive");
            return false;
        }

        return string.Equals(commandId, "stop", StringComparison.Ordinal)
            ? await controller.NotifyPriorityCommandAsync(commandId, values)
            : await controller.InvokeCommandAsync(commandId, values);
    }

    internal Task<bool> InvokePluginCommandForManagerAsync(string pluginId, string commandId, IReadOnlyDictionary<string, string> values) =>
        InvokePluginCommandAsync(pluginId, commandId, values);

    [RelayCommand]
    private async Task ShowLogPackageAsync()
    {
        PluginSystemHost? system = PluginSystem;
        PluginPublishedActivation? activation = system?.Ui.Activations.FirstOrDefault(candidate => candidate.PluginId == "com.ducom.log-package");
        if (system is null || activation is null)
        {
            StatusMessage = GetResourceString("Plugins.NotActive");
            return;
        }

        string pageId = activation.ToolPages.Count > 0 ? activation.ToolPages[0].ContributionId : "packager";
        // Prefill the reproduction time with "now" (legacy behavior) right before the window opens.
        try
        {
            await InvokePluginCommandAsync(activation.PluginId, "open", values: new Dictionary<string, string>());
        }
        catch (Exception exception)
        {
            Program.DiagnosticLog?.Warning($"Log package open command failed: {exception.Message}");
        }

        system.Ui.OpenToolPage(activation.PluginId, pageId, (commandId, values) => InvokePluginCommandAsync(activation.PluginId, commandId, values));
    }

    [RelayCommand]
    private void ShowPluginManager() => OpenSettingsCategory(4);
}
