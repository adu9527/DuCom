# B03 串口与会话只读快照候选 · 静态接入评审

> A03.2 补记：以下为 B03 交接时的历史快照。四条命令已按 Plan.md 双开关条件注册。采用 `_livePortNames` 与界面可见项交集、显式隐藏否决、Dispatcher 内同步复制和 `SnapshotHeldPorts` 原子租约成员查询；不开放日志。

- 基线：`main` `437c244` 加当前未提交工作树。
- 范围：B03-A/B/C。四个候选命令只在测试临时注册表中运行，**没有**接入 `MainViewModel.ControlCommands`、CLI、Control 或任何生产启动路径。
- 数据：全部为测试内存构造。未枚举真实串口、未打开串口、未读取设备实例 ID、未读取日志文件、未启动 GUI。
- 生产注册现状：`DuCom/src/DuCom/ViewModels/MainViewModel.Commands.cs:75-79` 只注册 sidebar、bottom-send 和显示/设置命令；`DuCom/src/DuCom.Cli/Program.cs:4-7` 的帮助没有 serial/session 组。四个 ID 只出现在本候选源码与测试中。
- 结论：候选契约和边界测试可独立复验；生产接线仍有本文第 7 节的阻塞项，不能据此宣称实机通过或 D04/D05 放行。

## 1. 候选契约

### 1.1 命令与访问级别

| ID | usage | 访问级别 | 同步 |
|---|---|---|---|
| `serial.list` | `serial list` | `ReadOnly` | 是 |
| `serial.status` | `serial status COMn` | `ReadOnly` | 是 |
| `session.list` | `session list` | `ReadOnly` | 是 |
| `session.status` | `session status COMn [left\|right]` | `ReadOnly` | 是 |

四条命令使用现有 `CommandSpec`、`CommandRegistry`、`Reply`、`CommandAccess.ReadOnly` 与 `DispatchRemoteAsync`。没有新增总线、没有异步查询、没有后台任务、没有缓存。

### 1.2 快照 DTO（内部候选）

`DuCom/src/DuCom/ViewModels/SerialSnapshotCommands.cs` 定义：

| 类型 | 字段 | 说明 |
|---|---|---|
| `SerialSnapshotPort` | `Name`, `IsVisible` | 快照中出现的端口即“本轮已发现”；`IsVisible=false` 表示隐藏/被过滤。 |
| `SerialSnapshotSession` | `PortName`, `Pane`, `IsOpen`, `IsBusy`, `Kind` | 只投影串口会话；`Kind=File` 的会话必须排除。 |
| `SerialSnapshot` | `Ports`, `Sessions`, `LeaseStates` | 一次请求的不可变内存副本；不包含设备实例 ID、路径、备注、日志或异常。 |
| `SerialSnapshotLeaseState` | `Unknown`, `Free`, `Held` | 仅来自注入的租约事实；缺省为 `Unknown`。 |
| `SerialSnapshotPane` | `Left`, `Right` | 左右分屏独立会话。 |

生产接线时由适配器填充上述 DTO；候选命令不引用 `MainViewModel`、`IWorkspaceSession`、`SerialPort`、目录、进程或真实租约协调器。

### 1.3 输出字段白名单

| 命令 | data 字段 |
|---|---|
| `serial.list` | `ports[] { port }` |
| `serial.status` | `{ port, sessionCount, isOpen, isBusy, leaseState }` |
| `session.list` | `sessions[] { port, pane, isOpen, isBusy }` |
| `session.status` | `{ port, pane, isOpen, isBusy }` |

匿名类型显式投影；没有直接序列化 ViewModel。所有错误 `data=null`。

### 1.4 端口参数规则

- 仅 `COM` + 1–9 位 ASCII 十进制数字，正整数；大小写不敏感。
- 不接受前导零、空白、路径、符号、Unicode 数字（如 `COM１`、`COM١`）。
- 输入统一规范化为大写 `COMn`；列表按数字值升序，所以 `COM2 < COM10`。
- 任何参数数量/格式错误返回 `INVALID_ARGUMENT`，且在读取快照之前拒绝。

### 1.5 错误码

| 错误码 | 触发条件 |
|---|---|
| `INVALID_ARGUMENT` | 参数数量、端口格式、pane 值非法。 |
| `SNAPSHOT_TOO_LARGE` | 原始端口记录数或会话记录数超过 256；先按原始 `Count` 判断，不裁剪。 |
| `PORT_NOT_FOUND` | `serial.status` 的端口未发现、隐藏或不合法。隐藏与不存在对外相同。 |
| `SESSION_NOT_FOUND` | `session.status` 无匹配会话；端口隐藏/不存在也归入此码，保持不可区分。 |
| `AMBIGUOUS_SESSION` | 同端口同 pane 重复；`session.status` 未指定 pane 时同端口左右两侧同时存在。 |
| `COMMAND_FAILED` | 快照提供者抛错；由现有注册表统一吞掉异常文本。 |
| `CANCELLED` | 调用前 token 已取消；同步命令不读取快照。 |

`serial.status` 的 `isOpen`/`isBusy` 只表示 DuCom 会话集合中该端口任一串口会话的值；`leaseState` 只表示注入租约事实。两者都不表示操作系统可用性。

## 2. 状态语义（不可互相替代）

| 概念 | 真实来源 | 候选如何表示 | 不能推断什么 |
|---|---|---|---|
| 已发现设备 | `MainViewModel._discoveredPortNames` / `WindowsPortDiscovery` | 快照 `Ports` 中存在该端口 | 不能推断 UI 可见、会话存在或系统可打开。 |
| 可见设备 | `PortListComposer` 过滤后的列表；受隐藏集合、类型过滤、`ShowHiddenPorts` 影响 | `SerialSnapshotPort.IsVisible` | 不能把 `AvailablePorts` 直接当外部可见列表，见 3.2。 |
| 已创建会话 | `SessionWorkspaceViewModel.Sessions` | 快照 `Sessions` 中存在记录 | 不等于已打开，也不等于串口被占用。 |
| 已打开会话 | `SessionViewModel.IsOpen`，源于 Core `PortLifecycleState.Open` | `session.isOpen` / `serial.isOpen` | 只代表本进程会话，不保证 OS 端口仍可用。 |
| 正在执行操作 | `SessionViewModel.IsBusy`（打开/关闭/应用设置期间） | `isBusy` | 不等于插件租约；发送本身不会置位该属性。 |
| 插件持有租约 | `SerialLeaseCoordinator` 的 `_byPort` | 注入的 `LeaseStates` | 不等于 `IsBusy`，也不等于操作系统占用。 |
| 操作系统实际占用 | 只有打开失败/故障信息间接反映 | **不输出** | 不能从 `IsOpen=false`、`IsBusy=false` 或 `Free` 推断系统可用。 |

## 3. 源码追踪

路径均相对仓库根；`DuCom/src/DuCom/...`。

### 3.1 串口发现结果保存在哪里

- `ViewModels/MainViewModel.PortDiscovery.cs:15-16`：开机缓存端口保留窗口 2 秒、二次确认延迟 600ms。
- `MainViewModel.PortDiscovery.cs:29`：`DiscoverPortsAsync` 用 `Task.Run` 执行发现，避免阻塞 UI。
- `MainViewModel.PortDiscovery.cs:31-43`：有 `IPortDetailsProvider` 时一次取详情键集合；否则 `GetPortNames()`。不会为查询主动刷新。
- `MainViewModel.PortDiscovery.cs:45-78`：`ApplyDiscoveredPorts` 合并临时缓存、写入 `_livePortNames`、`_discoveredPortNames`、`_discoveredPortDetails`，重建 `AvailablePorts`，再调用 `Workspace.HandleDiscoveredPorts`。
- `Services/PortRefreshCoordinator.cs:5-7`：`PortDiscoverySnapshot` 只含 `Names` 与 `Details`；`:49-64` 合并刷新请求；`:74-103` 串行执行发现并在 UI 同步上下文调用 `_apply`。
- `Services/WindowsPortDiscovery.cs:75-79` 取端口名；`:81-118` 组合原生 presence 与 WMI 元数据；`:141-150` 只保留 `Com0ComService.IsValidPortName`、大小写去重并按名称排序；`:152-163` 仅在原生枚举不可用时回退 `SerialPort.GetPortNames()`；`:165-203` 查询 WMI；`:229-253` 端口类型分类。
- `Services/PortListCache.cs:15` 缓存上限 256；`:33-85` 启动时读取；`:87-111` 保存；`:99-103`、`:121-130` 缓存包含 `DeviceInstanceId` 等详情。**外部查询不得复用该缓存**。

### 3.2 隐藏串口如何过滤；`AvailablePorts` 与 `DiscoveredPortNames` 的区别

- `ViewModels/MainViewModel.cs:29`：`_hiddenPorts` 为大小写不敏感集合。
- `MainViewModel.cs:196`：`AvailablePorts` 是 `ObservableCollection<PortItemViewModel>`，用于绑定，不是发现真值。
- `MainViewModel.cs:201`：`DiscoveredPortNames` 返回 `_discoveredPortNames`；注意它可能包含开机临时保留、尚未被实时枚举确认的端口（见 `PortDiscovery.cs:50`、`:66`）。
- `MainViewModel.PortDiscovery.cs:50`：`MergeProvisionalPorts(live)` 可能把缓存端口合并进 `discovered`；`:51` 单独保存 `_livePortNames = live.Names`；`:65-67` 将合并后的 `discovered.Names` 写入 `_discoveredPortNames`。
- `MainViewModel.PortDiscovery.cs:133-134`：`IsPortConfirmed` 只查 `_livePortNames`；恢复会话使用它，避免把未确认端口当成真实存在。
- `MainViewModel.PortDiscovery.cs:167-207`：`RebuildPortItems` 调 `PortListComposer.Compose`，传入 `_hiddenPorts`、`ShowSerialPorts`、`ShowVirtualPorts`、`ShowHiddenPorts` 和“是否打开”谓词。
- `Services/PortListComposer.cs:22-27`：类型过滤；`:44-51` 排序；`:56-61` 当 `hidden && !showHiddenPorts` 时排除，否则加入结果；`:64-70` 生成类型标签。
- 因此 `AvailablePorts` 在 `ShowHiddenPorts=true` 时会包含隐藏端口；也会包含临时保留端口。它不能直接作为“对外可见且已确认”的快照源。
- `MainViewModel.PortDiscovery.cs:209-230`：显示可见/全部/恢复隐藏；`:243-256` 切换单个隐藏并持久化。
- `MainViewModel.ConfigurationSnapshot.cs:118` 持久化隐藏集合；`:202-204` 恢复显示开关；`:228-232` 恢复隐藏集合。
- `Core/Persistence/PortVisibility.cs:12-35`：持久化前去除空白、大小写不敏感去重、保留首次出现顺序；`_hiddenPorts` 本身也是大小写不敏感集合。

**生产接线建议**：外部 `visible` 至少应满足“实时确认（`_livePortNames` / `IsPortConfirmed`）且不在 `_hiddenPorts`”，并明确是否叠加 `ShowSerialPorts`/`ShowVirtualPorts`。`ShowHiddenPorts` 只是本机查看模式，不能把隐藏端口重新暴露给外部。此选择需要架构师确认，见第 7 节。

### 3.3 串口会话集合由谁持有

- `ViewModels/SessionWorkspaceViewModel.cs:70-71`：`Sessions` 与 `RightSessions` 两个 `ObservableCollection<SessionViewModel>`；`:72-73` `HasSessions`、`IsSplitView`。
- `SessionWorkspaceViewModel.cs:63-68` 构造函数订阅集合变更；`:821-834` 失效 `_sessionsByPort` 索引并通知属性。
- `SessionWorkspaceViewModel.cs:158-248`：`OpenPortAsync` 先检查 `_discoveredPorts`，必要时重建关闭会话，创建/打开后仅在 `IsOpen` 时返回会话。
- `SessionWorkspaceViewModel.cs:665-717`：`CreateClosedSession` 从 `SerialPortSettings`、`PortOverrideStore` 和应用默认值创建会话；`CreateSession` 包装 `IWorkspaceSession`。
- `ViewModels/SessionViewModel.cs:31`：`PortName` 来自 `session.Settings.PortName`；`:79` 暴露 `WorkspaceSession`。
- `SessionWorkspaceViewModel.cs:773-787`：`FindSession` 用 `_sessionsByPort` 索引，注释明确“同名时取集合中第一个标签”。这说明现有实现并不解决同端口同侧重复；候选命令不能复用此方法作为外部查询。
- `SessionWorkspaceViewModel.cs:860-871`：关闭时逐个 `DisposeAsync` 并清空集合。

### 3.4 左右分屏如何判断

- `SessionWorkspaceViewModel.cs:70-73`：右侧集合非空即 `IsSplitView`。
- `SessionViewModel.Connection.cs:36-37`：`IsInRightPane` 是会话级标志。
- `SessionWorkspaceViewModel.cs:388-408`：`AssignRightPaneAsync` 选择左侧会话，设置 `session.IsInRightPane = true`，加入 `RightSessions`。
- `SessionWorkspaceViewModel.cs:410-419`：右侧会话移回主区时清除标志并从 `RightSessions` 移除。
- `SessionWorkspaceViewModel.cs:458-497`：设备断开/故障不自动改变分屏；只有关闭最后一个左侧标签时才把右侧提升为主区。
- 候选命令用 `SerialSnapshotPane` 表达左右，不合并同端口两侧；`session.status` 未指定 pane 时两侧同时存在返回 `AMBIGUOUS_SESSION`。

### 3.5 文件会话如何识别

- 当前 `SessionWorkspaceViewModel.Sessions`/`RightSessions` 中只有串口会话：`SessionWorkspaceViewModel.cs:672-702` 用 `SerialPortSettings` 创建；`CompositionRoot.cs:18-34` 工厂固定包装 `SerialWorkspaceSession`；`Services/IWorkspaceSession.cs:9-56` 只暴露串口设置、日志目录、收发和显示接口。
- 代码库中没有 `FileSession`/`IsFileSession` 类型。静态文件只出现在日志分析器：`LogAnalyzerWindow.xaml.cs:94` 的 `Sources`、`:97-130` 打开文件并把完整路径作为 `AnalyzerSourceRow.Id`、`:167-174` 调 `LogAnalyzerFileLoader.Load`；`Core/LogAnalysis/LogAnalyzerFileLoader.cs:55` 把 `source.Path` 作为记录来源；`:202-215` 实时模式才从打开的串口会话创建源。
- 所以“文件会话排除”在本候选里通过 `SerialSnapshotSession.Kind` 显式表达；生产适配器应只投影串口会话，若未来文件会话进入同一集合，必须继续保持 `Kind=File` 并被过滤，不能把路径当端口输出。

### 3.6 `IsOpen` 与 `IsBusy` 的真实语义

- `SessionViewModel.Connection.cs:12-19`：`State`、`IsOpen`、`IsBusy` 都是可观察属性。
- `SessionViewModel.Diagnostics.cs:61-104`：`RefreshState` 从 `_session.Status` 读取 `PortLifecycleSnapshot`；`:71` `IsOpen = state.State == PortLifecycleState.Open`。`Opening`/`Closing`/`Closed` 均为 false。
- `SessionViewModel.Connection.cs:61-81`：`OpenAsync` 进入即 `IsBusy=true`，`finally` 置 false 并刷新状态；`:83-107` 关闭同理；`:147-160` 应用运行时设置同理。
- 发送路径不设置 `SessionViewModel.IsBusy`；`SessionViewModel.Sending.cs` 没有 `IsBusy` 写入。
- `PortItemViewModel.cs:54-107`：端口列表项也有自己的 `IsOpen`/`IsBusy`，由 `MainViewModel.Rendering.cs:114-117` 的 `port.Update(...)` 从会话复制；`PortItemViewModel.ToggleConnectionAsync` 自己也会短暂置 `IsBusy`。候选命令使用会话级值，不用列表项值。
- `Core/Ports/PortLifecycle.cs:3-9` 定义 `Closed/Opening/Open/Closing`；`:130-160` 打开时发布 `Opening` 再发布 `Open`；`:162-189` 关闭；`:224-232` 传输断开时发布 `Closed` 并带故障信息。
- 结论：`IsOpen=false` 只表示“本进程当前没有处于 Open 状态的会话”，不能证明端口物理可用；`IsBusy` 只表示本进程正在做打开/关闭/应用设置，不代表插件租约或 OS 独占。

### 3.7 串口租约由谁维护

- `CompositionRoot.cs:13`：进程内只有一个 `SerialLeaseCoordinator`；`:49` 暴露给插件宿主；`:18-34` 每个 `LeaseAwareWorkspaceSession` 共享同一个协调器。
- `PluginHost/Core/SerialLeaseCoordinator.cs:3` 租约快照；`:8-11` `_byPort`、`_byId`、每端口操作门、`AsyncLocal` owner；`:18-29` `Acquire` 冲突即抛；`:31-39` `GetOwned`；`:41-44` `Release`；`:46-53` `Revoke`；`:55-62` `RunAsOwnerAsync`；`:64-80` 端口操作门；`:82-92` 规范化（Trim + 大写）。
- `Services/LeaseAwareWorkspaceSession.cs:22-31`：打开前 `CanUse`；`:33` 关闭不加租约检查；`:34-35` 应用设置/发送前 `Demand()`；`:43` `Demand` 再次调用 `CanUse`。
- `Services/Plugins/DuComPluginHostEnvironment.cs:77-104`：插件申请租约，若宿主会话已打开则先关闭；`:106-130` 释放并按条件恢复会话；`:132` 插件停用时撤销；`:134-144` 向插件列出打开的串口会话。
- `App.PluginBootstrap.cs:19-25`：插件系统拿到会话、端口列表和同一个租约协调器。

### 3.8 `CanUse` 不是全局租约所有权查询（重点缺口）

`SerialLeaseCoordinator.cs:13-16` 的真实语义是：

```csharp
lock (_gate)
    return !_byPort.TryGetValue(Normalize(port), out var lease)
        || lease.LeaseId == _ownerLease.Value;
```

即“当前异步上下文的 owner 是否可以使用该端口”，不是“端口当前是否被租用”的查询：

- 没有租约时返回 `true`；有租约但在 `RunAsOwnerAsync` 的 AsyncLocal 恢复路径中也会返回 `true`。
- 有租约且调用者不是 owner 时返回 `false`。
- 无法区分“没有租约”“租约属于当前 owner”“协调器尚未初始化/不可用”。
- 没有公开的枚举、`TryGetLease` 或 `GetLeaseState`；无法列出被哪个插件、哪个 activation 持有。
- 租约是进程内内存状态，不持久化；进程退出即消失，没有超时自动释放。
- `CanUse` 的检查与实际打开/租约竞争之间不是单一查询事务；外部若直接调用它推断状态，可能得到瞬时值。

**BLOCKED（仅生产接线）**：在不修改保留区 `DuCom.PluginHost/Core/SerialLeaseCoordinator` 的前提下，无法可靠提供 `held/free/unknown`。建议架构师在 D04 评审时新增只读 `TryGetLease(string port, out SerialLeaseSnapshot)` 或 `GetLeaseState(string port)`，在同一 `_gate` 下返回快照；协调器不可用、端口未初始化或输入非法时返回 `Unknown`，不要复用 `CanUse`。候选命令已经改为只接受注入事实，因此 B03 本身不被此阻塞。

### 3.9 UI 线程与后台线程的访问边界

- `CompositionRoot.cs:55-63`：控制管道把请求通过 `Application.Current.Dispatcher.InvokeAsync` 投递到 UI 线程，再调用 `ControlCommands.DispatchRemoteAsync`。
- `App.xaml.cs:83-84`：只有显式 `--enable-control=true` 才启动控制管道。
- `MainViewModel.PortDiscovery.cs:29`：发现本身在 `Task.Run`；`PortRefreshCoordinator.cs:88-103` 的 await 在 WPF 同步上下文中恢复，`_apply` 在 UI 线程更新集合。代码没有在 `RunRefreshLoopAsync` 内使用 `ConfigureAwait(false)`。
- `SessionWorkspaceViewModel.cs:70-71`、`:821-834`：集合是可观察集合，索引缓存 `_sessionsByPort` 也没有跨线程锁；只能在 UI 线程枚举。
- `SessionViewModel.Diagnostics.cs:42-49`：会话警告主动切回 Dispatcher，说明会话对象的可观察状态有线程亲和性。
- **生产接线要求**：快照提供者必须在 UI Dispatcher 上同步执行；只复制基元值（字符串、布尔、枚举），不把 `SessionViewModel`、集合或 `IWorkspaceSession` 引用带出 UI 线程。若未来命令从非 UI 线程进入，应先拒绝/返回 `COMMAND_FAILED`，不要阻塞等待 Dispatcher。

### 3.10 快照什么时候生成最合理

建议：**每个通过参数校验的请求，在 UI 线程、命令执行开始时生成一次，随后立即释放对可变集合的引用**。

- 不在端口刷新时预生成全局缓存；不引入定时器、后台线程、轮询或静态缓存。
- 不在查询时强制刷新设备；使用当前已应用的发现结果，避免把命令预算花在 WMI/SetupAPI 上。
- 先校验参数，再取快照；参数错误时提供者调用次数必须为 0。
- 取快照后检查原始 `Ports.Count` / `Sessions.Count` 是否超过 256；超限直接 `SNAPSHOT_TOO_LARGE`，不裁剪。
- 复杂度：端口 O(P)、会话 O(S)、租约 O(L)，列表排序 O(P log P) 或 O(S log S)；P、S ≤ 256，适合 2 秒执行预算，不需要缓存。
- 不把高频收发数据、显示行、日志内容、设备详情或路径放进快照。

### 3.11 串口拔插及数据过期

- `SessionWorkspaceViewModel.cs:435-456`：`HandleDiscoveredPorts` 用最新发现集合标记设备移除；`ShouldHandleDeviceRemoval`、`MarkDeviceRemoved`、`IsAvailable=false`，并异步关闭被移除的会话；端口回来时恢复 `IsAvailable`，自动重连等待中的会话。
- `SessionWorkspaceViewModel.cs:499-527`：自动重连前检查会话仍存在、等待中、非忙/非打开、端口重新出现，并用 `_reconnectingPorts` 防重入。
- `SessionViewModel.Diagnostics.cs:61-104` 与 `Core/Ports/PortLifecycle.cs:224-232`：传输断开会把生命周期状态发布为 `Closed`；但关闭/重连是异步的，查询可能落在“已拔出但会话尚未完成关闭”的过渡窗口。
- 候选命令的响应是“当前 UI 快照”，不是硬件真相。不要持久化、不要跨请求缓存、不要用旧的 `PortListCache` 判断在线。
- 若需要明确“数据新鲜度”，后续应增加快照版本/时间字段并单独评审；B03 不增加该字段，避免暗示实时硬件保证。

## 4. 生产接线建议（只写文档，不修改代码）

1. **显式开启**：增加独立启动开关（例如 `--enable-serial-read`），与 `--enable-control` 分开；默认不创建快照提供者、不注册四条命令、不触发任何发现。关闭开关时命令在 `commands.list` 中不存在，外部请求得到 `UNKNOWN_COMMAND` 或宿主明确的禁用码。
2. **独立用户授权**：Plan 已明确 A03 的同用户管道访问不能替代用户对设备列表和日志内容的授权。首次启用、设备列表和未来日志读取应分别获得用户同意；禁用时既不发现也不执行。
3. **只注册 `ReadOnly`**：不把命令做成 `LocalOnly` 或 `ViewState`；不提供打开/关闭/重连/写入/选择会话。查询不改变 `SelectedSession`、`SelectedRightSession` 或端口隐藏状态。
4. **适配器在 UI Dispatcher 内复制**：
   - 端口：来自实时确认集合（优先 `IsPortConfirmed`/`_livePortNames`）与 `_hiddenPorts`；不要直接使用可能含隐藏项和临时项的 `AvailablePorts`。
   - 会话：`Workspace.Sessions` 中只投影串口会话；`Pane = RightSessions.Contains(session)`；不调用 `FindSession` 的 FirstOrDefault。
   - `IsOpen`/`IsBusy` 读取 `SessionViewModel` 当前值。
   - 租约：等待 `SerialLeaseCoordinator` 新增只读 API；在此之前只能注入 `Unknown`，不能从 `CanUse` 或忙闲推断。
5. **不刷新、不开串口**：查询路径不得调用 `RefreshPortsAsync`、`SerialPort.GetPortNames()`、`OpenAsync`、`CloseAsync` 或任何租约申请/释放。
6. **撤销**：关闭开关/重启进程即撤销；隐藏端口立即从后续快照消失；关闭会话后 `session.list` 不再出现。若未来支持运行时撤销，必须注销命令并使在途快照失效，这一生命周期需要单独设计。
7. **D04 才接线**：本文件只是建议。B03 不修改 `MainViewModel.Commands.cs`、`CompositionRoot`、`App`、CLI 或 `DuCom.Control`。

## 5. 未来 D05 日志读取（本轮不实现）

### 5.1 数据脱敏

- 日志内容本身可能包含客户数据、设备标识、路径或密钥；不能因为“端口只读”就默认允许读取。
- 输出不得包含：完整文件路径、用户目录、设备实例 ID、自定义备注、异常堆栈、内部运行时 ID。若必须关联会话，使用宿主签发的短期不透明句柄。
- 已知敏感模式（用户目录、盘符、`VID_/PID_`、实例 ID）可在返回前做保守脱敏，但不能宣称能识别全部业务秘密；授权和最小返回仍是第一道边界。
- 日志分析器当前把完整路径作为 `AnalyzerSourceRow.Id`（`LogAnalyzerWindow.xaml.cs:128`、`:979` 附近），不能直接复用为 D05 的响应标识。

### 5.2 单次查询上限、字节大小与截断

- 单次最多返回固定行数（建议 ≤256）与固定 UTF-8 字节数（建议 ≤32 KiB，硬上限 64 KiB，含 JSON 信封），以先到者为准。
- 在 `JsonSerializerOptions.Web` 序列化后按真实 UTF-8 字节数检查；不能使用 `string.Length`。截断必须落在 UTF-8 字符边界，不能拆代理对。
- 响应显式标记 `truncated=true`、已返回行数和下一游标；不得静默裁剪。
- 不读取整个日志文件到内存；`LogAnalyzerFileLoader` 当前按全文件扫描并保留最多 100,000 条（`LogAnalyzerWindow.xaml.cs:28`、`Core/LogAnalysis/LogAnalyzerFileLoader.cs:24-79`），不适合慢客户端/命令总线。

### 5.3 日志游标

- 游标由宿主生成，绑定会话运行时 ID/代次与单调序号；不暴露文件偏移、路径或行号。
- 会话重建、日志轮转、文件截断后旧游标失效，返回明确的过期码（新错误码需架构评审）。
- 游标不保证跨进程重启有效；不得让客户端用游标拼接任意文件。

### 5.4 慢客户端

- 控制管道已有单连接 3s、服务预算 2s、写超时（`DuCom.Control/LocalPipe.cs:52-85`）；日志查询必须在此预算内完成，不能持有显示/接收锁等待慢客户端。
- 先在 UI 外准备有界快照，再短时间写管道；写失败/超时直接断开，不重试、不补发、不阻塞串口接收。
- 不允许日志查询成为高频数据通道；RawTaps/DisplayTaps 仍不进入命令总线。

### 5.5 用户明确授权

- D05 必须单独取得用户对“读取哪个会话/哪段日志”的同意；不能用 `--enable-control` 或串口列表授权替代。
- 默认关闭；关闭时命令不存在或明确拒绝；提供撤销路径；记录最小审计信息（时间、命令、结果码），不记录日志内容。
- 真实日志、客户工程和私有 BES 输出不得进入本仓库或外部模型。

## 6. 验证边界

- B03 测试只使用合成 `SerialSnapshot`；未验证真实设备、真实租约、WPF 绑定、管道端到端或性能门禁。
- 最大合法响应在 256 端口/256 会话上限下用 `JsonSerializerOptions.Web` 实际序列化验证，结果见交付报告；仍不能替代生产环境的管道/性能实测。
- `SNAPSHOT_TOO_LARGE` 按原始记录数判断，包含隐藏端口、文件会话和非法端口记录；测试覆盖 256/257 边界。
- `serial.list`/`session.list` 的“可见”是候选 DTO 的 `IsVisible`；生产如何计算该布尔值仍需第 7 节决策。

## 7. 未解决项、阻塞与建议审查点

| 项 | 状态 | 说明 |
|---|---|---|
| 生产可见端口源 | **待架构决策** | `AvailablePorts` 会包含隐藏项（`ShowHiddenPorts=true`）和临时缓存项；`DiscoveredPortNames` 也可能含未确认缓存。建议使用实时确认 + `_hiddenPorts`，但需明确类型过滤是否属于“可见”。 |
| 租约只读查询 | **BLOCKED（生产接线）** | `SerialLeaseCoordinator.CanUse` 是当前 AsyncLocal owner 的权限判断，不是全局所有权查询；没有枚举 API。需在保留区新增 `TryGetLease`/`GetLeaseState`，不能由 B03 修改。 |
| 文件会话 | **待未来模型确认** | 当前工作区没有文件会话；日志分析器的静态文件源不是 `SessionViewModel`。候选 DTO 用 `Kind` 预留过滤，生产适配器应只投影串口会话。 |
| UI 线程约束 | **待接线实现** | 集合无跨线程保护；快照必须在 Dispatcher 上同步复制，不能从后台枚举。 |
| 数据新鲜度 | **设计缺口** | 拔插/关闭异步过渡期间可能返回旧快照；B03 不提供时间戳/版本，避免暗示硬件实时性。 |
| D05 日志读取 | **未实现** | 需独立授权、字节上限、截断、游标、慢客户端策略和新错误码评审。 |
| 实机/管道/性能 | **未验证** | 本单禁止真实串口、GUI、打包；不能自签 PASS。 |

建议首席架构师重点审查：

1. `SerialSnapshotCommands.cs` 中端口匹配、隐藏/缺失等价、同侧重复与左右分屏的判定顺序。
2. `SNAPSHOT_TOO_LARGE` 是否按原始 `Count` 在所有四条命令上一致执行。
3. 租约 `Unknown` 的默认值、冲突事实处理，以及未来 `TryGetLease` 的线程安全/语义。
4. 生产可见端口源的选择（实时确认 vs UI 列表 vs 隐藏集合/类型过滤）。
5. 文件会话与未来日志内容的脱敏边界。
6. 是否允许把 `ReadOnly` 命令暴露给同用户管道，以及独立用户授权的产品交互。
