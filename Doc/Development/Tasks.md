# P0–P5 双模型工单队列

先读 AGENTS.md 和 Plan.md。未经用户指定不自动执行。D01 已复验。B01 代码通过、文档勘误进入 B02；A01 Worker 仍阻塞，A03 仅放行低风险显示和只读设置。B02 已复验。B03 及 A03.2 已完成代码与无硬件验收，四条查询按双开关注册。B04 经架构修正已复验，A03.3 已接入单会话授权 RX 查询。B05 已复验，A03.4 仅完成固定版本查询；B06 已通过限定范围复验，A04.1 工程预检与 A03.4 账本已接入。A04.2 已完成无硬件复验，后续等待明确指派。禁止设备或厂商程序操作。每次只做一个工单，不在不同会话同时改同一工作目录。所有路径相对仓库根。

## A04.2 · 已完成开发和无硬件复验 · 单人负责：GPT-6.3-astra

2026-12-15，基线 main 437c244 加交接改动。新增 AbSimulationCoordinator.cs、AbSimulationCoordinatorTests.cs、SerialOperationLedgerTests.cs，修改 SerialOperationLedger.cs；未改公共协议、原厂工具或插件。模拟调度专项 8/8；合并调度、账本、ArchitectureGate 专项 23/23；Release 构建 1 条已有 xUnit2031、0 错误，App 727/727、Core 835/835，均退出 0。git diff --check 通过。按原脚本生成 DuCom-A04.2-win-x64-preview.zip，含 BES 0.1.9；ZIP 校验和双程序逐字节比对通过。未测硬件、GUI、插件和真实编译下载。A04.3 仅建议，未启动。

从当前工作树串行接续。先核对 AGENTS.md、Plan.md、git status --short --branch -uall 和 HEAD，禁止切换分支、清理或覆盖已有改动。仅允许新增或修改 DuCom/src/DuCom/ViewModels/ 下 AbBuildPlan、AbSimulationCoordinator、SerialOperationLedger 及对应 App.Tests 测试、Plan.md 和本工单验收段。不同时启动其他写入者。

1. 在 A04.1 之上实现纯内存模拟调度：明确任务 ID、目标、代次、输出、人工复核决定、取消请求与确认分离、超时及迟到结果；注入假时钟和合成事件。只使用合成 XML、产物元数据和摘要。不能构造命令行或真实进程。结果必须始终为模拟，绝不能表示烧录成功。
2. 复核 A03.4 操作账本：容量耗尽、并发重复、进程重启的边界、未知结果人工核销设计与授权撤销；禁止用新 ID 自动重复同一未知操作。补充并发与容量测试。不得开放新的串口或 IPC 写入口。两个模块不互相依赖；遇阻记录原因继续独立项。
3. 先专项再 Release 构建、App 全量（基线 712）、Core 全量（835）、git diff --check 及未跟踪清单，保留首次失败。成功后生成含 BES 的 win-x64 预览版并校验 ZIP，不公开发布。总结文件、证据、剩余阻塞，止于本单。

无人值守禁止事项：任何真实 COM、客户工程、产测表、设备日志、厂商命令、下载/擦除、脚本钩子、插件测试、权限变更、Git 提交或推送。涉及真实执行、协议、依赖、额外路径必须先停下等待用户批准。

## B06 · 已验收 · 中科蓝讯工具链离线分析与模拟验收

先读 AGENTS.md、Plan.md 的 ADR-03、A04.0 和本节、DownloaderCases.md。检查 git status --short --branch -uall 和 git rev-parse --short HEAD，保留已有成果。只允许新建五个文件：`DuCom/src/DuCom/ViewModels/AbProjectInspection.cs`、`DuCom/src/DuCom/ViewModels/AbBuildDecision.cs`、`DuCom/tests/DuCom.App.Tests/AbProjectInspectionTests.cs`、`DuCom/tests/DuCom.App.Tests/AbBuildDecisionTests.cs`、`Doc/Development/AbToolchainReview.md`。不改已有文件，不接生产注册，不访问设备、日志、客户工程、协议表格、真实构建脚本、厂商软件、私有插件或 artifacts 中的诊断程序。不启动 GUI、编译器工程、下载器或任何外部进程（仅允许本单指定 DuCom 编译、测试、git 检查）。不打包、提交或发布。

A. 纯内存解析模拟 Code::Blocks .cbp XML，禁用 DTD、外部解析和文件读取，输入 ≤256 KiB UTF-8、目标 ≤64，拒绝重复/空白或缺失的目标、未知结构与不确定路径。仅显式选择，绝不猜 Debug。返回目标名、相对输出、工具链线索和前后钩子风险类别，不返回脚本正文或绝对路径。工程级与目标级都要检查。示例 bt8970、riscv32-v3、postbuild.bat、xmaker -b download.xm、AutoStart 仅合成字符串，不运行。未知或间接联动一律需人工核验；静态未发现风险不等于已证明安全。

B. 纯函数模拟构建结果：输入合成任务代次、目标、取消/超时、模拟退出码及构建前后产物元数据与摘要。区分拒绝、待确认、缺失、旧产物、构建失败、结果未知和仅模拟成功；同摘要/仅时间变化不得宣称新产物。终态不被迟到事件翻转，不能推断烧录成功。不要生成命令行、进程启动器或脚本，不自动重试。

C. 测试覆盖正常/缺失/重复目标、大小写与 XML 转义、超限、禁止外部实体、空格及中文路径、绝对/UNC/越界、工程与目标钩子、间接脚本、未知宏、旧二进制、失败后残留、超时取消与跨代次。文档写字段白名单、风险表、合成用例、A04.1 人工验证前置条件与未证实假设；不得宣称真实原厂测试通过。

D. 依次运行 `dotnet test DuCom/tests/DuCom.App.Tests -c Release --filter FullyQualifiedName~AbProjectInspection` 和 `dotnet test DuCom/tests/DuCom.App.Tests -c Release --filter FullyQualifiedName~AbBuildDecision`、`dotnet build DuCom/DuCom.slnx -c Release`、`dotnet test DuCom/tests/DuCom.App.Tests -c Release --no-build`、`dotnet test DuCom/tests/DuCom.Core.Tests -c Release --no-build`、`git diff --check`、`git status --short -uall`。基线 App533、Core835，不跑插件/硬件。越界项 BLOCKED，其余连续完成，最后一次报告本人五文件、证据、退出码、未测项和建议；不自签 PASS。

## B05 · 历史工单 · 串口开关与发送的离线预检

### 范围

先读 AGENTS.md、Plan.md 最新 A03.3、本节、SerialSnapshotCommands、MainViewModel.SerialSnapshot、SessionViewModel.Sending/Connection、LeaseAwareWorkspaceSession、SerialLeaseCoordinator、SendPayloadEncoder。记录 `git status --short --branch -uall`、`git rev-parse --short HEAD`。仅合成记录与假时钟，不调用真实接口。只新增五个文件：`DuCom/src/DuCom/ViewModels/SerialActionPreview.cs`、`DuCom/src/DuCom/ViewModels/SerialActionPolicy.cs`、`DuCom/tests/DuCom.App.Tests/SerialActionPreviewTests.cs`、`DuCom/tests/DuCom.App.Tests/SerialActionPolicyTests.cs`、`Doc/Development/SerialActionReview.md`。已有文件不可覆盖。禁止修改旧代码、项目引用、注册表、CLI、Control、私有插件、工单和 .workbuddy。禁止读取任何真实设备、日志、授权句柄、客户工程，禁止 GUI、下载器、串口开关和发送、插件测试、提交或打包。不要把预检伪装成实际执行。无论设备是否接入都不得访问。

### A. 无副作用的内部模型

实现纯函数预检，覆盖 open/close/send-text/send-hex 四种请求。不是 CommandSpec，不暴露 IPC，不实现真正的传输或打开委托。显式 COMn 与 left/right、目标标识、设备代次、会话代次、请求 ID、独立写权限、批准操作、过期时刻和注入的当前时间；open 无会话时仅绑定已确认设备身份和目标侧，close/send 绑定打开会话。复用已有端口解析规则，禁止回退当前选中项。拒绝缺授权、已撤销/过期、动作或身份不匹配、旧代次、端口隐藏/未发现、多义、正忙、已租用或租约未知、不合法状态和重复请求。返回单一稳定代码和 canProceed，不可包含原文、原始凭据、设备标识或异常。明确拒绝顺序；未授权先拒绝，不读取模拟负载，不通过错误区分设备存在性。重复/在途和结果未知由显式输入模拟，不建静态登记表或自动重试。预检不等于真实执行时授权，需二次复核。

### B. 编码预览与边界

open 波特率 1–4000000，明确支持 1500000，不改变 GUI。发送仅 UTF-8 严格文本或完整 HEX 字节对；沿用 SendPayloadEncoder 与 NewlinePolicy（None/Cr/Lf/CrLf），不自动展开转义。参数大小先限制，最多 16384 个 UTF-16 单元；有效载荷不得为空，编码含换行 ≤4096 字节。非法 UTF-16、非法 HEX、非法枚举、超限明确拒绝。预览结果只返回模式和最终字节数，不回显内容或摘要。内部测试用合成字节与独立已知向量核验换行与编码。禁止持久化、循环发送、文件发送和任何真实调用。

### C. 测试与接线评审

正常与拒绝路径均覆盖，重点为假授权过期边界/撤销、同端口换设备、左右分屏、同侧重复、无会话打开、关闭后发送、租约 owner 与 held 差异、忙闲转换、相同请求 ID 及未知结果不可重发、只读授权不能写。编码覆盖 4095/4096/4097、换行占用、中文、非 BMP、非法代理、奇数 HEX、空白、非法字符、最大输入、非法波特率。文档列实际路径:行号和调用链，分析 GUI 修改选中端口/发送历史的副作用、租约竞态、取消与已写入字节不确定性、权限隔离和防重放；给出未来架构师接线必须先解决的阻塞点。禁止声称生产已支持。

### D. 自验与交付

依次运行 `dotnet test DuCom/tests/DuCom.App.Tests -c Release --filter FullyQualifiedName~SerialAction`、`dotnet build DuCom/DuCom.slnx -c Release`、`dotnet test DuCom/tests/DuCom.App.Tests -c Release --no-build`、`dotnet test DuCom/tests/DuCom.Core.Tests -c Release --no-build`、`dotnet run --project DuCom/src/DuCom.Cli -c Release --no-build -- --help`、`git diff --check`、`git status --short -uall`。基线 App391/Core835。测试必须调用候选真实函数，预期独立编写。确认生产注册与帮助未添加写命令。白名单内自修复，越界项 BLOCKED，继续独立项，最后一次汇报本人文件、状态表、测试证据/退出码、未测风险及生产接线建议。不得自签 PASS，止于 B05。

## B04 · 历史工单 · 离线日志分页与授权边界

### 工作方式与白名单

读 AGENTS.md、Plan.md 最新 A03.2 和本节、SerialSnapshotReview.md 第 5 节、Commands.cs、LocalPipe.cs、Core/Storage 下 LineStoreSnapshot 与 StoredLine、SessionViewModel.DisplayProjection.cs。先记录 `git status --short --branch -uall`、`git rev-parse --short HEAD`。基线 437c244 含大量未提交成果，禁止覆盖/重置/切换分支/提交。连续完成 A–D，单项阻塞保留证据并继续独立项，最后汇报。只允许新增：

1. `DuCom/src/DuCom/ViewModels/LogPageCommands.cs`（内部离线候选与显式 DTO）
2. `DuCom/src/DuCom/ViewModels/LogPageBudget.cs`（分页与实际字节核算）
3. `DuCom/tests/DuCom.App.Tests/LogPageCommandTests.cs`
4. `DuCom/tests/DuCom.App.Tests/LogPageBoundaryTests.cs`
5. `Doc/Development/LogPageReview.md`

已存在的未知文件不覆盖。禁止修改任何既有文件、注册生产入口、启动 GUI、读取真实日志/串口/文件/客户工程、接触插件、下载器、依赖、发布和 .workbuddy。禁止真实授权令牌、日志落盘或外发。只使用合成数据和临时测试注册表。

### A. 最小只读候选

- 两个内部 ReadOnly 命令 `log.tail <handle> <limit>` 和 `log.next <handle> <cursor> <limit>`，复用真实 CommandSpec/Reply/DispatchRemoteAsync。handle 与 cursor 仅为注入的宿主模拟器签发的不透明 ASCII 标识（字母数字、下划线、短横，长度 1–64）；limit 严格 ASCII 1–100，禁止前导零。非法参数 INVALID_ARGUMENT，零次访问数据源。禁止路径、COM 号作为隐式目标、活动会话回退和反射。
- 只有明确模拟授权才创建两个 spec；无授权时不发现也不可执行。每次有效请求先核权限，拒绝或撤销 PERMISSION_DENIED，不取内容。已授权后单次获取有界副本，提供者只接收已授权句柄，游标必须绑定句柄、会话代次和顺序；过期、跨目标、淘汰均 CURSOR_EXPIRED，不自动读尾。不要自制加密，使用注入模拟查表，真实授权与令牌服务以后由架构师负责。
- 仅返回 `data={lines:[字符串],count,truncated,nextCursor}`。只允许预先由模拟数据源标为可公开的合成文本；未获内容许可或不安全片段整页拒绝，不返回部分秘密。不得把路径、原始内部 ID、设备详情或异常拼入响应。以 segment 为基本单位，顺序从旧到新，不声称等同于逻辑行。tail 取最新后缀，next 取游标之后的最早前缀。游标指向最后已返回项之后，空页不前移。truncated 指当前页因数量或字节预算遗漏，不保证能向前补读。明确文档化 tail 丢弃早期条目的语义。

### B. 有界和一致性

每次输入最多 256 段，逐段字符数与总输入字符数设置合理硬限并记录，超限 SNAPSHOT_TOO_LARGE。成功响应含完整 Reply 信封，用 JsonSerializerOptions.Web 序列化后的真实 UTF-8 必须 ≤32768 字节。包含中文、引号、控制字符及代理对；不切开段、无非法 Unicode。首个必需段单独超限返回 LINE_TOO_LARGE，不能死循环或偷跳。不要在循环中反复序列化整页；不新增后台任务、缓存、磁盘或网络访问。给出复杂度与实际序列化验证。

### C. 测试与接入分析

使用独立预期表和真实候选工厂。覆盖空、单段、100/101、256/257、精确字节边界、超长、转义、非 BMP、非法代理、同一逻辑行多段、分页无重复遗漏、切换句柄、代次改变、淘汰、取消、无授权/撤销、拒绝后零读、提供者异常无泄漏、列表和字段白名单。测试不接真实管道。文档以路径:行号说明现有显示存储与游标语义、清屏/轮转/断线、权限撤销和慢客户端风险；明确模拟器不能等同生产安全方案。不要宣称已有日志 CLI。

### D. 验证与报告

顺序运行 `dotnet test DuCom/tests/DuCom.App.Tests -c Release --filter FullyQualifiedName~LogPage`、`dotnet build DuCom/DuCom.slnx -c Release`、`dotnet test DuCom/tests/DuCom.App.Tests -c Release --no-build`、`dotnet test DuCom/tests/DuCom.Core.Tests -c Release --no-build`、`dotnet run --project DuCom/src/DuCom.Cli -c Release --no-build -- --help`、`git diff --check`、`git status --short -uall`。基线 App 310，Core 835；若 Telnet 时序用例失败保留首次结果，不修改旧测试。确认帮助和生产注册均未新增日志入口。报告五文件边界、最大实际字节数、退出码、未验与阻塞点。不要自签 PASS，不打包，不执行下一单。

## B03 · 已通过，A03.2 已完成授权接线 · 离线串口与会话查询候选 + 边界测试 + 接入评审

### 任务起点及白名单

先读 AGENTS.md、Plan.md 最后 B02/B03 约定、本工单、Commands.cs、LocalPipe.cs、CommandPolicyTests.cs。执行 `git status --short --branch -uall`、`git rev-parse --short HEAD`。工作树包含 437c244 以后的未提交成果，不能重置、暂存、提交、切换分支或另开写入者。只允许新建以下文件；已有非本人文件时不要覆盖。源码根 DuCom/。本单不安装依赖、不开 GUI、不打包、不修改既有文件、不碰私有插件、客户工程、日志、串口或原厂工具。仅限合成数据。不要运行插件套件。

1. `DuCom/src/DuCom/ViewModels/SerialSnapshotCommands.cs`（内部候选 DTO、查询工厂）
2. `DuCom/tests/DuCom.App.Tests/SerialSnapshotCommandTests.cs`（功能与隔离）
3. `DuCom/tests/DuCom.App.Tests/SerialSnapshotBoundaryTests.cs`（边界、取消、大小）
4. `Doc/Development/SerialSnapshotReview.md`（静态接线设计、证据与缺口）

### A. 四个短只读候选，不启用

开发 internal static SerialSnapshotCommands.Create(...) 返回 CommandSpec[]。只接受注入的同步内存快照提供者；不传主 ViewModel、真实服务、目录、设备或进程。不能修改 MainViewModel、CLI、Control、SDK 或注册入口。仅测试可创建临时 CommandRegistry。使用现有 Reply、CommandAccess.ReadOnly；禁止模拟额外总线。逐条定义：

- `serial.list` 无参数 → data.ports 数组，元素仅 port（规范大写 COM 名）。仅可列举显式可见且已发现的端口，不强制刷新。忽略不可见和不合法输入，大小写去重，按端口号数值升序。空集成功。
- `serial.status COMn` → data.port、sessionCount、isOpen、isBusy、leaseState。两个布尔值仅表示 DuCom 会话集合的 Any，绝不代表系统可用性。leaseState 为 held/free/unknown，仅使用注入租约事实，不从忙闲推断，未知保留。未发现与隐藏均 PORT_NOT_FOUND。
- `session.list` 无参数 → data.sessions 数组，元素只含 port、pane（left/right）、isOpen、isBusy。排除文件会话及不可见端口；同端口两侧会话不能合并。按端口号、左/右排序。若同端口同侧重复，返回 AMBIGUOUS_SESSION，禁止静默选第一条。
- `session.status COMn [left|right]` 返回上述单个对象；无目标 SESSION_NOT_FOUND，多义 AMBIGUOUS_SESSION。不得回退到当前选中项。隐藏端口与不存在端口不可区分。

端口参数仅 COM 加 1–9 位 ASCII 十进制正整数，不接受前导零，大小写不敏感，拒绝空白、路径、符号、Unicode 数字。参数数量或格式错误 INVALID_ARGUMENT，在获取快照前拒绝。每次合法调用只取一次快照，数据不得跨请求缓存。输入上限为端口记录及会话记录各 256 项，先按原始 Count 判断，超限 SNAPSHOT_TOO_LARGE，不静默裁剪。所有错误 data=null。不得输出别名、实例 ID、路径、日志或异常文本。不得暴露实际硬件、日志、未确认的端口可用性。不得加入第四方库或反射。

### B. 自动化测试

只用手写假快照和真实工厂，经 DispatchRemoteAsync 调用；预期值独立定义。验证四条命令精确 ID、usage、ReadOnly、同步、列表去重，非法请求快照调用为零，合法一次，下一次更新可见。覆盖排序 COM2/COM10、重复大小写、不可见/缺失、左右分屏、同侧重复、已关闭/忙/被租用/未知独立、文件会话、非法参数、已取消 token、不支持的写入、提供者抛错后不泄露详情、空集、256 与 257 边界。对真实 Reply 使用 JsonSerializerOptions.Web 计算 UTF-8 字节数，证明最大合法成功响应不超过 65536；逐字段白名单，禁止只检查字符串包含。测试数量不设配额，重覆盖不重重复。

### C. 静态设计复核

从 MainViewModel.PortDiscovery.cs、PortItemViewModel、SessionWorkspaceViewModel、SessionViewModel.Connection、SerialLeaseCoordinator 追踪已发现、过滤隐藏、文件会话、分屏、打开与忙、租约的真实信息来源，列出文件:行号和语义；不能确认的标 BLOCKED，尤其不要把 CanUse 当作可靠的跨上下文租约所有权。记录如何显式开启读取、默认不发现与拒绝、撤销、如何防止读取 UI 线程之外的可变集合、断开与过期策略。文档写清这四项未注册、CLI 不可用。提出后续 D05 日志脱敏和限额问题，不实现任何日志查询。不要凭模拟数据宣称已通过实机测试。

### D. 验收与交付

依次执行 `dotnet test DuCom/tests/DuCom.App.Tests -c Release --filter FullyQualifiedName~SerialSnapshot`、`dotnet build DuCom/DuCom.slnx -c Release`、`dotnet test DuCom/tests/DuCom.App.Tests -c Release --no-build`、`dotnet test DuCom/tests/DuCom.Core.Tests -c Release --no-build`、`dotnet run --project DuCom/src/DuCom.Cli -c Release --no-build -- --help`、`git diff --check`、`git status --short -uall`。App 基线 232，Core 835。自查仅新增四文件且不存在生产注册；检查新文件编码、空白和新增告警。相关项遇阻保留证据，继续独立项，最后一次汇报：本人文件、契约/测试表、最大字节数、真实退出码、未验风险和建议审查点。不得自签 PASS，不接入 D04/D05。

## B02 · 已通过代码和无硬件复验 · 显示与设置十命令 + B01 勘误

### 目标、授权和停机条件

本单一次性完成 A–D。阅读 AGENTS.md、Plan.md 最新 A03 条款、当前工单、Commands.cs、MainViewModel.Commands.cs、ApplicationSettingsViewModel.cs、MainViewModel.Persistence.cs、BottomSendViewCommandTests.cs、CommandPolicyTests.cs。基线 437c244 加未提交工作树，不能按 HEAD 覆盖。先记录 `git status --short -uall`、`git diff --stat`，对计划修改的既有文件记下原始内容，勿把前人改动算作自己的。只允许以下六个路径：

- `DuCom/src/DuCom/ViewModels/MainViewModel.Commands.cs`：只在现有 ControlCommands 集合表达式追加 `.. DisplaySettingCommands.Create(this)`。
- 新建 `DuCom/src/DuCom/ViewModels/DisplaySettingCommands.cs`，内部工厂，参数 ApplicationSettingsViewModel，返回 CommandSpec 集合。
- 新建 `DuCom/tests/DuCom.App.Tests/DisplaySettingCommandTests.cs`。
- `DuCom/src/DuCom.Cli/Program.cs`：只在帮助分支补命令分组示例及 commands list --details 发现说明，不改参数解析。
- `Doc/Development/ActionInventory.md`、`Doc/Development/DownloaderCases.md`：仅本单文档要求。

新文件若已存在且不是本人续作，不覆盖。冲突或越权停止相关项，记录 BLOCKED，推进独立项。禁止修改保留区、既有测试、项目依赖、配置文件或工单；不调用真实 GUI、客户工程、原厂工具、插件测试和硬件。禁止提交、切分支、重置、打包、发布。不要在后台另派其他任务。

### A. 实现准确的十个映射

1. 四个全局视图开关，复用 ViewCommands.Boolean，get/on/off，data.visible：`view.line-numbers` → ShowLineNumbers；`view.current-line` → HighlightCurrentLine；`view.spaces` → ShowSpaces；`view.tabs` → ShowTabs。usage 形式 `view line-numbers get|on|off (global)`。只使用原属性读写及通知链，不改变会话覆盖，不增加按钮或直接操作控件。检查 XAML 和设置变更分类，确认不触发串口/外部进程；不满足则阻塞对应项。
2. 六个全局只读查询，复用 ViewCommands.ReadSetting，唯一合法参数 get，data.value 保留原类型：`settings.word-wrap` → WordWrap；`settings.control-characters` → ShowControlCharacters；`settings.font-size` → LogFontSize；`settings.pause-wheel` → PauseFollowOnMouseWheel；`settings.pause-focus` → PauseFollowOnFocus；`settings.pause-hint` → ShowPauseHint。禁止路径、密码、日志内容、设备信息或反射导出所有设置。
3. 不新增命令框架，不手写重复 switch，不注册其他功能。不将 get/on/off 编入第三段 ID。若现有 GUI 直接绑定设置属性，不改 XAML；说明 GUI/CLI 复用哪个 setter，不能声称已改造成所有 GUI 经总线。

### B. 测试与复核

用内存 ApplicationSettingsViewModel（显式传入少量字体名，避免系统枚举）和真实产品工厂、CommandRegistry。通过 DispatchRemoteAsync 验证十项精确映射、原始类型、结果字段、参数非法无写入、视图幂等与通知次数、其他设置不受影响、只读拒绝 on/off；改变原属性后 get 应实时读回。断言普通列表与 details 都无重复、访问级别正确、短同步、无 LocalOnly 项。测试的预期表独立编写，不能从被测注册表反推预期。无需实机和管道。先运行专项，修正自己引入的问题再继续。

### C. B01 文档勘误

- 操作表保留 351 个入口/120 个原始分组可追溯编号；每组另列目标 ID、当前状态、缺口。拆分不同权限动作（至少 I01 插件管理、H09 发送历史、H06 Telnet），用子编号并给统计对照，入口不重复累计，不能把组数当最终命令数。未知标待确认，BES 只记录公开入口，敏感操作仅规划、不传明文密码。修正所有三段 ID 示例，明确本次十项是待复验，单向查询不等于完全覆盖。复核改动后行号，列至少十条源码追踪。
- 日志案例区分虚构原厂行与宿主内部事件；TaskId 由宿主创建，关联用本次起点/文件身份/偏移、目标端口、开始下载、后续终态，不假定真实日志有 task 字段。成功还需另证端口释放。修正案例 7、12 的开始下载证据；13 保留边界前开始、边界后仅完成，期望 Unknown。案例 10 的 0002 改 0802，区分请求取消与确认取消。其余所有 15 例按同一规则自查。不要访问真实日志。

### D. 最终交付

依次执行 `dotnet test DuCom/tests/DuCom.App.Tests -c Release --filter FullyQualifiedName~DisplaySettingCommandTests`、`dotnet build DuCom/DuCom.slnx -c Release`、`dotnet test DuCom/tests/DuCom.App.Tests -c Release --no-build`、`dotnet test DuCom/tests/DuCom.Core.Tests -c Release --no-build`、`dotnet run --project DuCom/src/DuCom.Cli -c Release --no-build -- --help`、`git diff --check`、`git status --short -uall`。检查未跟踪文件，App 基线 216、Core 835，新增测试须被实际发现。禁止降低断言、伪造通过或扩大授权。一次交付：本人文件、十项 ID→属性→测试证据、文档勘误与统计、命令退出码/测试数字、未测项、阻塞、建议审核点；不得自签 PASS。到此停止。

## B01 · 历史工单 · 全局底部发送栏命令、操作盘点、日志案例

### 交接与权限

先读 AGENTS.md、Plan.md、本文件、DuCom/src/DuCom.Control/Commands.cs、DuCom/src/DuCom.Cli/Program.cs、MainViewModel.Commands.cs 及 ControlContractTests.cs。`git status --short --branch`、`git rev-parse --short HEAD`、`git ls-files --others --exclude-standard` 记录起点。437c244 上有未提交框架和 D01，不是你的改动；不要清理、覆盖或还原。只允许以下 6 个路径（不含正常 bin/obj 构建输出）：

1. `DuCom/src/DuCom/ViewModels/MainViewModel.Commands.cs`：仅 ControlCommands 初始化和 ToggleBottomSend 方法体。
2. `DuCom/src/DuCom.Cli/Program.cs`：仅补充 --help 的一行示例，保留其他解析和返回码。
3. 新建 `DuCom/src/DuCom/ViewModels/BottomSendViewCommand.cs`：内部命令工厂，复用 CommandSpec/Reply；不引用 WPF 控件。
4. 新建 `DuCom/tests/DuCom.App.Tests/BottomSendViewCommandTests.cs`。
5. 新建 `Doc/Development/ActionInventory.md`（D02）。
6. 新建 `Doc/Development/DownloaderCases.md`（D03）。

任一新路径已存在须先区分自己的续作与他人文件，不覆盖未知内容。有其他写入者、规则冲突或需越权时停止；单个子项因接口或工具阻塞则记录最小复现，继续其余独立子项，最终一起报告。不编辑 AGENTS、Plan、Tasks、Control、既有测试、项目文件和私有插件。不接触真实设备和用户工程，不启动 GUI 或原厂程序，不打包、提交或发布。

### B01-A 真实功能（先做）

只增加 `view.bottom-send`，CLI `ducomctl --pid <PID> view bottom-send get|on|off`。定义为全局 IsBottomSendVisible 设置，不是指定会话实际可见性，更不是发送数据。追踪 MainViewModel.Persistence、Workspace.SetGlobalBottomSendVisible 和 PortOverrideStore，确认原 setter 的全局与会话语义；保留原行为，不直接遍历或改写会话覆盖项。沿用原属性通知和持久化，不新增设置项。若原语义冲突，附源码证据并阻塞本项。

- 按 view.sidebar 例子做短同步 CommandSpec，通过 Func<bool>/Action<bool> 注入读写。保留 ToggleBottomSend 的 RelayCommand 及绑定，方法体通过同一注册表发明确 on/off。不要修改 sidebar，不通过字符串替换伪装命令 ID，不做通用重构、不新建 IPC。
- 仅接受单个小写 get/on/off。get 不写；状态已相同不写；写入后读回并返回 `data.visible`。缺参、多参、空串、大写、toggle 均 INVALID_ARGUMENT 且无写入。commands.list 自动发现准确 id/usage，帮助文案说明 global。禁止添加串口或其他命令。
- 通过内存代理 + 真实注册表，分别覆盖两种初始值、重复 on/off、get、非法输入零写入、回读实际值、两个命令状态隔离、列表恰好出现一次、回显 requestId/command。测试必须调用产品工厂，不复制实现、不得只测自己定义的假命令。若内部类型不可访问，不要自行公开类型或动项目设置。无需启动真实管道。
- 完成后先跑专项测试，定位并修复自己造成的问题，再做文档。仅自己引入的问题可在白名单内修复。不要为了凑数重复用例。

### B01-B / B01-C（必须继续）

按下方 D02、D03 的完整要求顺序执行。D02 的只读限制针对盘点阶段；记录本次候选命令与已验收命令的区别。区分入口数和去重后的动作数，给出分域小计和合计、抽查证据、未扫范围及首批迁移顺序；禁止扫描 artifacts、bin、obj、私有 BES、.workbuddy。D03 使用完全虚构的行号、端口、事件；每例给事件顺序、任务起点、证据、预期结果和不得出现的误判，明确下载成功不代表串口已释放。文档不是解析器实现。

### B01-D 一次总验收

在仓库根顺序执行，报告真实退出码、通过/失败/跳过数，不能把未执行写成通过：

```text
dotnet test DuCom/tests/DuCom.App.Tests -c Release --filter FullyQualifiedName~BottomSendViewCommandTests
dotnet build DuCom/DuCom.slnx -c Release
dotnet test DuCom/tests/DuCom.App.Tests -c Release --no-build
dotnet test DuCom/tests/DuCom.Core.Tests -c Release --no-build
dotnet run --project DuCom/src/DuCom.Cli -c Release --no-build -- --help
git diff --check
git status --short -uall
```

App 原 193、Core 原 835，仅供核对，不能补假测试；新增用例必须被发现。检查新增文件的空白和编码，git diff 不覆盖未跟踪文件。插件基线 A01 不在本单。无需中途汇报，每完成一项自行核对，最后给一份 B01 报告：起点、本人改动与既有改动、功能路径及行号、逐项验收证据、D02 数量、D03 反例、未测/阻塞、建议审查点。不要自签 PASS，不继续 D04 及以后。

## D01 · 命令契约反例测试（PASS WITH NOTES，2026-12-14）

独立复测 13/13，App 193/193。非阻塞：ControlNegativeTests.cs:147–150 把 JSON 对象字段顺序也写入断言，未来可改为比较字段集合。B01 不动此文件。以下为历史要求，不重复派发。

仅新建 `DuCom/tests/DuCom.App.Tests/ControlNegativeTests.cs`。阅读 `DuCom/src/DuCom.Control/Commands.cs` 与同目录现有 ControlContractTests.cs（测试目录）。直接实例化注册表，使用内存 bool 与写入计数器，不启动管道、GUI 或硬件。不要重复现有三个用例。

- 空 GUID、缺少参数数组、数组内 null、空白命令、无效参数个数分别返回 INVALID_ARGUMENT，不得调用写入器。
- 非法大小写和未注册 ID 返回 UNKNOWN_COMMAND；commands.list 多余参数拒绝；重复注册内置 commands.list 抛 ArgumentException。
- 两个合法命令列表按 ID 排序，序列化只包含 id/usage、不含委托。错误响应回显 ID 与命令，success=false、data=null。
- `dotnet test DuCom/tests/DuCom.App.Tests -c Release --filter FullyQualifiedName~ControlNegativeTests` 和全量 App.Tests。交付逐项断言、实际测试数和工作树清单。若发现缺陷，保留最小失败复现，不替架构师改实现。

可复制指令：阅读 AGENTS.md、Doc/Development/Plan.md 与 Tasks.md，只执行 D01，不修改任何已有文件，执行两组测试并按规范汇报，遇到阻塞停止，不提交、不发布。

## D02 · P5 操作盘点（独立，只读源码）

只新建 `Doc/Development/ActionInventory.md`。从 MainWindow、SessionWorkspace、SettingsWindow、插件/工具窗口的 XAML、动态菜单、RelayCommand、快捷键向处理器追踪。按功能去重；列路径:行号、操作、现有入口、建议 ID、参数、是否依赖 UI、权限、映射状态、验收实例。不能只数 Click；纯展示项列明排除依据。分别统计已映射/未映射/待确认，随机抽查至少十项，BES 只记录公开入口。严禁编辑产品代码。

## D03 · P0 日志判定样本（独立，不接设备）

只新建 `Doc/Development/DownloaderCases.md`，用虚构脱敏片段和预期终态描述：正常下载、仅擦除完成、旧完成行、双端口交错、半行、轮转、失败后重试、断开、超时、取消。说明每一例从何处建立任务边界、为何成功/失败/未知；不能将示意文本当已证实厂商协议。禁止读取客户固件或启动原厂程序。

## 架构师门禁和后续工单（HOLD，不能直接开工）

|编号|前置/所有者|范围与验收|
|---|---|---|
|A01|架构师|对照插件失败清单，查 Worker、NativeHelper、Factory；不改断言、不绕过沙箱。独立处理，不混入 D01。|
|A02|架构师 + 用户|按 Plan P0 验证原厂工具行为；烧录必须另获确认，输出确定性边界。|
|A03|架构师|补进程身份、受控异步执行和权限分级，明确失败/取消语义；再决定是否开放串口能力。|
|D04|A03 后另发白名单|串口只读列表/状态，不改变当前选中项；假设备覆盖缺失、重复、被租用。|
|D05|A03 后另发白名单|日志快照查询，明确 UTF-8 体积上限和截断，慢客户端不阻塞接收。|
|A04|A02+A03，架构师|冻结 Profile、Build、Flash、资源让渡接口与模拟器；BES 不重写。|
|D06|A04 后另发白名单|配置与 Code::Blocks 适配器，测试空格路径、旧产物、钩子联动、非零退出、取消。|
|D07|D03+A04 后另发白名单|Downloader 适配器与日志归属测试；无可靠确认降级为手动，不模拟坐标。|
|D08|D02+对应能力验收后|按功能域拆分 GUI/CLI，清单逐项补证据，零未解释缺口才放行 P5。|

复核表：工单 / 基线 / 文件越界 / 每项 AC 证据 / 回归差异 / 未测风险 / 结论及复查人。只有架构师复验后才能标 PASS；真实硬件最终由用户签收。
