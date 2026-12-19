# 完整 CLI 控制支持 · 实现记录（2026-12-19）

- 起点：`main` / `57dca50`，当前工作区有本次未提交改动；未切换分支、未提交、未推送。
- 范围：在用户明确确认“一次性全量实现”“沿用 v1 加宽开关”“独立 Job 生命周期”“固件类纳入受控 Job、测试只用模拟”后，扩展本机控制管道和 `ducomctl`。
- 审核状态：实现与无硬件测试完成，等待独立复验；**未在真实串口、真实蓝讯工具、真实设备或 BES 固件上下文中执行**。

## 1. 启动开关与访问级别

```text
DuCom.exe --enable-control [--allow-serial-read] [--enable-write]
```

- 默认（无参数）仍不启动任何控制管道。
- `--enable-control`：开启本机当前用户命名管道，并暴露只读查询和全局视图开关。
- `--allow-serial-read`：在开启控制的前提下暴露缓存串口/会话查询及日志文件查询。
- `--enable-write`：在开启控制的前提下开启所有写命令、异步短命令和后台 Job，并同时启用串口缓存查询及由 CLI 发起的 RX 日志授权（`log.acquire`）。没有单独再要求 `--allow-serial-read`。
- `App.StartupArguments.cs` 保留旧 `ResolveControlAccess` 结果供兼容测试，新增 `ResolveControlOptions` 返回 `Enabled / SerialRead / EnableWrite`。
- 命令访问级别扩展为 `LocalOnly / ReadOnly / ViewState / Write`。`Write` 命令在无 `--enable-write` 时既不出现在 `commands list --details`，也会被 `DispatchRemoteAsync` 以 `PERMISSION_DENIED` 拒绝；`Dispatch` 本地入口保持宿主内部可用。
- 保留原 `MainViewModel.CreateControlRegistry(...)` 旧工厂的只读/兼容语义（现有测试继续通过）；生产宿主通过 `ConfigureFullControl` + `CreateFullControlRegistry` 使用完整目录。开启写模式且无 GUI 日志授权时，`commands.list --details` 暴露 **130** 条（含 `commands.list`）；GUI 或 `log.acquire` 授权有效后额外追加 `log.tail`、`log.next` 共 132 条。

## 2. 协议与 Job 生命周期

- 协议仍为 v1 命名管道：`DuCom.Control.v1.<PID>`，`PipeOptions.CurrentUserOnly`，4 字节小端长度前缀 + UTF-8 JSON，单帧上限 65536 字节；连接 1.5s、服务总预算 3s、命令执行预算 2s、客户端请求预算 5s。
- `DuCom.Control/Commands.cs` 新增 `AsyncCommand`（可直接返回结果的短异步写命令），保留原 `AsyncQuery` 兼容。
- 新增 `DuCom.Control/Jobs.cs`：
  - 状态：`Queued / Running / Cancelling / Succeeded / Failed / Cancelled / TimedOut / OutcomeUnknown`。
  - `JobManager` 进程内内存表，默认上限 256 条，只淘汰已终态条目；不持久化、不复用旧任务。
  - 终态稳定，不因迟到事件翻转；协作者必须通过 `CancellationToken` 观察取消。取消是请求，不保证已发生副作用被撤回。
  - 写任务超时或异常映射为 `OutcomeUnknown` / `RESULT_UNKNOWN`；只读任务超时为 `TimedOut` / `OPERATION_TIMEOUT`。所有任务均不自动重试、不自动重放。
  - 命令：`job.list`（ReadOnly）、`job.status <id>`（ReadOnly）、`job.cancel <id>`（Write）。Job ID 为 32 位十六进制字符串；未知 ID 返回 `JOB_NOT_FOUND`。
  - 宿主退出时 `MainViewModel.DisposeAsync` 调用 `CancelAll()` 请求取消活动任务。
- 耗时操作通过 `jobId` 异步返回，调用方轮询 `job.status`；`serial.open/close/configure/send`、`group.delete/stop/send`、`ab.inspect` 等短异步命令直接返回结果，并参与 2s 命令预算；超时不自动重发。

## 3. 命令目录（按业务域）

### 基础、视图与设置

- 既有：`commands.list [--details]`、`view.sidebar|bottom-send|line-numbers|current-line|spaces|tabs get|on|off`、`settings.word-wrap|control-characters|font-size|pause-wheel|pause-focus|pause-hint get`。
- 设置：`settings.list`、`settings.get <key>`、`settings.set <key> <value>`、`settings.reset <all|general|transport|receive-log|send|appearance>`、`settings.baud-add <rate>`、`settings.baud-remove <rate>`、`settings.baud-reset`。
- 外观：`appearance.theme <system|light|dark>`、`appearance.language <zh-CN|en-US>`、`appearance.skin <mica|acrylic|solid>`。
- 配置：`config.export <path>`、`config.import <path>`。
- 设置键白名单（共 56 项 + theme/language）覆盖常规、显示、传输默认、接收/日志、发送默认、端口过滤与工具设置；值均经显式解析和非反射 setter 校验。读写立即触发既有持久化链。

### 端口、串口与会话

- 设备开关（`--allow-serial-read` 或 `--enable-write`）：既有 `serial.list/status`、`session.list/status`。
- 端口：`port.hide COMn`、`port.show COMn`、`port.visibility visible|all`、`port.restore-hidden`、`port.sort name-asc|name-desc|connected-first`、`port.filter serial|virtual on|off`、`port.refresh`。
- 写命令（`--enable-write`）：`serial.open COMn`、`serial.close COMn [left|right]`、`serial.configure COMn [left|right] key=value...`、`serial.send COMn [left|right] <str|hex> <payload> [newline]`、`serial.loop COMn [left|right] <str|hex> <payload> [newline] [intervalMs] [count]`。
  - `serial.configure` 支持 `baud`、`data-bits`、`stop-bits`、`parity`、`handshake`、`encoding`、`dtr`、`rts`、`discard-null`、`reply-on-new-line`，以及会话偏好 `auto-reconnect`、`receive-mode`、`timestamp`、`logging`、`follow-end`、`filter`、`send-mode`、`newline`、`bottom-send`。
  - 发送复用 `SendPayloadEncoder` 规则：输入最多 16384 UTF-16 单元、有效载荷最多 4096 字节、非空、严格文本/完整 HEX、新行策略 `none|cr|lf|crlf`。参数或超限错误使用稳定代码。
  - `serial.open` 不把 UI 选中项当目标；仅在确认且可见端口中解析；`serial.loop` 为无限/有限循环发送 Job，取消停止后续发送，发送中途失败返回 `PARTIAL_SEND`。
- 会话：`session.close COMn [left|right]`、`session.select COMn [left|right]`、`session.pane COMn <left|right>`。

### 日志与文件

- `log.clear COMn [left|right]`。
- `log.save COMn [left|right] <text|hex|binary> <path>`（写文件 Job，逐行检查取消 token）。
- `log.open <path>`（仅打开已存在本地文件，使用系统默认关联）。
- `log.acquire COMn [left|right]`（仅 `--enable-write`）：为显式当前会话签发单份 10 分钟 RX 授权句柄；同一时间只允许一份授权；清屏、关闭会话、目标隐藏/代次变化、撤销或过期后失效。
- 既有 `log.tail <handle> <limit>`、`log.next <handle> <cursor> <limit>`；CLI 另有客户端流式辅助 `log follow <handle> <limit> [intervalMs]`，按行输出完整 Reply JSON（NDJSON），Ctrl+C 退出。句柄使用 `-` 时从标准输入读取一行。

### 命令组、快捷键与工具

- 命令组：`group.list`、`group.get <groupId>`、`group.status`、`group.create <name>`、`group.rename <groupId> <name>`、`group.delete <groupId>`、`group.command-add <groupId> <name> <payload> [str|hex] [newline] [delayMs] [expectedResult] [timeoutMs]`、`group.command-delete <groupId> <commandId>`、`group.export <groupId> <path>`、`group.import <path>`、`group.targets clear|set COMn...`、`group.run <groupId>`（Job，循环运行直到停止/取消）、`group.stop`、`group.send COMn [left|right] <groupId> <commandId>`、`group.select COMn [left|right] <groupId>`。
- 快捷键：`shortcut.list`、`shortcut.set <actionId> <gesture|->`、`shortcut.enable <actionId> on|off`、`shortcut.reset <actionId>`、`shortcut.reset-all`；保存失败回滚，冲突返回 `SHORTCUT_CONFLICT`。
- 历史：`history.list [query]`、`history.use COMn [left|right] <entry>`、`history.delete <entry>`、`history.clear`。
- Telnet：`telnet.status`、`telnet.start [password]`（密码可用 `-` 从 stdin 读取）、`telnet.stop`、`telnet.bind COMn`、`telnet.unbind`；沿用现有本地/远程与认证校验。
- 监控：`monitor.rules-list`、`monitor.clear`、`monitor.reload`、`monitor.rules-reset`、`monitor.export <csv|plot> <path>`（Job）。
- 看门狗：`watchdog.list`（有界摘要）、`watchdog.export <path>`（Job）、`watchdog.import <path>`、`watchdog.reset`。
- com0com 虚拟串口：`virtual.status`、`virtual.list`（Job）、`virtual.install <portA> <portB> [key=value...]`（Job）、`virtual.remove <pairNumber>`（Job）、`virtual.configure <pairNumber> key=value...`（Job）；只使用既有可信 `setupc.exe` 发现/保存路径和既有白名单动词/选项。

### 插件与 BES 公开入口

- `plugin.list`、`plugin.menus`、`plugin.pending`。
- `plugin.enable/disable/restart/retry/uninstall/install/enable-all/disable-all/restore-embedded/invoke`（均为 Job）；`plugin.open <pluginId>`（短异步打开已发布工具页）；`plugin.apply-restart`（返回受理后延迟执行既有应用重启流程）。
- `plugin.invoke <pluginId> <commandId> [key=value...]`：只调用已激活且已发布激活记录的插件公共命令协议（`InvokeCommandAsync` / `NotifyPriorityCommandAsync`），不引入宿主动态反射或任意方法暴露；结果表示插件协议已接受/完成响应，不等同于插件内部异步任务的最终业务成功。
- BES 私有插件不新增宿主私有接口，通过其公开插件菜单/命令（`plugin.menus` 查询、`plugin.invoke` 受控 Job 调用）纳入 CLI；首次启动默认信任逻辑保持不变。

### 蓝讯（AB）工具链与固件受控 Job

- 项目/状态：`ab.status`、`ab.project-open <projectPath> [target]`、`ab.project-close`、`ab.project-select <target>`、`ab.project-remark <remark|->`、`ab.configure flash=on|off [restore=on|off] [remember=on|off]`、`ab.recover`（Job）。
- 离线预检与模拟：`ab.inspect <projectPath> <target>`（只读文件预检，256 KiB 上限）、`ab.sim-start`、`ab.sim-status`、`ab.sim-review approve|reject`、`ab.sim-cancel`、`ab.sim-confirm-cancel`、`ab.sim-complete`；全部复用既有 `AbProjectInspection` / `AbBuildDecision` / `AbSimulationCoordinator`，结果始终标记 `simulationOnly=true`，不推断下载。
- 受控执行 Job：`ab.build <projectPath> <target> <build|rebuild>`、`ab.flash <projectPath> <target> <flash|rebuild-flash|only> COMn`、`ab.flash-file <firmwarePath> COMn [erase:on|off]`。任务在 WPF Dispatcher 进入既有 `RunAbAsync` 流程；取消 Job 会向上游 RunAbAsync 的停止令牌发出取消请求；不自动重试；超时/未知记为 `OutcomeUnknown`。真实编译/下载/烧录**未在本轮测试执行**，生产入口仍只使用已配置的可信 Code::Blocks/Downloader 路径，CLI 不允许传入任意可执行程序路径。
- 配置管理：`ab.config-list <projectPath>`、`ab.config-get <projectPath> <settingName> [key]`、`ab.config-set <projectPath> <settingName> key=value...`、`ab.config-select <projectPath> <settingName>`；复用 `AbSettingSelection/Document/Schema`，敏感键（secret/password/token/_key/密钥）掩码且 CLI 拒绝写入。

## 4. 修改文件

- 协议与客户端：`DuCom/src/DuCom.Control/Commands.cs`、`DuCom/src/DuCom.Control/Jobs.cs`、`DuCom/src/DuCom.Cli/Program.cs`。
- 宿主接线：`DuCom/src/DuCom/App.StartupArguments.cs`、`App.xaml.cs`、`CompositionRoot.cs`、`ViewModels/MainViewModel.cs`、`MainViewModel.Commands.cs`、`MainViewModel.LogAccess.cs`、`SessionWorkspaceViewModel.cs`、`MainViewModel.AbStation.cs`、`MainViewModel.ConfigurationSnapshot.cs`、`MainViewModel.Appearance.cs`、`ViewModels/LogPageBudget.cs`、`ViewModels/ShortcutsSettingsViewModel.cs`。
- 新增命令实现：`ViewModels/MainViewModel.ControlHost.cs`、`ControlSettings.cs`、`ControlPorts.cs`、`ControlSerial.cs`、`ControlLogFiles.cs`、`ControlGroups.cs`、`ControlPlugins.cs`、`ControlFirmware.cs`、`ControlTools.cs`。
- 测试：`tests/DuCom.App.Tests/FullControlJobTests.cs`、`FullControlRegistryTests.cs`、`FullControlSerialTests.cs`、`WpfTestDispatcher.cs`。
- 文档：本文件。

## 5. 验证证据（无硬件）

- Release 构建：`dotnet build DuCom/DuCom.slnx -c Release --no-restore`，0 警告、0 错误。
- 新增专项：
  - `FullControlJobTests`：写入开关隐藏/拒绝、AsyncCommand 取消、Job 成功/失败/取消/超时/未知/有界淘汰、Job 命令权限、启动开关组合，9/9 通过。
  - `FullControlRegistryTests`：完整目录恰好 130 条唯一命令、写模式关闭时无 Write/无设备命令、设置读写/持久化、配置导入导出、命令组增删导入导出、插件宿主缺失错误、`port.refresh`、`ab.inspect`、`ab.sim-*` 全流程，3/3 通过。
  - `FullControlSerialTests`：通过完整注册表以假会话验证 `serial.open/configure/send/loop`、Job 轮询、`log.acquire/tail`、句柄拒绝、`log.clear` 撤销、`serial.close`、`session.close`，1/1 通过。
- 回归：完整 App.Tests 1059/1059（原 1046 + 新增 13），Core.Tests 835/835，均 0 失败、0 跳过。
- CLI 手验：`--help` 退出 0；无宿主 PID 返回 `HOST_UNAVAILABLE`、退出 3；非法本地参数返回 `INVALID_ARGUMENT`、退出 2。
- 未测项：真实串口打开/收发、真实硬件日志内容、真实蓝讯编译/下载、真实 BES 固件、真实 setupc/Telnet 外部交互、桌面 GUI 联动与性能门禁。所有 Job 场景只在内存/假会话/模拟器上验证，不代表硬件签收。

## 6. 仍属 UI 专用的交互与边界

- 纯窗口/控件交互：标题栏最小化/最大化、拖动分隔条、右键菜单/复制粘贴 UI 绑定、浮动发送窗/日志过滤窗/分析器/协议解码器/变量曲线窗口的交互式视图与列显示/字段选择。
- 系统对话框驱动的配置流程：文件选择/保存对话框、关于/反馈/更新提示、文档链接、恢复出厂确认对话框（对应无对话框等价能力通过显式命令/路径提供）。
- 日志分析器的静态/实时交互式规则编辑与结果网格、协议解码器窗口的交互式帧详情，以及变量曲线窗口的交互式缩放/显隐；原始能力的无 UI 入口仍以 `monitor.*`、`log.*`、文件导出为主。
- 插件私有页面内部交互仍由插件声明式 UI 协议提供；宿主 CLI 只开放公开插件命令调用和打开已发布默认工具页，不反射插件内部实现。
- 上述边界不影响串口/会话/设置/文件/配置/命令组/快捷键/插件管理/AB 配置与受控 Job 等主业务能力通过 CLI 使用。
