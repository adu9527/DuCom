# B05 · 串口开关与发送的离线预检 · 生产接线评审

|项目|内容|
|---|---|
|工单|B05（A 离线预检模型 / B 编码与大小预检 / C 测试与接线评审 / D 自验）|
|Git 基线|`437c244`（`main...origin/main`，工作树含他人未提交成果，本轮未覆盖、未提交、未切分支）|
|评审对象|`DuCom/src/DuCom/ViewModels/SerialActionPolicy.cs`、`SerialActionPreview.cs`（本轮新增候选）|
|证据方式|只读源码逐行追踪 + 合成数据单元测试；未启动 GUI、未打开串口、未收发、未读日志/授权/客户工程|
|设备声明|本机存在真实串口设备，本轮**零访问**（无枚举、无打开、无写入、无插件/下载器调用）|

## 1. 结论摘要

|问题|结论|依据|
|---|---|---|
|是否已接入生产|**否**。四个入口是 internal 纯函数，无 `CommandSpec`、无注册、无 IPC、不引用 `IWorkspaceSession`|`SerialActionPreview.cs` 全文；`MainViewModel.Commands.cs:90-97` 注册表未包含任何 serial 动作|
|是否可用于 GUI 命令|**暂不可**。GUI 侧不存在"设备身份/设备代次/会话代次/请求标识/租约所有权"五项显式输入，也没有显式 pane 目标|第 2、3 节；`SessionWorkspaceViewModel.cs:773-787`|
|预检是否等于执行授权|**不等于**。结果不含凭据/令牌，只含稳定码、`canProceed`、重试许可、时间与字节数；执行前必须整体复核|`SerialActionPreview.cs`（结果记录定义与注释）、第 5 节|
|接线阻塞点|4 类：独立写授权通道、设备身份与代次事实源、租约所有权语义、异步终态（结果未知）|第 6 节|
|可独立完成的部分|模型、编码边界、判定顺序、回归测试、本评审|第 7 节测试证据|

**本轮没有改变任何生产行为**：`git status` 中本轮只新增 5 个文件，未修改任何既有源码、项目文件、注册表、CLI 与配置。

## 2. 现有调用链（事实 / 推测分列）

标注规则：`事实` 表示可直接在源码读到的行为；`推测` 表示基于代码的合理判断但无运行时或硬件证据。

### 2.1 GUI 打开串口

1. `事实` 菜单/端口项 → `DuCom/src/DuCom/ViewModels/MainViewModel.Commands.cs:12`：`OpenAsync` 直接取 `SelectedPort` 调 `Workspace.OpenPortAsync(SelectedPort!)`；`:13` 的 `CanOpen` 只检查选中项存在与开关状态。
2. `事实` 端口项点击走 `SessionWorkspaceViewModel.cs:250-265`（`TogglePortAsync`）：`:253` 先 `_callbacks.SelectPort(portName)` **改写当前选中端口**，再按是否已打开分流。
3. `事实` `SessionWorkspaceViewModel.cs:158-248`（`OpenPortAsync`）是真实打开路径：
   - `:160` 只校验端口名是否在 `_discoveredPorts`（`:52`，由 `:435-436` 的发现结果整体替换）；
   - `:168-172` 已关闭会话先 `RebuildClosedSessionAsync`（`:719`）；
   - `:174-189` 无会话则 `CreateClosedSession`（`:672`）并 `Sessions.Add`；
   - `:197-198` 右栏会话置 `SelectedRightSession`；
   - `:199-206` 重建后**再查一次** `_discoveredPorts`，消失则中止；
   - `:207` `await session.OpenAsync()`；
   - `:215-229` 失败用 `session.FaultMessage` 组状态栏文案，不弹模态框；
   - `:232` 成功后把该会话设为 `SelectedSession`（**改写活动会话**）；
   - `:234` `RememberPortOverride(portName)`（**写持久化的每端口偏好**）。
4. `事实` `SessionViewModel.Connection.cs:61-81`：`:63/:77` 用 `IsBusy` 包裹，`:71` 成功后 `FollowEnd = true`。
5. `事实` `DuCom/src/DuCom/Services/SerialWorkspaceSession.cs:85-86` → `Services/LeaseAwareWorkspaceSession.cs:22-32`：
   - `leases.RunPortOperationAsync(Settings.PortName, …)` 串行化同端口操作（`SerialLeaseCoordinator.cs:77-99`）；
   - `:25-29` `CanUse` 为假时写 `_openFault`（`Source="SerialLease"`）并返回 `PortCommandResult.Faulted`。
6. `事实` 真正打开在 `DuCom.Core/Sessions/SerialSession.LifecycleDrain.cs:11`（`OpenAsync`），失败分支含 `RollbackOpenAsync`（`:72/:93/:99/:105`）。

> 与预检模型的差距：整条链**没有设备身份比较**、**没有设备代次**、**没有请求标识**、**没有显式 pane 参数**（pane 来自会话自身的 `IsInRightPane`，`Connection.cs:36-37`），并且会**隐式改变选中端口与活动会话**。

### 2.2 GUI 关闭串口

1. `事实` `SessionWorkspaceViewModel.cs:266-278`（`CloseAsync`，`:278` 的 `CanClose` 要求 `IsOpen && !IsBusy`）；另一种入口 `:250-265` 的 toggle 分支。
2. `事实` 关闭标签页走 `:331-359`（`CloseSessionAsync`/`TryCloseSessionAsync`）：`:343` 先 `PrepareSessionClose`（用户确认，`MainViewModel.SettingsWindows.cs:129`），`:344-350` 关闭工具窗口、从 pane 移除、`NotifySessionClosed`，`:353` 重选左栏会话，`:357` `DisposeAsync`。
3. `事实` 右栏关闭 `:362-377`（`CloseRightPaneAsync`），逻辑同上但不重选左栏。
4. `事实` `SessionViewModel.Connection.cs:83-107`：`CloseAsync` → `CloseCoreAsync`，`:90-94` 取消重连意图，`:95/:102` `IsBusy`，`:105` 触发 `ConnectionClosed`。
5. `事实` `SerialWorkspaceSession.cs:88-89` → `LeaseAwareWorkspaceSession.cs:33`：**关闭不做租约检查**（`CloseAsync` 直接转发 `inner`，无 `Demand`、无 `RunPortOperationAsync`）。
6. `事实` `SerialSession.LifecycleDrain.cs:116`（`CloseAsync`，`:127` 已关闭返回 `AlreadyClosed`）。

> 与预检模型的差距：关闭不校验租约，也不校验身份；若插件已取得租约并接管端口，GUI 仍可直接关闭（`LeaseAwareWorkspaceSession.cs:33`）。

### 2.3 文本发送

1. `事实` 输入框 `DuCom/SessionWorkspace.xaml:377`（`Text="{Binding SendText, UpdateSourceTrigger=PropertyChanged}"`）。
2. `事实` `SessionWorkspaceViewModel.cs:280-290`（`SendAsync` 命令，`:288` `CanSend` 要求 `IsOpen && !IsBusy`）→ `:293-310`（`SendCoreAsync`）：
   - `:298` `await session.SendAsync()`（**无取消令牌**）；
   - `:301` 成功后 `RecordSendHistory(session.SendText)` + `PersistSendHistory()`；
   - `:303-307` `FormatException/ArgumentException` → 状态栏 `Status.InvalidHex`；
   - `:308-312` `IO/InvalidOperation/Timeout/OperationCanceled` → 状态栏 `Status.SendFailed` + 诊断日志。
3. `事实` `SessionViewModel.Sending.cs:35-46`：`:37` `!IsOpen || string.IsNullOrEmpty(SendText)` 直接返回（空载荷不发）；`:42-44` `InterpretSendEscapes` 时用 `SendEscapeDecoder` 展开转义；`:45` `_session.SendAsync(SendMode, payload, Newline, token)`。
4. `事实` `SerialWorkspaceSession.cs:94-99` → `LeaseAwareWorkspaceSession.cs:35`：`RunPortOperationAsync` + `Demand()`（`:43` 抛 `InvalidOperationException`）。
5. `事实` `DuCom.Core/Sessions/SerialSession.cs:193-241`：`:200` `_operationLock.WaitAsync(token)`；`:204` 未打开抛 `InvalidOperationException`；`:209-215` **复用 `SendPayloadEncoder`**；`:218` `_transport.WriteAsync(payload, token)`；`:221` 原始 tap 发布；`:230-235` 日志写入被拒时 `IOException`。

> 关键事实：**编码发生在真实写入之前的 Core 内部**（`SerialSession.cs:209-215`），因此任何"预览字节数"和"实际发送字节数"必须共用同一编码器与同一 `NewlinePolicy`，否则预检就是伪证。

### 2.4 HEX 发送

1. `事实` 模式来自会话属性：`SessionViewModel.Sending.cs:29-30`（`SendMode SendMode`）。
2. `事实` 编码分支 `SerialSession.cs:210-215`（`SendMode.Hex` → `SendPayloadEncoder.EncodeHex`），解码失败抛 `FormatException`，由 `:303-307` 转成状态栏提示。
3. `事实` 回显与历史文本 `SerialSession.cs:224`（`FormatHex(payload)`，注意：此处展示的是**含换行后的 payload**，不是输入原文）。
4. `事实` 浮动发送窗口是**旁路入口**：`DuCom/FloatSendWindow.Commands.cs:167-195`，`:170` 自判 `IsOpen`/空串，`:187` 直接 `_session.WorkspaceSession.SendAsync(...)`（绕过 `SessionViewModel.SendAsync`），`:189-190` 改写会话的 `SendMode/Newline`，且**不写发送历史**。

> 结论：同一"发送文本"能力在 GUI 中至少有 3 条实现路径（工作区命令、浮动窗口、命令组），三者在"忙碌判定、历史记录、转义处理"上并不一致。

### 2.5 定时发送

1. `事实` `SessionViewModel.Sending.cs:10-11`（`DispatcherTimer`，1 秒）、`:20-27`（属性变化触发重建）、`:48-56`（`Interval` 夹到 50ms–24h）。
2. `事实` `:58-78`（tick）：`:60` 用 `_timedSendInProgress` 防重入，`:68` 复用 `SendAsync()`，`:72` 异常只记日志。
3. `事实` 定时发送**没有请求标识**、**没有终态记录**；仅靠进程内布尔量避免叠加。

### 2.6 命令组发送

1. `事实` `SessionViewModel.cs:32-38`：`ScriptGroupHost` 的 `send` 委托 → `_session.SendAsync(command.IsHex ? Hex : Str, command.Payload, command.Newline, token)`。
2. `事实` `Services/CommandGroupRunnerHost.cs:96-104`：每条命令发送前把探针游标推进到"当前"（丢弃旧输出），再 `SendAsync`，随后用 `ProbeForExpectedResult`（`:107-…`）判断是否出现期望回显。
3. `事实` 该路径**带取消令牌**（与 GUI 命令不同），但**没有"结果未知"分支**：超时按失败处理。

### 2.7 串口租约管理

1. `事实` 唯一实例：`DuCom/src/DuCom/CompositionRoot.cs:13`（`_serialLeases = new()`）、`:49`（对外暴露只读引用）。
2. `事实` `DuCom.PluginHost/Core/SerialLeaseCoordinator.cs`：
   - `:14-24` `SnapshotHeldPorts` 只回答"是否被持有"，不暴露租约身份；
   - `:26-29` `CanUse` = 无租约，或 `lease.LeaseId == _ownerLease.Value`（`AsyncLocal`，`:11`）；
   - `:31-42` `Acquire` 同端口重复租用抛异常；`:44-52` `GetOwned` 校验插件/激活归属；`:54-57` `Release`；`:59-66` `Revoke`；
   - `:68-75` `RunAsOwnerAsync` 设置 `AsyncLocal` 所有者；`:77-99` 每端口 `SemaphoreSlim` 串行化。
3. `事实` 插件侧：`Services/Plugins/DuComPluginHostEnvironment.cs:77-104`（取得租约，记录 `wasOpen`/`RestoreSession`，被拒时 `:100` 释放）、`:106-128`（释放，`:122` 在 `RunAsOwnerAsync` 内恢复会话）。
4. `事实` GUI 侧只经 `LeaseAwareWorkspaceSession.cs:22-35,43` 使用 `CanUse`（打开/应用设置/发送），**关闭不受租约约束**（`:33`）。

> 语义结论：`CanUse` 回答的是"**我这个调用者**能不能用"，不是"端口被谁持有"。`AsyncLocal` 之外的线程（例如审计快照线程）读到的 `CanUse` 恒为假；而 `SnapshotHeldPorts` 只给布尔量。因此 B05 需要的 `HeldByCaller/HeldByOther/Free/Unknown` **无法从现有 API 直接获得**，必须由宿主在执行上下文中显式给出。

### 2.8 设备身份

1. `事实` 发现结果：`ViewModels/MainViewModel.PortDiscovery.cs:19`（`_livePortNames`）、`:51`（赋值）、`:111-134`（临时端口确认）、`:133-134`（`IsPortConfirmed`）。
2. `事实` 展示字段：`PortItemViewModel.cs:17,34`（`deviceInstanceId`）、`:48`（显示用 `DisplayDeviceInstanceId`）；由 `MainViewModel.PortDiscovery.cs:195` 从 `port.Detail?.DeviceInstanceId` 填入。
3. `事实` 隐藏集合：`MainViewModel.PortDiscovery.cs:172`（传给 `PortListComposer`）、`:226`（清空）、`:247-251`（逐个隐藏/恢复）。
4. `事实` 插件租约里**有**身份字段：`SerialLeaseCoordinator.cs:3`（`DeviceIdentity`），由 `DuComPluginHostEnvironment.cs:91` 传入。
5. `事实` 但 GUI 打开/发送**从不比较身份**：`SessionWorkspaceViewModel.cs:160,199` 只按端口名判断；`DuCom.Core` 的 `SerialSession` 只持有 `SerialPortSettings`。

> `推测` 同一 COM 号在第 3 方插拔后可能映射到另一台设备；现有 GUI 无法识别，只能靠用户观察故障。`建议` 身份必须以"已确认的设备实例/序列号 + 单调代次"形式进入打开与发送的绑定，且不得由客户端提供。

### 2.9 会话代次

1. `事实` 现有唯一"代次"事实是 `RuntimeGeneration`：`DuCom.Core/Sessions/SerialSession.Taps.cs:37`（`Guid?`，来自 `_rawTaps.Generation`），经 `Services/SerialWorkspaceSession.cs:61`、`LeaseAwareWorkspaceSession.cs:14`、`IWorkspaceSession.cs:15` 上抛。
2. `事实` 它已被用于**绑定一次性读取授权**：`ViewModels/MainViewModel.LogAccess.cs:35,44`（授权时记录 `RuntimeGeneration`，每次读取时比较，变化即撤销）。
3. `推测` 会话关闭后该值不保证可用（授权路径要求 `is not Guid generation` 即视为失效，`LogAccess.cs:35`），因此 B05 的 `SessionGeneration` 若直接映射为 `Guid?`，需要"关闭→重开"路径重新签发。
4. `事实` B05 候选模型使用 `int` 单调代次（`SerialActionPolicy.cs` 中的 `DeviceGeneration`/`SessionGeneration`）。**这是建模选择，不是现存事实**：生产侧没有设备代次计数器，会话代次是 `Guid?`。

> `建议` 正式接线前由架构师决定：会话代次沿用 `Guid?`（绑定强、不能比较大小），或新增单调计数器；两者不可混用，`int` 仅用于离线模型和测试。

### 2.10 当前活动串口如何选择

1. `事实` `MainViewModel.Commands.cs:12`（`SelectedPort`）、`SessionWorkspaceViewModel.cs:253`（`SelectPort`）、`:232`（成功后 `SelectedSession = session`）、`:222-223`（失败回退到 previous）、`:353`（关闭后重选）、`:458`（`SelectAvailableSession`）。
2. `事实` `SessionWorkspaceViewModel.cs:773-787`（`FindSession`）：用 `_sessionsByPort` 索引，重复端口时 **`TryAdd` 保留集合中第一个**（注释在 `:780`），且**忽略 pane**。
3. `事实` pane 归属在 `:388-391`（`AssignRightPaneAsync`）：同端口已有会话时**复用同一会话**并移动到右栏，不会新建第二个会话。

> 结论：GUI 的唯一查找语义是"按端口名取第一个"，这既是"禁止回退当前选中项"要求存在的原因，也是 B05 采用"显式 port + 显式 pane + 多义即拒绝"的直接依据。现状下 `(port,pane)` 重复在 GUI 正常路径中不出现，`AMBIGUOUS_SESSION` 属对适配层重复数据的防御。

### 2.11 发送历史如何保存

1. `事实` 内存表 `MainViewModel.SendHistory.cs:8-9`（`SendHistory` + `SendHistoryNavigator`），`:26-42`（读取/搜索/删除/清空）。
2. `事实` 记录点在**工作区发送成功之后**：`SessionWorkspaceViewModel.cs:301` → `MainViewModel.cs:78`（`text => _sendHistory.Record(text)`）→ `MainViewModel.SendHistory.cs:51-60`（`SendHistoryFileService.Save`）。
3. `事实` 去重与容量：`DuCom.Core/Sending/SendHistory.cs:41-63`（空/纯空白忽略、与最新项相同忽略、旧重复项前置、超过 `Capacity` 从头部裁剪）。
4. `事实` 浮动窗口发送**不记录历史**（`FloatSendWindow.Commands.cs:167-195` 无 `RecordSendHistory`），命令组发送也不记录。

> 与 B05 的边界：预检**不读写发送历史**（纯函数无 I/O）。若将来 CLI 触发发送，是否记入历史必须显式决策，否则会产生"用户没按发送键但历史多一条"的副作用。

### 2.12 串口异常如何反馈

1. `事实` 会话故障态：`SessionViewModel.Diagnostics.cs:65-99`（`HasFault`、`FaultMessage`、`:74-75` 本地化映射、`:79` 诊断日志、`:98-99` `ConnectionFaulted`）。
2. `事实` 打开被租约拒绝：`LeaseAwareWorkspaceSession.cs:27`（`SessionFaultSnapshot("SerialLease", 中英文提示)`）。
3. `事实` 发送失败分类：`SessionWorkspaceViewModel.cs:303-312`（格式类 → `Status.InvalidHex`；I/O、超时、取消 → `Status.SendFailed`）。
4. `事实` 日志写入失败转 `IOException`：`SerialSession.cs:230-235`（**此时字节已经写入串口**，见 `:218`）。
5. `事实` 端口移除：`SessionWorkspaceViewModel.cs:435-457`（`MarkDeviceRemoved`、`IsAvailable=false`、`CloseRemovedPortSessionAsync`，回流后 `ReconnectReturnedPortAsync`）。

### 2.13 发送任务如何取消

1. `事实` 取消能力存在于 Core 层：`SerialSession.cs:200`（等待锁）、`:218`（`WriteAsync(token)`）。
2. `事实` GUI 发送未传令牌：`SessionWorkspaceViewModel.cs:298`（`SendAsync()` 无参）、`SessionViewModel.Sending.cs:45`（默认 `CancellationToken.None`）。
3. `事实` 只有命令组（`CommandGroupRunnerHost.cs:96-104`）与看门狗（`Services/WatchdogService.cs:88`）传入令牌。
4. `推测` 取消已进入 `WriteAsync` 的写入**不能保证撤回已交给驱动的字节**；取消语义只能是"停止后续"，不能推出"未发送"。

### 2.14 发送结果未知如何处理

1. `事实` 代码库中**没有"结果未知"状态**：`SessionWorkspaceViewModel.cs:303-312` 把 `OperationCanceledException` 与超时都归入 `Status.SendFailed`。
2. `事实` 远程调用侧的未知：`DuCom.Control/Commands.cs:82-102`（`:90-101` 捕获取消/异常并返回 `CANCELLED`/`COMMAND_FAILED`），客户端超时（Plan ADR-02：客户端 5s、服务端 3s）后**无法判断是否已写入**。
3. `事实` 无自动重试层：`grep retry` 命中项均为插件生命周期、更新暂存与 `SerialReconnectIntent`（`ViewModels/SerialReconnectIntent.cs:3-25`，重连设备存在性，不是重发写操作）。
4. `事实` `SessionWorkspaceViewModel.cs:303-312` 的 `TimeoutException` 分支与 `Recoverable` 无关，界面不提示"可能已发送"。

> 这是 B05 最重要的生产缺口：**没有任何组件能把"发送结果未知"表达给调用方或用户**。候选模型用 `RESULT_UNKNOWN` + `RetryPermitted=false` 固化该语义。

### 2.15 如何避免重复发送

1. `事实` 界面级：`SessionWorkspaceViewModel.cs:288`（`CanSend` 要求 `!IsBusy`）、`:318`（toggle 三重守卫）、`Sending.cs:60-65`（`_timedSendInProgress`）。
2. `事实` 传输级：`SerialSession.cs:200` 的 `_operationLock` 串行化写入，但**不拒绝**并发发送（只排队）。
3. `事实` `IsBusy` 只在打开/关闭/应用设置期间设置（`Connection.cs:63,77,95,102,149,156`），**发送期间不设置**，因此"忙碌"不是发送互斥量。
4. `事实` 没有请求标识、没有幂等键、没有终态账本（`DuCom.Control/Commands.cs:7-9` 的 `Request` 只有 `SchemaVersion/RequestId/Command/Arguments`，且写入类命令尚未注册）。

### 2.16 CLI 接入是否会修改 GUI 原有状态

1. `事实` 默认不开放：`DuCom/src/DuCom/App.StartupArguments.cs:12-13`（仅 `--enable-control`；`--allow-serial-read` 再叠加）。
2. `事实` 分发在 UI 线程：`CompositionRoot.cs:56-70`（`:61-67` 注册串口快照提供者并 `dispatcher.VerifyAccess()`；`:68` `dispatcher.InvokeAsync(... DispatchRemoteAsync)`）。
3. `事实` 注册表组成：`MainViewModel.Commands.cs:75-97`（`ViewCommands.Sidebar`、`BottomSendViewCommand`、`DisplaySettingCommands`、按需 `SerialSnapshotCommands`、按需 `LogPageCommands`），**四条串口查询与四个动作候选均不在其中**；`:101/:104` GUI 自身的开关也复用同一注册表。
4. `事实` 远程可达性：`DuCom.Control/Commands.cs:66`（只有 `ReadOnly`/`ViewState` 暴露）、`:86`（`LocalOnly` 返回 `PERMISSION_DENIED`）。
5. `事实` 会改 GUI 状态的是 `view.*`（`ViewState`）与日志授权撤销（`MainViewModel.LogAccess.cs:16-31,63-90`：10 分钟、单会话、句柄随机 24 字节、`RuntimeGeneration` 变化即失效）。
6. `事实` 当前 CLI 帮助（本轮实跑）只有 `commands list`、`view *`、`settings * get`、`serial list/status`、`session list/status`、`log tail/next`，**无 open/close/send/写操作**。

> 结论：CLI 现有能力是"读快照 + 改视图开关 + 读日志（需另授权）"，没有任何一条路径能开关端口或发送数据。

## 3. 四类动作输入模型 → 生产事实来源

|输入字段（候选）|现有生产来源|现状|预检用途|结论|
|---|---|---|---|---|
|`Target.Port`|`_discoveredPorts`（`SessionWorkspaceViewModel.cs:52,435`）、`SerialSnapshotCommands.TryParsePort`（`:321`）|存在|合法性 + 规范化|可直接复用解析规则，但需在 Dispatcher 上取|
|`Target.Pane`（可空）|`SessionViewModel.IsInRightPane`（`Connection.cs:36-37`）|存在但属会话属性，非请求参数|显式目标|GUI 无"显式 pane"入口，必须新增参数|
|`DeviceIdentity`|`PortItemViewModel.DeviceInstanceId`（`:34`）、发现详情（`MainViewModel.PortDiscovery.cs:195`）|仅展示/日志，未参与打开|身份绑定|`BLOCKED`：需要"已确认身份"契约，虚拟端口可能为空|
|`DeviceGeneration`|无|**不存在**|区分同端口换设备|`BLOCKED`：需新增单调代次|
|`SessionGeneration`|`RuntimeGeneration`（`SerialSession.Taps.cs:37`，`Guid?`）|存在（Guid）|区分同端口同侧换会话|类型需架构决策（见 2.9）|
|`RequestId` + `State`|无（`Request` 只有 `RequestId`，`Commands.cs:7-9`，写入类未注册）|**不存在**|防重放/未知结果|`BLOCKED`：需进程内有界账本，且不得落盘|
|`LeaseOwnership`|`CanUse`（`SerialLeaseCoordinator.cs:26-29`）+ `SnapshotHeldPorts`（`:14-24`）|只有"我能不能用"与"是否被持有"|区分 owner/held/unknown|`BLOCKED`：需宿主显式给出所有权|
|`IsVisible`|`MainViewModel.SerialSnapshot.cs:26-28`（确认 + 未隐藏 + 合法名）|存在|隐藏端口与缺失不可区分|可直接复用同一判定|
|`IsOpen` / `IsBusy`|`SessionViewModel.Connection.cs:15-19`|存在|状态拒绝|可直接复用，但 busy≠发送互斥|
|`Now`|无统一注入（`LogAccess` 用 `TimeProvider`，`LogAccess.cs:63`）|局部存在|授权过期边界|建议统一注入时钟，不用 `DateTimeOffset.UtcNow`|
|`BaudRate`|`SerialPortSettings`/`SessionViewModel.BaudRate`|存在|1..4000000 校验|可直接复用，1500000 属范围内|
|发送文本/HEX|`SessionViewModel.SendText`（`Sending.cs:13-14`）|存在（含转义开关）|编码字节数|**转义开关不进入预检**（预检不展开转义）|

## 4. 候选模型的判定顺序与稳定码（实现事实）

顺序不可交换：前者拒绝时后者零读取。

|阶段|检查|码|证据（测试）|
|---|---|---|---|
|P1 结构|请求标识空/超 64；pane 缺失或未定义；端口不合语法（复用 `TryParsePort`）；身份空/超 256；代次 <1；请求状态枚举未定义|`INVALID_ARGUMENT`|`StructuralValidationRejectsMalformedPorts/…Pane/…EnvelopeFacts`|
|P2 授权|无授权、非 Write 范围、已撤销、`now >= ExpiresAt`、动作不在集合、端口/pane/身份/设备代次/会话代次不匹配|`PERMISSION_DENIED`（单一码）|`SerialActionPolicyTests` 7 项 + `EveryAuthorizationFailureUsesTheSameCode`|
|P3 重放|在途 → `REQUEST_IN_FLIGHT`；已执行 → `DUPLICATE_REQUEST`；结果未知 → `RESULT_UNKNOWN`（三者均 `RetryPermitted=false`）|—|`…RejectsReplayed…`|
|P4 动作内容|波特率越界；模式与入口不符/未定义；换行策略未定义；文本为空/超 16384 UTF-16 单元/非法代理项；HEX 为空/奇数/非法字符；编码后（含换行）> 4096 字节|`INVALID_BAUD_RATE`、`INVALID_MODE`、`INVALID_NEWLINE`、`INPUT_TOO_LONG`、`INVALID_TEXT`、`INVALID_HEX`、`PAYLOAD_EMPTY`、`PAYLOAD_TOO_LARGE`|编码边界 26 项|
|P5 环境|端口缺失/隐藏/记录冲突 → `PORT_NOT_FOUND`/`DEVICE_MISMATCH`；代次变化 → `DEVICE_GENERATION_CHANGED`；重复会话 → `AMBIGUOUS_SESSION`；无会话 → `SESSION_NOT_FOUND`；未打开 → `SESSION_NOT_OPEN`；已打开（open）→ `SESSION_ALREADY_OPEN`；会话绑定不符 → `DEVICE_MISMATCH`/`DEVICE_GENERATION_CHANGED`/`SESSION_GENERATION_CHANGED`；租约 → `PORT_LEASED`/`LEASE_UNKNOWN`；忙碌 → `SESSION_BUSY`|—|环境类 20 项|

设计要点（均有测试固化）：

- 授权拒绝只用一个码，避免用错误码探测授权状态；P2 先于 P4，因此"未授权 + 非法 HEX/非法模式"返回 `PERMISSION_DENIED`（证明未读发送字段）。
- 隐藏端口与不存在端口同码；重复且冲突的设备记录不猜（`DEVICE_MISMATCH`）；租约缺失/冲突一律 `LEASE_UNKNOWN`，绝不从 `IsBusy` 反推。
- 重放判据先于环境判据：状态变化（如端口被关闭）**不得**把未知结果变成可重发。
- 结果只含 `action/code/canProceed/retryPermitted/evaluatedAt/target/mode/payloadBytes`，成功才回显规范端口名与 pane；不含正文、身份、请求标识、异常（`ResultDoesNotEchoThePayloadTheIdentityOrTheRequestId`、`ResultShapeIsLimitedToTheDocumentedFields`）。

## 5. 预检结束到实际执行之间的竞态

|窗口|触发|后果|现有缓解|接线要求|
|---|---|---|---|---|
|W1 发现刷新|`HandleDiscoveredPorts`（`SessionWorkspaceViewModel.cs:435`）在预检与执行之间替换 `_discoveredPorts`|端口消失或被复用|`OpenPortAsync:199` 重建后再查一次|执行前在同一 Dispatcher 轮次复核身份与代次|
|W2 端口被插件租用|`Acquire`（`SerialLeaseCoordinator.cs:31`）|预检时 Free，执行时被占|`Demand()`（`LeaseAwareWorkspaceSession.cs:43`）抛异常|执行必须重新取租约事实，失败返回 `PORT_LEASED`，不得重试|
|W3 设备移除|`:439-447` 关闭设备移除的会话|发送中会话被关闭，写入可能部分完成|`MarkDeviceRemoved`/`IsAvailable`|把该情况映射为"结果未知"，禁止重发|
|W4 双栏同端口|`AssignRightPaneAsync:388-391` 复用同一会话|pane 归属在执行时被改|pane 为会话属性|执行前复核 pane，变化即拒绝|
|W5 授权过期|`LogAccess.cs:77`（10 分钟）式过期|预检通过后授权失效|每次读取都 `CheckGrant`|执行前整体复核，且不因过期而丢弃"已写"事实|
|W6 取消/超时|`SerialSession.cs:218` 写入中取消|字节可能已交给驱动|无|终态必须允许 `RESULT_UNKNOWN`，客户端超时不得重放|
|W7 日志写入失败|`SerialSession.cs:230-235` 抛 `IOException`|调用方以为失败，实际已发送|无|区分"传输失败"与"记录失败"，后者不得触发重发|
|W8 并发发送|GUI + 命令组 + 浮动窗口同时发|字节交错或排队|`_operationLock`（`:200`）仅串行化|执行需独占请求标识，禁止两个请求并行写同一会话|

`推测`：`WriteAsync` 完成只代表交给驱动，不代表线上发送完成；因此任何"已发送"结论都需要设备侧证据，不能由预检或返回值推出。

## 6. 正式接线必须先解决的条件

|编号|条件|状态|说明与建议|
|---|---|---|---|
|C1|独立写授权|`BLOCKED`|现有 `--enable-control`/`--allow-serial-read` 只覆盖只读查询；写入必须**另一个显式开关 + 每次操作的目标绑定授权**，参照 `SessionLogGrant`（`DuCom/src/DuCom/ViewModels/MainViewModel.LogAccess.cs:63-90`）但需：更短 TTL、动作集合、设备身份与代次绑定、撤销即失效、句柄不进历史/剪贴板可清理。|
|C2|设备身份与设备代次|`BLOCKED`|生产无设备代次；身份仅展示用且虚拟端口可能缺失。需新的发现契约（Core/发现层），本单不得修改。|
|C3|会话代次类型|`BLOCKED`（决策）|沿用 `RuntimeGeneration`（`Guid?`）或新增单调计数；不得把 `Guid` 强转 `int`。|
|C4|租约所有权|`BLOCKED`|`CanUse` 依赖 `AsyncLocal`（`SerialLeaseCoordinator.cs:11,26-29`），CLI 线程无所有者上下文。执行必须在 `RunAsOwnerAsync` 内进行，或显式声明"非所有者"→ `PORT_LEASED`。|
|C5|异步终态|`BLOCKED`|打开/发送可超过命令管道 3s/5s 预算（Plan ADR-02）；需 `AsyncQuery` + 终态枚举（`Succeeded/Failed/Unknown/Cancelled`），未知不得重放。|
|C6|请求账本|`BLOCKED`|需进程内、有界、随进程退出清空的 `RequestId → 终态` 表；不得落盘（本单禁止新增持久化），不得凭请求标识授权。|
|C7|线程与快照|建议|预检与执行同处 Dispatcher（现状 `CompositionRoot.cs:68`）；快照复用 `SerialSnapshotCommands.MaximumRecords=256` 与 `SNAPSHOT_TOO_LARGE` 语义（`:48,253-257`）。|
|C8|副作用隔离|建议|执行不得改写 `SelectedPort/SelectedSession`（`SessionWorkspaceViewModel.cs:232,253`）、不得移动 pane、不得自动写发送历史；如需记录须显式选项。|
|C9|隐私|建议|响应只回稳定码 + 字节数；日志沿用现有"只记端口不记正文"习惯（`SessionWorkspaceViewModel.cs:305,311`）；不返回设备实例路径。|
|C10|跨入口一致性|建议|GUI 三条发送路径（工作区/浮动窗口/命令组）应在接线后统一到"预检 → 执行"，否则校验只覆盖其中一条。|
|C11|编码一致性|`BLOCKED`（决策）|会话编码可配置：`DuCom.Core/Ports/SerialPortSettings.cs:16`（字段）、`:21-32`（默认 `UTF-8`），发送时 `SerialSession.cs:209` 用 `Encoding.GetEncoding(_settings.EncodingName)`，GB2312/GBK 经 `DuCom.Core/EncodingRegistration.cs:19` 注册。本候选按工单要求以**严格 UTF-8** 计数（中文 3 字节；GB2312 下为 2 字节），4096 字节上限必须按**实际会话编码**核算，否则预检字节数与真实写入不一致。|

## 7. 未验证与风险

- 未验证：真实串口、真实授权句柄、桌面联动、CLI 端到端、性能与并发压力、设备身份与代次的真实来源。
- 风险：`推测` 虚拟端口/无序列号设备的身份可能为空，导致预检在真实环境只能退化为"端口名绑定"；`推测` `Guid?` 代次在"断开→自动重连"时变化，可能使长授权频繁失效（需实测）。
- 风险：`IsBusy` 不覆盖发送（2.15 第 3 条），若接线把 `SESSION_BUSY` 当发送互斥量会产生错误的安全感。
- 风险：`SerialSession.cs:230-235` 的"已写但报失败"路径若被上层当作可重试失败，将造成重复写入。
- 风险：`推测` 若目标会话使用 GB2312/GBK，UTF-8 预检字节数会系统性偏高（中文 3 vs 2），可能出现"预检拒绝但实际可发"或反之（C11）。

## 8. 建议架构师重点审查

1. 判定顺序（P2 先于 P4，P3 先于 P5）是否与未来 IPC 契约一致；是否接受授权拒绝不可区分。
2. `PERMISSION_DENIED` 单一码是否满足审计需求（否则需独立审计通道，而不是细化错误码）。
3. 会话代次类型决策（`Guid?` vs 单调计数）与"关闭→重开"语义（2.9）。
4. `HeldByCaller` 的取得方式（`RunAsOwnerAsync` 边界）是否会与插件恢复路径（`DuComPluginHostEnvironment.cs:122`）冲突。
5. 结果未知终态与"禁止自动重试"如何在下单中变成可验收断言。
6. 是否需要把 `PAYLOAD_EMPTY`（正文为空）与"仅发送换行"拆分——当前行为与 GUI 一致（`SessionViewModel.Sending.cs:37` 空串不发）。
7. 发送历史与选中端口副作用是否允许由 CLI 触发（C8）。
