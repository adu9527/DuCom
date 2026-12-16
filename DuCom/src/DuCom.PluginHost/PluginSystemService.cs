using System.Text.Json;
using System.Diagnostics;
using DuCom.Plugin;
using DuCom.PluginHost.Core;
using DuCom.PluginHost.Diagnostics;
using DuCom.PluginHost.Packages;
using DuCom.PluginHost.Registry;
using DuCom.PluginHost.Security;

namespace DuCom.PluginHost;

public sealed record FactoryPackFile(string RelativePath, Func<byte[]> Content)
{
    private Func<Stream>? _openStream;
    private Func<byte[]>? _streamContent;

    /// <summary>Creates a file whose factory returns a fresh readable stream owned by the caller.</summary>
    public static FactoryPackFile FromStream(string relativePath, Func<Stream> openStream)
    {
        ArgumentNullException.ThrowIfNull(openStream);
        Func<byte[]> content = () =>
        {
            using Stream source = openStream();
            using MemoryStream buffer = new();
            source.CopyTo(buffer);
            return buffer.ToArray();
        };
        return new FactoryPackFile(relativePath, content) { _openStream = openStream, _streamContent = content };
    }

    /// <summary>Opens file content; the caller must dispose the returned stream.</summary>
    public Stream OpenRead()
    {
        // Honor legacy record copies that replace Content using a with expression.
        return _openStream is not null && ReferenceEquals(Content, _streamContent)
            ? _openStream()
            : new MemoryStream(Content(), writable: false);
    }
}

public sealed record FactoryPackDefinition
{
    public required string PluginId { get; init; }
    public required string Version { get; init; }
    public required List<FactoryPackFile> Files { get; init; }
}

public sealed record PluginManagerRow
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Version { get; init; }
    public required string Source { get; init; }
    public required PluginRuntimeState State { get; init; }
    public required IReadOnlyList<string> Capabilities { get; init; }
    public required IReadOnlyList<string> Permissions { get; init; }
    public required string FaultReason { get; init; }
    public required bool PendingUpdate { get; init; }
    public required string PendingUpdateVersion { get; init; }
    public required uint WorkerPid { get; init; }
    public required long WorkerPrivateBytes { get; init; }
    public required bool Enabled { get; init; }

    public bool HasFaultReason => !string.IsNullOrWhiteSpace(FaultReason);

    public bool CanRetry => State is PluginRuntimeState.FaultDisabled or PluginRuntimeState.Rejected;

    public string ToggleLabel => State is PluginRuntimeState.Active or PluginRuntimeState.Activating ? "停用 / Disable" : "启用 / Enable";

    public bool IsActive => State is PluginRuntimeState.Active or PluginRuntimeState.Activating;

    public bool IsInactive => !IsActive;

    public bool IsDisabled => !Enabled;

    public bool IsBuiltIn => string.Equals(Source, "BuiltIn", StringComparison.Ordinal);

    /// <summary>
    /// Official factory plugins ship with the product and cannot be removed. A private/external
    /// plugin that was packed into the executable (the BES runtime) is flagged BuiltIn by
    /// materialization but stays uninstallable, like any plugin installed from a dcpack.
    /// </summary>
    public bool CanUninstall => !PluginSystemService.FactoryIds.Contains(Id, StringComparer.Ordinal);

    public string Description => Id switch
    {
        "com.ducom.background-image" => "在 DuCom 主窗口底层显示自定义图片，支持单图和目录轮播。",
        "com.ducom.log-package" => "选择当前串口会话日志，填写问题信息并生成 ZIP 压缩包。",
        "com.ducom.timer" => "秒表计时器：正计时、计次分段对比、记录导出，工具窗口支持置顶。",
        "com.ducom.crc" => "CRC 离线计算：Hex / ASCII 输入、文件校验、21 种常见模型及自定义 1–32 位参数。支持 Hex / Bin 结果复制、参数说明和完整模型对照表。",
        "com.ducom.checksum" => "支持恒玄（需要接入，请查看下方内嵌接入文档）、杰理、蓝讯的固件校验码查询。支持 BIN / BES 压缩 OTA、FW / UFW、PRD / UPD；同时显示默认蓝牙名、芯片、时间和文件类型。",
        "com.ducom.production" => "HEX 耳机产测与产测仓模拟。支持独立双串口、命令序列、行内解析和 JSON 项目配置导入导出。",
        "com.ducom.audio" => "微软在线语音合成：在线按需试听、语速/音调/音量调节、TXT/MD 导入、长文分块进度与 MP3/SRT 输出。需联网；支持系统或自定义代理，无需 Python 和 FFmpeg。",
        _ => "通过 DuCom 插件运行时提供扩展功能。",
    };

    public bool HasIntegrationGuide => Id == "com.ducom.checksum";
}

/// <summary>
/// Top-level plugin runtime facade: registry-backed discovery, factory pack materialization,
/// installation, enable/disable/retry/uninstall, worker lifecycle, and budget governance.
/// The host application owns the environment services; this type never touches UI types.
/// </summary>
public sealed partial class PluginSystemService : IAsyncDisposable
{
    private readonly PluginHostPaths _paths;
    private readonly IPluginHostEnvironment _environment;
    private readonly SandboxLauncher _launcher;
    private readonly PluginRegistryStore _registry;
    private readonly PluginPackageInstaller _installer;
    private readonly BudgetGovernor _budget;
    private readonly HostTempDiskBudget _hostTempDiskBudget;
    private readonly HostTempResourceLedger _hostTempLedger;
    private readonly Dictionary<string, PluginRuntimeController> _controllers = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _startupRejections = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly HashSet<string> _budgetRecoveryPending = new(StringComparer.Ordinal);
    // Never persist this high-trust exception: a new host or changed package asks again.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _nativeHelperApprovals = new(StringComparer.Ordinal);
    private readonly string _hostExecutablePath;
    private readonly Func<string, bool> _isOfficialNamespace;
    private long _lastBudgetWarningLogTimestamp;
    private long _lastBudgetWarningLoggedBytes;
    private bool _initialized;

    /// <summary>Full factory-pack re-verification cadence even when nothing observable changed.</summary>
    private static readonly TimeSpan FactoryVerificationLifetime = TimeSpan.FromDays(7);

    public PluginSystemService(
        PluginHostPaths paths,
        IPluginHostEnvironment environment,
        string hostExecutablePath,
        BudgetGovernorConfig? budgetConfig = null,
        Func<string, bool>? isOfficialNamespace = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        ArgumentException.ThrowIfNullOrEmpty(hostExecutablePath);
        _hostExecutablePath = hostExecutablePath;
        _launcher = new SandboxLauncher(hostExecutablePath);
        _registry = new PluginRegistryStore(paths.RegistryPath);
        _installer = new PluginPackageInstaller(paths.InstalledRoot);
        _budget = new BudgetGovernor(budgetConfig ?? new BudgetGovernorConfig());
        _hostTempDiskBudget = new HostTempDiskBudget(_budget.Configuration.HostTempDiskQuotaBytes);
        _hostTempLedger = new HostTempResourceLedger(paths.TempRoot, _registry.HostRunId, _hostTempDiskBudget);
        _isOfficialNamespace = isOfficialNamespace ?? (id => id.StartsWith("com.ducom.", StringComparison.Ordinal) && FactoryIds.Contains(id));
        _budget.Warning += LogBudgetWarning;
        _budget.HostPressure += LogHostPressure;
        _budget.EmergencyStop += request => _ = HandleBudgetStopAsync(request);
        // Budget stops are protective, not faults: once memory recovers below the warning
        // line, quietly restart the plugins that were stopped so features come back alive
        // without asking the user to babysit the restart button.
        _budget.Sampled += OnBudgetSampled;
        _budget.RestrictionRecovered += sample => ScheduleBudgetRecovery();
        _budget.Recovered += LogBudgetRecovered;
    }

    private const string RetiredAbId = "com.ducom.ab-toolchain";
    public static readonly IReadOnlyList<string> FactoryIds =
    [
        "com.ducom.background-image",
        "com.ducom.log-package",
        "com.ducom.timer",
        "com.ducom.checksum",
        "com.ducom.crc",
        "com.ducom.production",
        "com.ducom.audio",
    ];

    public event Action<string>? ProgramLog;

    public event Action? Changed;

    public event Action<HostFaultNotice>? FaultNotice;

    public PluginRegistryStore Registry => _registry;

    public BudgetGovernor Budget => _budget;

    public PluginHostPaths Paths => _paths;

    public string DiagnosticsRoot => _paths.DiagnosticsRoot;

    /// <summary>Built-in plugin ids the user uninstalled; they are not materialized on startup.</summary>
    public IReadOnlyList<string> RemovedFactoryPlugins => _registry.Current.RemovedFactoryPlugins;

    public bool SafeStartAllPlugins
    {
        get => _registry.Current.SafeStartAllPlugins;
        set
        {
            _registry.Mutate(data => data with { SafeStartAllPlugins = value });
            Changed?.Invoke();
        }
    }

    private void LogBudgetWarning(PluginBudgetSample sample)
    {
        const long minimumGrowthBytes = 32L * 1024 * 1024;
        long now = Stopwatch.GetTimestamp();
        long previousTimestamp = Volatile.Read(ref _lastBudgetWarningLogTimestamp);
        long previousBytes = Volatile.Read(ref _lastBudgetWarningLoggedBytes);
        if (previousTimestamp != 0 &&
            now - previousTimestamp < 30L * Stopwatch.Frequency &&
            sample.TotalPrivateBytes - previousBytes < minimumGrowthBytes)
        {
            return;
        }

        Volatile.Write(ref _lastBudgetWarningLogTimestamp, now);
        Volatile.Write(ref _lastBudgetWarningLoggedBytes, sample.TotalPrivateBytes);
        ProgramLog?.Invoke(FormatBudgetSample("Plugin budget warning", sample));
    }

    private void LogBudgetRecovered(PluginBudgetSample sample)
    {
        Volatile.Write(ref _lastBudgetWarningLogTimestamp, 0);
        Volatile.Write(ref _lastBudgetWarningLoggedBytes, 0);
        ProgramLog?.Invoke(FormatBudgetSample("Plugin budget recovered", sample));
    }

    /// <summary>
    /// The tool is over budget because the host itself is above its core reserve and growing
    /// no slower than the plugins. Stopping a healthy worker would only remove a feature, so
    /// the incident is reported and the host is expected to shed its own caches.
    /// </summary>
    private void LogHostPressure(PluginBudgetSample sample)
    {
        const long minimumGrowthBytes = 32L * 1024 * 1024;
        long now = Stopwatch.GetTimestamp();
        long previousTimestamp = Volatile.Read(ref _lastBudgetWarningLogTimestamp);
        long previousBytes = Volatile.Read(ref _lastBudgetWarningLoggedBytes);
        if (previousTimestamp != 0 &&
            now - previousTimestamp < 30L * Stopwatch.Frequency &&
            sample.TotalPrivateBytes - previousBytes < minimumGrowthBytes)
        {
            return;
        }

        Volatile.Write(ref _lastBudgetWarningLogTimestamp, now);
        Volatile.Write(ref _lastBudgetWarningLoggedBytes, sample.TotalPrivateBytes);
        ProgramLog?.Invoke(FormatBudgetSample("Plugin budget: host pressure, plugins left running", sample));
    }

    private static string FormatBudgetSample(string prefix, PluginBudgetSample sample) =>
        $"{prefix}: total={sample.TotalPrivateBytes:N0} host={sample.HostPrivateBytes:N0} " +
        $"bes={sample.BesPluginBytes:N0} standard={sample.StandardPluginBytes:N0} " +
        $"managed={sample.ManagedHeapBytes:N0} heap={sample.ManagedHeapSizeBytes:N0} fragmented={sample.ManagedFragmentedBytes:N0} " +
        $"threads={sample.ProcessThreadCount} poolThreads={sample.ThreadPoolThreadCount} pendingWork={sample.ThreadPoolPendingWorkItemCount:N0}";

    public async ValueTask DisposeAsync()
    {
        _budget.Sampled -= OnBudgetSampled;
        long phaseStart = System.Diagnostics.Stopwatch.GetTimestamp();
        await CancelAutoRestartsAsync().ConfigureAwait(false);
        PluginHostTrace.Info($"Service dispose phase: cancel-auto-restarts. ElapsedMs={System.Diagnostics.Stopwatch.GetElapsedTime(phaseStart).TotalMilliseconds:0}");
        phaseStart = System.Diagnostics.Stopwatch.GetTimestamp();
        await StopAllAsync().ConfigureAwait(false);
        PluginHostTrace.Info($"Service dispose phase: stop-all. ElapsedMs={System.Diagnostics.Stopwatch.GetElapsedTime(phaseStart).TotalMilliseconds:0}");
        _budget.Dispose();
        _launcher.Dispose();
        _hostTempLedger.Dispose();
    }
}
