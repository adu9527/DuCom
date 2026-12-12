using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using DuCom.Core.Diagnostics;
using Microsoft.Win32;

namespace DuCom.Services;

/// <summary>Passive WPF event observer. Never executes a command or changes a routed event.</summary>
internal sealed class UiDiagnosticTrace : IAsyncDisposable
{
    private static readonly Lazy<bool> Hooks = new(RegisterHooks);
    private static UiDiagnosticTrace? _current;
    private readonly ConditionalWeakTable<DependencyObject, Identity> _identities = new();
    private readonly Channel<Entry> _queue;
    private readonly DiagnosticFileLog _log;
    private readonly Task _writer;
    private long _sequence;
    private long _identitySequence;
    private long _dropped;
    private long _observerErrors;
    private long _writeFailures;
    private ActionContext? _lastAction;

    internal UiDiagnosticTrace(DiagnosticFileLog log, int capacity = 2048)
    {
        _log = log;
        _queue = Channel.CreateBounded<Entry>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false,
        });
        _writer = Task.Run(WriteAsync);
    }

    internal void Start()
    {
        _ = Hooks.Value;
        Volatile.Write(ref _current, this);
    }

    internal static string LastActionContext => Volatile.Read(ref _current) is { } trace
        ? trace.DescribeLastAction()
        : "LastUiAction=unavailable";

    private string DescribeLastAction() => Volatile.Read(ref _lastAction) is { } action
        ? string.Create(CultureInfo.InvariantCulture, $"{action.Message}; LastUiAgeMs={Stopwatch.GetElapsedTime(action.Timestamp).TotalMilliseconds:F1}")
        : "LastUiAction=none";

    private static bool RegisterHooks()
    {
        RoutedEventHandler action = ObserveAction;
        EventManager.RegisterClassHandler(typeof(ButtonBase), ButtonBase.ClickEvent, action, handledEventsToo: true);
        EventManager.RegisterClassHandler(typeof(MenuItem), MenuItem.ClickEvent, action, handledEventsToo: true);
        EventManager.RegisterClassHandler(typeof(MenuItem), MenuItem.SubmenuOpenedEvent, new RoutedEventHandler((sender, args) =>
        {
            if (sender is MenuItem menu && ReferenceEquals(menu, args.OriginalSource))
                Observe(trace => trace.RecordAction(menu, "SubmenuOpened"));
        }), handledEventsToo: true);
        EventManager.RegisterClassHandler(typeof(Hyperlink), Hyperlink.ClickEvent, action, handledEventsToo: true);
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, args) =>
            {
                if (sender is Window window && ReferenceEquals(sender, args.OriginalSource))
                    Observe(trace => trace.AttachWindow(window));
            }), handledEventsToo: true);
        return true;
    }

    private static void ObserveAction(object sender, RoutedEventArgs args)
    {
        // Nested buttons/menu items and bubbling must not duplicate a single invocation.
        if (sender is not DependencyObject control || !ReferenceEquals(sender, args.OriginalSource)) return;
        Observe(trace => trace.RecordAction(control));
    }

    internal static void ObservePress(ButtonBase control) => Observe(trace => trace.RecordAction(control, "Pressed"));

    private void RecordAction(DependencyObject control, string kind = "Invoked")
    {
        long id = Interlocked.Increment(ref _sequence);
        string window = Describe(FindWindow(control));
        string source = Describe(control);
        string command = CommandName(control);
        string locator = Locator(control);
        Volatile.Write(ref _lastAction, new ActionContext(Stopwatch.GetTimestamp(),
            $"LastUiAction={id}; LastUiControl={source}; LastUiWindow={window}; LastUiCommand={command}; LastUiLocator={locator}"));
        Enqueue($"UI action. ActionId={id}; Event={kind}; Window={window}; Control={source}; Command={command}; Locator={locator}");
    }

    private void AttachWindow(Window window)
    {
        Identity identity = Identify(window);
        if (identity.Attached) return;
        identity.Attached = true;
        window.IsVisibleChanged += OnVisibilityChanged;
        window.Activated += OnWindowActivated;
        window.StateChanged += OnWindowStateChanged;
        window.Closed += OnWindowClosed;
        RecordWindow(window, window.IsVisible ? "Shown" : "Loaded");
    }

    private static void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is Window window)
            Observe(trace => trace.RecordWindow(window, args.NewValue is true ? "Shown" : "Hidden"));
    }

    private static void OnWindowActivated(object? sender, EventArgs args)
    {
        if (sender is Window window) Observe(trace => trace.RecordWindow(window, "Activated"));
    }

    private static void OnWindowStateChanged(object? sender, EventArgs args)
    {
        if (sender is Window window) Observe(trace => trace.RecordWindow(window, "StateChanged"));
    }

    private static void OnWindowClosed(object? sender, EventArgs args)
    {
        if (sender is not Window window) return;
        window.IsVisibleChanged -= OnVisibilityChanged;
        window.Activated -= OnWindowActivated;
        window.StateChanged -= OnWindowStateChanged;
        window.Closed -= OnWindowClosed;
        Observe(trace => trace.RecordWindow(window, "Closed"));
    }

    private void RecordWindow(Window window, string state) => Enqueue(
        $"UI window. EventId={Interlocked.Increment(ref _sequence)}; Event={state}; Window={Describe(window)}; Owner={Describe(window.Owner)}; State={window.WindowState}; {DescribeLastAction()}");

    internal static T TraceNativeDialog<T>(string dialogKind, string caller, Func<T> show, Func<T, string> describeResult)
    {
        UiDiagnosticTrace? trace = Volatile.Read(ref _current);
        if (trace is null) return show();
        long id = Interlocked.Increment(ref trace._sequence);
        long started = Stopwatch.GetTimestamp();
        Observe(current => current.Enqueue($"UI dialog. DialogId={id}; Event=Opening; Dialog={dialogKind}; Caller={caller}; {LastActionContext}"));
        try
        {
            T result = show();
            Observe(current => current.Enqueue(string.Create(CultureInfo.InvariantCulture,
                $"UI dialog. DialogId={id}; Event=Closed; Dialog={dialogKind}; Result={describeResult(result)}; ElapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}")));
            return result;
        }
        catch (Exception exception)
        {
            Observe(current => current.Enqueue($"UI dialog. DialogId={id}; Event=Failed; Dialog={dialogKind}; ExceptionType={exception.GetType().Name}; HResult={exception.HResult}"));
            throw;
        }
    }

    private Identity Identify(DependencyObject control) => _identities.GetValue(control,
        _ => new Identity(Interlocked.Increment(ref _identitySequence)));

    private string Describe(DependencyObject? control)
    {
        if (control is null) return "none";
        string name = SafeIdentifier(AutomationProperties.GetAutomationId(control));
        if (name.Length == 0)
            name = SafeIdentifier(control is FrameworkElement element ? element.Name : (control as FrameworkContentElement)?.Name);
        return $"{control.GetType().Name}#{Identify(control).Id}{(name.Length == 0 ? "" : ":" + name)}";
    }

    private static string CommandName(DependencyObject control)
    {
        DependencyProperty? property = control switch
        {
            ButtonBase => ButtonBase.CommandProperty,
            MenuItem => MenuItem.CommandProperty,
            Hyperlink => Hyperlink.CommandProperty,
            _ => null,
        };
        if (property is null) return "-";
        string path = SafeIdentifier(BindingOperations.GetBinding(control, property)?.Path?.Path);
        if (path.Length != 0) return path;
        return control.GetValue(property) switch
        {
            RoutedCommand command => SafeIdentifier(command.Name),
            ICommand command => command.GetType().Name,
            _ => "-",
        };
    }

    private static Window? FindWindow(DependencyObject control)
    {
        if (Window.GetWindow(control) is { } window) return window;
        // Context-menu items live in a detached popup. Resolve it through its placement target.
        ItemsControl? owner = control is MenuItem ? ItemsControl.ItemsControlFromItemContainer(control) : null;
        while (owner is MenuItem menu) owner = ItemsControl.ItemsControlFromItemContainer(menu);
        if (owner is ContextMenu { PlacementTarget: { } target } && Window.GetWindow(target) is { } ownerWindow)
            return ownerWindow;
        return null;
    }

    private static string Locator(DependencyObject control)
    {
        // A structural fallback identifies unnamed controls without logging captions, data bindings' values,
        // command arguments, tooltips, window titles, or text typed into controls.
        List<string> path = [];
        for (DependencyObject? item = control; item is not null && path.Count < 6;)
        {
            string name = SafeIdentifier(item is FrameworkElement element ? element.Name : null);
            if (name.Length > 0) { path.Add(name); break; }
            if (item is MenuItem menu && ItemsControl.ItemsControlFromItemContainer(menu) is { } owner)
            {
                path.Add($"MenuItem[{owner.ItemContainerGenerator.IndexFromContainer(menu)}]");
                item = owner is ContextMenu context ? context.PlacementTarget : owner;
                continue;
            }
            DependencyObject? parent = item is Visual ? VisualTreeHelper.GetParent(item) : null;
            int index = -1;
            if (parent is not null)
                for (int i = 0, count = VisualTreeHelper.GetChildrenCount(parent); i < count; i++)
                    if (ReferenceEquals(VisualTreeHelper.GetChild(parent, i), item)) { index = i; break; }
            path.Add($"{item.GetType().Name}[{index}]");
            item = parent;
        }
        path.Reverse();
        return string.Join('/', path);
    }

    private static string SafeIdentifier(string? value) => value is { Length: > 0 and <= 96 } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '.' or '-') ? value : string.Empty;

    private static void Observe(Action<UiDiagnosticTrace> observe)
    {
        UiDiagnosticTrace? trace = Volatile.Read(ref _current);
        if (trace is null) return;
        try { observe(trace); }
        catch (Exception) { Interlocked.Increment(ref trace._observerErrors); }
    }

    private void Enqueue(string message)
    {
        if (!_queue.Writer.TryWrite(new(DateTimeOffset.Now, Environment.CurrentManagedThreadId, message)))
            Interlocked.Increment(ref _dropped);
    }

    private async Task WriteAsync()
    {
        await foreach (Entry entry in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            if (_log.TryInformationAt(entry.Message, entry.Timestamp, entry.ThreadId))
                WriteLossSummary();
            else
                _writeFailures++;
        }
        WriteLossSummary();
    }

    private void WriteLossSummary()
    {
        long dropped = Interlocked.Exchange(ref _dropped, 0);
        long errors = Interlocked.Exchange(ref _observerErrors, 0);
        if (dropped == 0 && errors == 0 && _writeFailures == 0) return;
        if (_log.TryWarning($"UI diagnostic loss. DroppedEvents={dropped}; ObserverErrors={errors}; WriteFailures={_writeFailures}"))
        {
            _writeFailures = 0;
        }
        else
        {
            Interlocked.Add(ref _dropped, dropped);
            Interlocked.Add(ref _observerErrors, errors);
        }
    }

    public ValueTask DisposeAsync()
    {
        Interlocked.CompareExchange(ref _current, null, this);
        _queue.Writer.TryComplete();
        return new ValueTask(_writer);
    }

    private sealed class Identity(long id)
    {
        public long Id { get; } = id;
        public bool Attached { get; set; }
    }

    private sealed record ActionContext(long Timestamp, string Message);
    private readonly record struct Entry(DateTimeOffset Timestamp, int ThreadId, string Message);
}

internal static class DiagnosticNativeDialogExtensions
{
    internal static MessageBoxResult ShowLoggedMessageBox(Func<MessageBoxResult> show, [CallerMemberName] string caller = "") =>
        UiDiagnosticTrace.TraceNativeDialog("MessageBox", caller, show, static result => result.ToString());

    internal static bool? ShowLoggedDialog(this CommonDialog dialog, Window? owner = null,
        [CallerMemberName] string caller = "") => UiDiagnosticTrace.TraceNativeDialog(dialog.GetType().Name, caller,
            () => owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner),
            result => result switch { true => "Accepted", false => "Cancelled", _ => "Unknown" });
}
