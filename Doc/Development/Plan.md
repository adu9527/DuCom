# DuCom P0–P5 · 设计与验收计划

基线 main 437c244，2026-12-14。仓库根 AGENTS.md 管权限；同目录 Tasks.md 是交接工单。当前是开发样板，不是 P1/P2 全量完成。产品负责人决定硬件操作与发布，GPT-6.3-astra 负责公共设计、关键实现与独立验收，DeepSeek V4.1 Flash 只执行明确授权的工单。先串行跑 D01，按一次验收通过率、返工轮次和实耗决定是否扩大任务；倍率不是质量或总成本证明。

## 源码审计和决策

| 证据（相对 DuCom/） | 决策与约束 |
|---|---|
| src/DuCom/CompositionRoot.cs 只创建一套 SerialLeaseCoordinator，用 LeaseAwareWorkspaceSession 包装 SerialWorkspaceSession | 保留唯一宿主。CLI 不引用 WPF、Core、SDK，不自行开串口。高频 RawTaps/DisplayTaps 不走控制管道。 |
| src/DuCom/ViewModels/MainViewModel.Commands.cs 中 OpenAsync 依赖 SelectedPort、发现列表和 Workspace | 不能把选中项当外部目标。将来 serial.open 需要显式端口、重查设备、复用租约、返回真实结果。禁止为自动化改变用户选中项。 |
| Services/Plugins/PluginCommandRouter.cs 从 FormRoot 取参并丢弃异步结果 | 不将此 UI 入口当最终成功。后续提供独立显式参数、等待完成、权限和结果语义；不开放任意插件反射。 |
| 私有 BES 0.1.9 已有 Domain、Plugin、Runner；BesDownloadPlugin 在申请租约时区分产线与恢复标志，释放时使用独立取消语义 | 保留原实现。DuComPluginHostEnvironment 只在原会话打开且身份一致等条件满足时恢复。脚本 prepare-bundled-bes.ps1 保持私有资源嵌入；别把私有源码放入公开 worktree。 |
| App.StartupArguments.cs、App.xaml.cs、CompositionRoot.cs | 仅 --enable-control 显式开启；不自动启动第二个宿主。GUI 退出取消监听。原插件管道和控制管道必须隔离。 |

### ADR-01：最小纵向实现

`MainViewModel.ToggleSidebarCommand` 与 CLI 都在 WPF Dispatcher 进入同一 ControlCommands。`DuCom.Control` 是独立无 WPF 引用的协议和短命令库（命名空间 DuCom.Automation，避免和 WPF Control 撞名）。注册时报重复 ID；只开放 commands.list 和 view.sidebar。先不拆更多程序集。后续异步任务需要独立取消、进度与终态，不要用 .Result / Wait 或在 UI 线程编译。

### ADR-02：进程间约定（v1 试行）

`ducomctl --pid <正整数> <组> <动作> [参数...]`，默认 JSON。例：`commands list`、`view sidebar get|on|off`。连接本机 DuCom.Control.v1.{PID}，CurrentUserOnly；单连接一次请求，4 字节小端长度 + UTF-8 JSON，1–65536 字节，连接 1.5s、服务处理预算 3s、客户端总预算 5s。请求 schemaVersion=1、requestId=非空 GUID、command=区分大小写的组.动作、arguments=字符串数组。响应回显版本、请求标识和命令，含 success、code、data。退出 0 成功、2 参数或业务拒绝、3 传输失败。CLI 本地语法错误没有请求，最小输出 success/code。超时是结果未知，不允许自动重放写入。PID 用于路由，不是身份认证；同用户其他进程仍可访问，不能据此授权烧录。敏感操作开放前必须审查服务器进程身份、授权、目标绑定、重放及审计。

### ADR-03：工具链与串口

全局工具位置与工程配置分开：Code::Blocks、Downloader 路径只配置一次；profile 保存工程文件、target、固件相对路径、设备身份和恢复策略。使用可信可执行文件与参数数组；命令行不能指定任意程序。编译前检查工程钩子，未知联动拒绝“仅编译”。任务顺序：确认目标、确认原状态、暂停发送、取得租约并交出串口、原厂工具执行、验证本次结果与释放、确认设备、按原状态恢复。若编译能触发下载，在构建前就要完成授权和让渡。失败与取消也要清理；超时不强杀、不重试、不把丢失日志当成功。

## 里程碑和放行条件

|阶段|状态与依赖|必须提交的证据|
|---|---|---|
|P0 蓝讯|仅静态核查；实机待用户授权|bt8970/app.cbp 的 Debug/riscv32-v3、postbuild.bat 的 xmaker -b download.xm、app.dcf、AutoStart 与多端口关联分别验证。隔离工程副本、断开硬件，先确认仅编译是否可能触发下载；再另约测试设备核对端口、原生控制、失败/取消/释放时间。任何未知保留人工确认，不逆向 DLL。|
|P1 统一命令|短命令样板已实现|GUI/CLI 同一处理器；重复 ID、非法参数、版本、幂等测试；后续补异步任务、权限与取消。|
|P2 CLI|仅样板；依赖 P1|补会话列表、状态、串口/日志/命令组。测试双实例隔离、非法帧、并发、无宿主、退出清理，写入前专审。|
|P3 工具链|待 P0 边界和 P1 异步接口|假进程覆盖路径空格、退出码、旧固件、取消、身份变化、原本关闭及旁路串口；禁用未受信路径。|
|P4 蓝讯|待 P0 与 P3|假日志先通过；真实设备另验。只接受本次端口“开始下载”后的对应终态；擦除完成、日志轮转或结果未知不报成功。无法全自动则明确半自动。|
|P5 全覆盖|可先盘点，迁移依赖 P2/P4|每项用户操作映射稳定 ID 和测试；文件对话框改显式路径，窗口命令标 UI 依赖；禁把控件数当覆盖率。BES 走已有权限与租约，不改插件。|

## 2026-12-14 首轮验证记录

Release 解决方案构建 0 错误、12 警告。App 180/180（含 3 条 ControlContractTests），Core 835/835，Plugins 411/442。另用 git archive 437c244 在隔离子目录跑插件项目，404/442，核对当前 31 个失败名称在基线均有出现；构建范围和路径不同，不代表根因相同。Worker 激活、Factory 数量、NativeHelper 取消三个代表性用例独立复测仍失败。A01 未放行。已验证 CLI 帮助、内存状态及真实管道往返，未手验桌面联动、硬件或性能。只交付预览，不正式发布。

## A01 / A03 第二轮（取代上述样板期同名约定）

- A01：NativeHelper 测试按当前配置定位，win-x86 测试程序自包含，九个测试显示通过。工厂包原先只跳过部署却仍然执行选择和清理，且误把普通工厂包当成 BES 例外；现在仅当用户选择自己安装的 BES 时跳过整条启动部署链。工厂与 BES 专项 23/23。Worker 重建自包含宿主后仍在认证前退出 0x5，运行环境拦截测试，未经授权不得重试或放宽隔离；正式发布仍阻塞。不存在全量插件通过结论。
- A03：ID 仅 `group.action`，各段 1–48 字符，小写 ASCII 字母开头、后续小写字母/数字/单连字符，不以连字符结尾。CLI 用空格分开两段，操作是参数。`commands list` 保留 id/usage；`commands list --details` 增加 access/isAsync。读取设置返回 data.value，显示开关保持 data.visible。
- 同进程 Dispatch 保持 GUI 入口；IPC 只经 DispatchRemoteAsync。默认 LocalOnly 不列出且禁止外部执行；ReadOnly、ViewState 才可远程执行，元数据由宿主指定，不接受请求授权。ViewState 可能触发原设置持久化。CLI 连接后核实操作系统返回的服务端 PID；不等于签名校验或客户端认证，同用户进程仍可请求。因此本阶段不得添加文件、串口、插件执行、外部进程或烧录能力。
- 新增 AsyncQuery 仅处理短只读异步查询，首段从 Dispatcher 进入，必须尽快让出线程且遵守 token。客户端 5s，单连接 3s，执行预算最多 2s。取消不保证已启动的工作结束；同步阻塞不能强制中断，写操作超时不得自动重试。未提供长任务管理器。失败码包括 ASYNC_REQUIRED、CANCELLED、COMMAND_FAILED、PERMISSION_DENIED、OPERATION_TIMEOUT。禁止将本阶段视为 D04/D05 放行。
- Release 构建成功，App 216/216，Core 835/835。仅预览，仍需桌面、性能与完整插件验证。

## B02 验收与 B03 边界（2026-12-14）

B02 通过限定范围复验：十项映射复用现有属性、设置通知与公共工厂；四项视图可读写，六项设置只读。GUI 直接绑定原属性，并非全部入口均经过命令总线。Release 0 错误、10 条警告；专项 16/16（计入 App 232/232），Core 835/835。清单复算 351 个入口、120 组、138 个不同规划 ID，含一个待确认项；12 个现有业务 ID 不是 12 个完整 GUI 功能。插件全量、实机、桌面联动与性能未验。

B03 先以合成数据冻结查询结果与边界，绝不在主程序注册。A03 的同用户访问不能替代用户对设备列表和日志内容的授权。后续架构师审查：独立显式同意、禁用时既不发现也不可执行；快照只从 UI 已有缓存限量复制，不查询硬件，不泄露隐藏端口/设备标识或文件路径；忙、打开、租用和物理占用必须区分，未知不推断可用。通过后另行签发 D04 接线。日志内容需独立授权、按 UTF-8 限额、标记截断与游标，不在 B03 范围。

## A03.2 生产只读接线 · 2026-12-14（取代 B03 离线限制，仅限四条查询）

B03 原专项 72/72。补强最大响应测试：256 个九位 COM 号、全 right、两个 false 时 session.list 17808 字节；serial.list 6284 字节。接线后相关专项 81/81、App 310/310。Core 第一次 834/835，Telnet.ImmediateStopCannotClearDeferredAcceptLoopGeneration 单测及全量复跑通过 835/835，未修改 Telnet，偶发原因未确认。A01 仍阻塞正式发布。无真实串口、桌面交互或性能验收。

- 默认不启动 IPC。仅 `--enable-control` 保持原 12 个业务 ID 和 commands.list，不能发现或执行设备查询。`DuCom.exe --enable-control --allow-serial-read` 本进程额外允许同用户进程读四个 ID；完整退出（不是最小化到托盘）后失效。不要在不信任同用户程序的环境开启。无客户端身份白名单，无日志、开关端口或写入权限。
- `ducomctl --pid <PID> serial list`、`serial status COM3`、`session list`、`session status COM3 [left|right]`。从 Dispatcher 同步复制最近实时发现与界面筛选列表的交集，排除隐藏集合和隐藏项；未首次确认或设备变化尚未反映时结果可能为空或过时。无硬件主动刷新。端口/显示项/会话任一源超过 256 即拒绝。
- 只投影 Workspace 串口会话。leaseState 为本进程插件租约表事实，不是 CanUse，也不是 OS 可用性。无硬件测试覆盖授权、隐藏与临时缓存、模拟工作区、持有者上下文及命名管道。B04 仅模拟日志，D05 接线另审。

## A03.3 · 授权读取接收日志（2026-12-14，取代 B04 离线限制）

B04 78 项复跑通过后额外修正：撤销统一 PERMISSION_DENIED、代次变化统一 CURSOR_EXPIRED；对最后一页 truncated=false 多出的 1 字节补回归，不重复序列化全部数量的信封。接线后日志专项 81、App 391、Core 835 全通过。仅开发预览；A01 仍阻塞。串口旁路被动采样不代表桌面授权到 CLI 的硬件端到端测试。

1. 启动 DuCom.exe --enable-control（无需开放设备枚举）。选中可见且打开的会话，在文件菜单 CLI 日志授权中复制随机句柄并确认。以同一用户运行的进程若持有句柄即可读取该会话已有及新增未过滤 RX 文本，可能包含敏感数据，不自动脱敏。只在可信本机操作，建议句柄从标准输入传入，不写入历史或文件。剪贴板也应妥善清理。
2. `ducomctl --pid <PID> log tail - 20`，标准输入传一行句柄；`ducomctl --pid <PID> log next - <cursor> 20` 同理。1–100 段，完整 JSON ≤32768 字节。tail 空页无游标时重取 tail。增量只在最近 256 段/256 Ki 字符窗口内保证连续；窗口失去锚点、游标被淘汰时报 CURSOR_EXPIRED，不自动跳过。仅 RX，非磁盘、非原始字节，不保证看见全部过滤前历史。
3. 最多一份 10 分钟授权；再次点击菜单、退出、清屏、代次或目标失效时撤销或拒绝，后续请求重新检查。已返回的数据和在途响应不能追回。没有授权时不注册日志命令。程序未开放发送、开关端口、烧录。

## B05 / A03.4 第一段 · 固定协议查询（2026-12-14）

B05 离线 135 项经纠正后通过：包括插件 owner 在内的所有已持有租约均拒绝外部操作。RetryPermitted 不是执行许可，禁止重发。A03.4 仅接受单次人工确认的耳机协议/耳别查询。文件菜单由本地用户选中可见的 115200 8N1 蓝牙会话，确认后在端口门内重新检查设备项、会话代次、忙和租约，底层写前再核对真实 GUID 与配置，仅固定查询、不加换行。单次实例不可重放，5 秒接收预算，CRC/帧长/耳别/状态不匹配不报成功。回包没有事务号，不能区分同时到达的相同命令应答，测试时保持独占。未开放普通 CLI 发送或连接控制，B05 整数只标识本次局部快照，通用接线仍须独立设备代次、异步生命周期和幂等账本。A01 仍阻塞正式发布。

实测用 DuCom.Core 的 SerialPortTransport、SerialSession、RawTaps 和固定查询类，两端口一次查询，通过；非最终桌面点击或 CLI 实测。最终 App 533、Core 835 通过。日志、原始报文及用户表格不入库。

## A04.0 蓝讯开工边界

现在开始离线项目分析与模拟器，不等 138 项 CLI 全量迁移。B06 先交静态审查；下一步隔离副本断开硬件，由用户另行批准验证 Code::Blocks 后置钩子、xmaker、AutoStart 和输出新鲜度。未排除自动下载联动，不开放真实编译。下载接入另需任务授权、租约交出、端口身份与恢复、同任务成功证据；耳机 SPP 回包不能替代原厂下载验收。

## B06 / A04.1 / A03.4 第二段 · 2026-12-14

- 架构师复验 B06 原 99+67，补 Windows 保留设备名 5 项及非回溯宏匹配。A04.1 将明确指定的本地 UTF-8 .cbp 只读预检接入工具菜单。文件上限 256 KiB；仅无钩子、有输出、有效编译器为 riscv32-v3 时允许离线模拟，绝不据此启动编译。AbBuildPlan 绑定 GUID、代次、目标、相对输出，首个有效终态锁定；模拟成功额外要求匹配摘要及大小。界面只显示预检，不启动模拟进程或下载。
- A03.4 在已有固定查询路径新增真实发现代次、进程内 256 条操作账本；同端口在途互斥，未知结果不淘汰，同 ID 拒绝重复。已完成记录只保留有限窗口，重启不保留，不能当成通用写操作恰好一次保证。会话仍核验真实 GUID。未开放通用写入。8 项新架构测试，App 712、Core 835 通过；未点验 GUI、未访问设备/原厂工程或启动厂商工具。A01 仍阻塞正式发布。

## A04.2 · 2026-12-15 · 内存模拟与操作保护

- 单槽 AbSimulationCoordinator 在内存中持有一个计划，无进程、线程调度或硬件调用。仅合成输入；预检通过后仍等待明确复核，拒绝即终态。任务键绑定 ID、代次、大小写精确目标与相对输出，冻结构建前证据；只有模拟产物可被接受。新计划替换旧终态，不留历史。审批后运行预算以注入单调时钟计算，查询状态或处理事件时推进，无后台计时器。申请取消不等于取消完成，确认前完成为未知，达到截止点先超时，终态不翻转。
- 串口账本：未知结果锁定整个规范化端口，新 ID 同样拒绝；仅完成记录可淘汰。人工核销仅内部接口，须独立核实后指定操作 ID、端口并显式确认，关闭记录不代表已执行成功，不自动重试。新的一次性审批对象绑定账本实例、操作、会话、设备代次及侧别，6 秒过期；仅一份待用，撤销不等于撤回在途操作。尚未接入通用写入口。现有 GUI 固定查询若结果未知也会锁端口；暂无核销 UI，不能以重启替代核实。进程重启不保留账本，旧审批失效，不能保证跨进程去重。
- A04.3 建议（未授权）：以合成样例接入模拟状态展示与核销交互，区分未发送拒绝与发送后未知；核对重启策略、重复 ID 保留边界后再审执行权限。真实蓝讯编译、自动下载联动、串口写入、插件及性能验收仍需独立授权。

## 验收、交付和回退

1. 仓库根 `dotnet build DuCom/DuCom.slnx -c Release`；`dotnet test DuCom/DuCom.slnx -c Release --no-restore`。失败按用例名在相同 SDK、权限、目录条件下对照干净基线，不能以总数相同宣称无回归。新增失败阻断，既有失败单列、未解决不正式发布。
2. 手验：无参数启动应连不上；用 `DuCom.exe --enable-control` 启动后查 PID，执行 `ducomctl --pid <PID> commands list`；记录 sidebar get，分别 off/off/on，核对 GUI、Ctrl+B 后查询并恢复原状态。双实例只影响指定 PID，关闭后退出码 3。禁止测试真实烧录。回退：关闭后不带开关重启即停用外部接口。
3. 以同机同负载至少五轮中位数记录基线/候选，吞吐下降不超 5%、CPU 相对增加不超 5%、常驻内存与启动时间增加不超 10%，丢包与泄漏单列；没实测不能通过性能门禁。
4. 完整开发包：运行 `DuCom/scripts/publish-portable.ps1`，另执行 `dotnet publish DuCom/src/DuCom.Cli -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o DuCom/artifacts/control-cli`。主程序仍可单独使用，CLI 为可选配套，当前不随主程序自动更新。审核以 PASS / CHANGES REQUIRED / BLOCKED 标注，不自动上传。
