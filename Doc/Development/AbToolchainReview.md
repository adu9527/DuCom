# 中科蓝讯 Code::Blocks 工程离线检查与构建结果判定（B06）

- 工单：B06-A / B06-B / B06-C / B06-D
- 基线：`main` / `437c244`，工作树包含架构师未提交成果
- 日期：2026-12-14
- 代码位置：
  - `DuCom/src/DuCom/ViewModels/AbProjectInspection.cs`
  - `DuCom/src/DuCom/ViewModels/AbBuildDecision.cs`
  - `DuCom/tests/DuCom.App.Tests/AbProjectInspectionTests.cs`
  - `DuCom/tests/DuCom.App.Tests/AbBuildDecisionTests.cs`
- 数据声明：本文和测试中的 `bt8970`、`app.cbp`、`Debug`、`riscv32-v3`、`postbuild.bat`、`xmaker`、`download.xm`、`app.dcf`、`AutoStart` 均为工单提供的**合成素材**，不是客户工程、真实下载配置、设备日志或厂商协议证据。本轮没有读取客户固件/源码/下载配置/设备日志/产测协议表格，没有启动 Code::Blocks、厂商编译器、xmaker、Downloader、postbuild.bat 或任何固件工具，没有访问 COM3、COM5、COM6 或任何真实串口。
- 结论边界：合成 XML 的静态解析通过、模拟判定通过，**不等于真实蓝讯工程编译成功**；更不等于下载成功、设备启动成功或串口已释放。本文所有“成功”字样均指内部模拟状态。

## 判断分级

本文把技术判断分为三类，后续章节沿用：

| 标记 | 含义 | 示例 |
|---|---|---|
| `[FACT]` | 已从当前仓库源码、工单或文档直接确认 | `DuCom.csproj` 对测试项目开放 internals；Plan.md 的 ADR-03 要求先检查工程钩子 |
| `[DESIGN]` | 本轮采用的内部设计，尚未接入生产 | 256 KiB 输入上限、目标 ≤64、`ExtraCommands` 字段白名单、17 个模拟状态（含 `InProgress`/`InvalidInput`） |
| `[ASSUME]` | 必须由原厂环境或用户另行验证的假设 | `riscv32-v3` 对应哪个编译器；后置钩子是否触发下载；退出码 0 是否可靠 |

## 1. 本次工程解析候选架构

`[DESIGN]` `AbProjectInspection` 是纯内存静态检查器，输入只有两个：

1. 调用方显式传入的 `.cbp` XML 字符串；
2. 调用方显式指定的目标名称。

处理顺序如下：

```text
调用方字符串 + 明确目标名
        │
        ├─ 参数与目标名校验（空、空白、路径字符、长度）
        ├─ UTF-8 体积检查（≤256 KiB）
        ├─ XML 空输入检查
        ├─ DOCTYPE 预扫描（发现即拒绝）
        ├─ XmlReaderSettings：DtdProcessing=Prohibit、XmlResolver=null、
        │  MaxCharactersFromEntities=0、MaxCharactersInDocument=上限
        ├─ XDocument 解析（注释、处理指令、空白忽略）
        ├─ 根节点与结构白名单
        ├─ Project / Build / Target 结构与名称
        ├─ 目标数量、空白、非法、重复目标
        ├─ 仅按精确名称选择目标（不猜 Debug、不取第一个）
        ├─ 工程级/目标级 ExtraCommands 检查
        ├─ 输出相对路径检查（不解析绝对路径、不展开宏）
        └─ 只输出结构化元数据和风险标记
```

架构约束：

- 不读取磁盘文件；没有 `File`、`Directory`、`Path`、`Process` 调用。
- 不生成命令行，不启动进程，不执行任何工程内命令。
- 不返回钩子脚本正文、绝对路径、原始 XML 或异常文本。
- 不注册 `CommandSpec`，不进入 `MainViewModel.Commands`、`CompositionRoot`、CLI、Control、插件、SDK 或发布脚本。
- 测试通过现有 `DuCom.App.Tests` 项目引用和 `InternalsVisibleTo` 访问 internal 类型；不新增项目引用或第三方依赖。`[FACT]` `DuCom/src/DuCom/DuCom.csproj` 已包含 `InternalsVisibleTo`；`DuCom/tests/DuCom.App.Tests/DuCom.App.Tests.csproj` 已引用 `DuCom` 和 xUnit。

`AbBuildDecision` 是独立的纯函数判定器：输入是合成任务代次、目标、开始/结束状态、退出码、取消/超时事实、构建前后产物元数据、模拟摘要和大小；输出是稳定状态码和证据分类。它不读取文件、不计算摘要、不启动编译器、不产生下载或烧录指令。

## 2. 支持的 XML 结构和字段白名单

`[DESIGN]` 当前只支持以下结构。除根节点自身返回 `UNSUPPORTED_ROOT` 外，白名单之外的直接子元素、命名空间元素、未知属性或未知钩子子元素一律 `UNSUPPORTED_STRUCTURE`。

| 层级 | 允许的元素 | 读取/忽略的字段 | 限制 |
|---|---|---|---|
| 根 | `CodeBlocks_project_file` | 无属性 | 根名必须精确；有属性即 `UNSUPPORTED_ROOT` |
| 根子级 | `FileVersion`、`Project` | `FileVersion` 属性忽略 | `Project` 必须恰好一个 |
| Project | `Option`、`Build`、`Unit`、`Extensions`、`Compiler`、`Linker`、`ResourceCompiler`、`ExtraCommands` | `Option` 读取 `title`、`compiler` | `Build` 必须恰好一个；`ExtraCommands` 最多一个 |
| Project `Option` | — | `title`、`compiler` | 多个 `title` 冲突即 `PROJECT_NAME_INVALID` |
| Build | `Target`、`Option`、`Compiler`、`Linker`、`ResourceCompiler`、`ExtraCommands` | `Option` 读取 `compiler` | `ExtraCommands` 最多一个；与 Project 级同时存在即拒绝 |
| Build `Option` | — | `compiler` | 与 Project 级 `compiler` 冲突即拒绝 |
| Target | `Option`、`Compiler`、`Linker`、`ResourceCompiler`、`ExtraCommands` | 属性只允许 `title` | 其他属性即拒绝；`ExtraCommands` 最多一个 |
| Target `Option` | — | `output`、`compiler` | `output` 最多一个；与 `compiler` 互不替代 |
| ExtraCommands | `Add`、`Mode` | `Add` 只允许 `before` 或 `after` 之一；`Mode` 只允许 `after` | 有空文本、子元素、额外属性即拒绝 |
| Unit / Extensions / Compiler / Linker / ResourceCompiler | 任意内部内容按“已知但不解释”处理 | 不读取 | 若其中藏有 `ExtraCommands` 或钩子形状的 `Add`/`Mode`，会被结构扫描拒绝 |

输入限制：

- XML 字符串按严格 UTF-8 计算不超过 256 KiB（262144 字节）。
- `Target` 数量不超过 64。
- 工程名、目标名不超过 128 个 UTF-16 单元。
- 输出相对路径不超过 512 个字符，单段不超过 255 个字符。
- `MaxCharactersInDocument` 与输入字节上限一致；`MaxCharactersFromEntities = 0`。

安全解析：

- `DtdProcessing.Prohibit`。
- `XmlResolver = null`，不解析外部资源。
- 解析前对 `<!DOCTYPE` 做保守预扫描；命中即 `XML_UNSAFE`，即使它只是注释/CDATA 中的文本。该误报是故意接受的安全代价。
- 注释、处理指令、空白被忽略；处理指令中的外部样式表不会被解析。
- XML 格式错误返回 `XML_INVALID`；不返回解析器原文。

`[ASSUME]` 真实 Code::Blocks 版本可能包含本白名单未列出的元素（例如 `Environment`、虚拟目标、插件扩展）。当前候选宁可拒绝并转人工，也不静默忽略。A04.1 接线前必须用获准的隔离工程副本扩充白名单。

## 3. 编译目标选择规则

`[DESIGN]` 目标选择是“显式精确选择”，不是“找得到就选”：

1. 调用方目标名必须非空、非空白、无首尾空白、不含路径分隔符/冒号/控制字符、长度 ≤128；否则立即 `INVALID_ARGUMENT`，不解析 XML。
2. 先验证所有 `Target`：
   - 没有 `Target` → `TARGETS_MISSING`；
   - 超过 64 个 → `TARGET_LIMIT_EXCEEDED`（在重复/名称检查前）；
   - `title` 缺失或空白 → `TARGET_BLANK`；
   - `title` 含路径字符、冒号、控制字符、首尾空白、`.`、`..` 或过长 → `TARGET_NAME_INVALID`；
   - 两个目标名按 `OrdinalIgnoreCase` 相同 → `TARGET_DUPLICATE`。这样 `Debug` 与 `debug` 不会被当作两个可安全选择的目标。
3. 仅在全部目标通过后，按 `StringComparison.Ordinal` 精确匹配调用方目标名。
4. 没有精确匹配 → `TARGET_NOT_FOUND`，**不回退到 Debug，不回退到第一个 Target，不按大小写模糊匹配**。
5. `TargetKind` 只做展示分类：名称等于 `Debug`/`Release`（忽略大小写）时标为对应类型，否则 `Custom`。该分类不参与选择，也不改变构建行为。

`[FACT]` 当前仓库没有可复用的 `.cbp` 解析器，也没有生产目标选择器；本轮不修改任何现有选择逻辑。
`[ASSUME]` 真实 Code::Blocks 是否把目标名视为大小写不敏感、是否允许同名目标、是否把同名目标放在不同平台配置下，需要原厂环境确认。当前设计选择保守拒绝。

## 4. 编译工具链识别方式

`[DESIGN]` 只读取声明性的编译器标识，不解析可执行文件：

- 工程级：`Project/Option@compiler`，其次 `Build/Option@compiler`。
- 目标级：`Target/Option@compiler`。
- 工程级与 Build 级同时存在且不同 → `UNSUPPORTED_STRUCTURE`。
- 目标级可以与工程级不同；结果同时返回 `ProjectCompilerId` 和 `TargetCompilerId`，不自动“纠正”或选择其中一个。
- 编译器标识必须匹配 `^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$`；空值、路径、盘符、空格、过长标识 → `UNSUPPORTED_STRUCTURE`。
- 不读取 `Compiler/Add@option` 的具体编译参数，不解释 include/lib 路径，不解析 `Linker`/`ResourceCompiler`，不查找 PATH，不检查编译器版本。
- 不把 `riscv32-v3` 直接等同于某个厂商可执行文件；它只是 XML 中的声明性线索。

`[FACT]` 现有 `DuCom` 没有 Code::Blocks 工具链适配器；Plan.md 的 ADR-03 要求全局工具位置与工程配置分开，并使用可信可执行文件与参数数组，不能由命令行指定任意程序。
`[ASSUME]` `riscv32-v3` 在真实 Code::Blocks 中对应哪个编译器、哪个版本、是否由厂商插件注册、是否需要环境变量或响应文件，均未确认。不能凭字符串匹配认定工具链已可信。

## 5. 输出产物识别规则

`[DESIGN]` 只读取选中目标的直接 `Option@output`：

- 没有 `output`：解析仍成功，`OutputRelativePath = null`，标记 `OutputNotDeclared`，并要求人工核验。
- 有多个 `output`：`OUTPUT_PATH_AMBIGUOUS`，不选第一个。
- 有且只有一个：执行严格相对路径检查。

拒绝的路径形态：

- 绝对路径：`C:\...`、`C:/...`、`/opt/...`。
- UNC：`\\server\share\...`、`//server/share/...`。
- 盘符相对：`C:output.bin`（含冒号一律拒绝）。
- 目录越界：`..\...`、`bin\..\...`、`bin\.\...`。
- 空段、尾部分隔符、`.`/`..` 段。
- 段尾空格或点（Windows 可能别名化）。
- 控制字符和 `<>:"|?*`。
- 过长路径或过长段。

宏处理：

- 输出路径中出现 `$(...)`、`%VAR%`、`$VAR` 的任意形式 → `OUTPUT_PATH_UNRESOLVED`；即使是已知 Code::Blocks 宏也不展开。
- 不接受“先保留宏、以后再解析”的路径，因为该路径不是可核验的相对输出。

规范化：

- `\` 与 `/` 都接受，结果统一为 `/`。
- 保留段内空格、中文和其他 Unicode 字符。
- 不调用 `Path.GetFullPath`，不访问文件系统，不判断文件是否存在。

`[ASSUME]` 真实 Code::Blocks 的 `Option@output` 可能配合 `prefix_auto`、`extension_auto`、`object_output` 等属性；当前候选只读取 `output`，不推断最终扩展名或目录。真实工程是否使用 `$(TARGET_OUTPUT_DIR)` 等宏、目标输出是否会在构建后被复制/改名，也需要原厂环境确认。当前设计把宏路径一律转人工，不猜最终文件。

## 6. 宏和路径处理边界

`[DESIGN]` 宏识别是静态、启发式的，不是 shell/Code::Blocks 变量展开器：

| 形态 | 例子 | 处理 |
|---|---|---|
| Code::Blocks 宏 | `$(TARGET_NAME)` | 名称在允许表内则不标 `UnknownMacro`；否则标 |
| Windows 环境变量 | `%SDK_ROOT%` | 一律标 `UnknownMacro`；不读取环境 |
| Shell 变量 | `$CUSTOM_DIR` | 名称不在允许表内则标 `UnknownMacro` |
| 输出路径中的任意宏 | `$(TARGET_OUTPUT_DIR)app.bin` | 一律 `OUTPUT_PATH_UNRESOLVED` |
| 空宏名/超长宏名 | `$()`、超 64 字符 | 视为未知 |

允许的宏名只有（区分大小写）：

```text
TARGET_NAME
TARGET_OUTPUT_DIR
TARGET_OUTPUT_BASENAME
TARGET_OUTPUT_FILE
PROJECT_NAME
PROJECT_DIR
PROJECT_FILENAME
WORKSPACE_NAME
WORKSPACE_DIR
WORKSPACE_FILENAME
CODEBLOCKS
```

边界说明：

- 允许表只影响“是否标记未知宏”，不代表这些宏在真实工程中一定有确定值或安全语义。
- 宏检测不展开、不执行、不读取环境变量。
- 钩子文本只做分类，不保存原文；结果中只有计数和布尔信号。
- 工程名/目标名不允许路径分隔符和冒号，避免把绝对路径当作“名称”返回。
- 输出路径永不返回绝对形式；错误结果也不携带原始路径。
- 测试用 `JsonSerializer` 检查合成秘密标记没有进入结果对象。

`[ASSUME]` 真实工程的宏可能来自 Code::Blocks 全局变量、项目 `Environment`、用户环境或厂商插件；这些来源本轮均未验证。未知宏一律保留人工核验。

## 7. 构建钩子风险分类

`[DESIGN]` 只识别 `ExtraCommands`，它是当前候选认为可能承载构建前/后操作的容器：

- 工程级：`Project/ExtraCommands` 或 `Build/ExtraCommands`，二者只允许一个。
- 目标级：`Target/ExtraCommands`，最多一个。
- `Add@before` 计数为前操作；`Add@after` 计数为后操作。
- `Mode@after` 只作为模式元数据忽略，不执行。
- 多个容器、未知子元素、未知属性、同时有 `before` 和 `after`、两者都没有、空命令、子元素、非空文本 → `UNSUPPORTED_STRUCTURE`。
- `HasMisplacedExtraCommands` 会拒绝出现在 `Project`/`Build`/`Target` 之外的 `ExtraCommands`（例如藏在 `Compiler` 或 `Extensions` 中）；`HasMisplacedHookElements` 会拒绝 `ExtraCommands` 之外带 `before`/`after` 的 `Add` 或带 `after` 的 `Mode`，避免钩子形状元素被静默忽略。
- 当前只解析**选中目标**的 `ExtraCommands`；其他目标的目标级钩子不进入结果。该设计假设显式目标构建只执行该目标；如果原厂工具忽略目标、构建全部目标或存在目标依赖，A04.1 必须重新审查并扩大检查范围。

风险标记：

| 标记 | 触发条件 | 解释 |
|---|---|---|
| `NoBuildHooks` | 工程级与目标级都没有钩子 | 仅表示“本解析器没看见钩子”，不是安全证明 |
| `ProjectPreBuildHook` | 工程级 `before` 计数 >0 | 工程级构建前操作 |
| `ProjectPostBuildHook` | 工程级 `after` 计数 >0 | 工程级构建后操作 |
| `TargetPreBuildHook` | 目标级 `before` 计数 >0 | 目标级构建前操作 |
| `TargetPostBuildHook` | 目标级 `after` 计数 >0 | 目标级构建后操作 |
| `IndirectScriptReference` | 钩子 token 含 `.bat/.cmd/.ps1/.sh/.py/.vbs/.js/.pl/.rb`，或解释器名（cmd、powershell、pwsh、bash、sh、python、wscript、cscript、node、mshta 等） | 间接脚本调用的启发式信号 |
| `PotentialDownloadReference` | token 含 `xmaker`、`downloader`、`.xm`、`.dcf`，或词 `download/flash/burn/erase/autostart` | 可能存在下载联动的启发式信号 |
| `UnknownMacro` | 钩子含未知 `$(...)`、任意 `%VAR%` 或未知 `$VAR` | 未知宏 |
| `UnknownHookBehavior` | 任意工程级或目标级钩子存在 | 钩子正文未被解析为命令，行为仍未知 |
| `OutputNotDeclared` | 选中目标没有 `output` | 产物声明缺失 |

“工程结构无法可靠识别”不是 finding，而是直接失败：根名/命名空间不符 → `UNSUPPORTED_ROOT`；Project/Build/Target/ExtraCommands 的未知子元素、未知属性、多容器、非法钩子结构、隐藏 `ExtraCommands` 或隐藏钩子形状的 `Add`/`Mode` → `UNSUPPORTED_STRUCTURE`。失败结果不返回部分元数据，避免下游把“解析了一半”当作可用工程。

分级原则：

- 标记是“观察”，不是“结论”。`PotentialDownloadReference` 不代表实际会下载；`NoBuildHooks` 不代表构建安全；`IndirectScriptReference` 不代表脚本一定执行。
- 任何钩子正文都未解析成命令行，也未执行。即使没有命中脚本/下载/宏信号，钩子内容仍是未知行为。
- `RequiresManualReview` 恒为 `true`，`StaticAnalysisOnly` 恒为 `true`。结果没有“可以安全执行”的布尔字段，避免下游误用。
- 不通过某个工具名的字符串匹配直接宣称工程安全或可下载。`xmaker`、`postbuild.bat` 等只作为合成风险素材。

`[FACT]` Plan.md 的 ADR-03 明确要求编译前检查工程钩子；A04.0 明确未排除自动下载联动前不开放真实编译。
`[ASSUME]` `ExtraCommands` 是否就是真实 Code::Blocks 唯一的构建前/后钩子容器、`Mode after=always` 的准确语义、钩子的工作目录/环境/失败传播，均需原厂环境确认。真实工程可能还有本候选未识别的钩子机制。

## 8. 模拟构建状态机

`[DESIGN]` `AbBuildDecision.Evaluate` 是纯函数。输入模型：

| 字段 | 类型 | 含义 |
|---|---|---|
| `TaskGeneration` | `int` | 本任务代次，必须 ≥1 |
| `ResultGeneration` | `int` | 结果声明的代次；不等于任务代次即迟到/错代 |
| `TargetName` | `string` | 显式目标名；不允许路径字符、冒号、控制字符、首尾空白、`.`、`..`、>128 |
| `Disposition` | `NotRequested` / `Rejected` / `AwaitingConfirmation` / `ApprovedSimulated` | 运行前处置 |
| `StartState` | `NotStarted` / `Running` / `Completed` / `Failed` / `Cancelled` / `TimedOut` / `Unknown` | 模拟开始状态；`ApprovedSimulated` 时只允许 `NotStarted`/`Running`，其余启动态为 `InvalidInput` |
| `EndState` | 同上 | 模拟结束状态 |
| `ExitCode` | `int?` | 模拟退出码；`null` 表示未观察到 |
| `CancellationRequested` | `bool` | 已请求取消，不等于已确认 |
| `CancellationConfirmed` | `bool` | 已确认取消；这是唯一可判 `Cancelled` 的依据 |
| `TimedOut` | `bool` | 观察窗口已超时 |
| `BeforeArtifact` | `AbArtifactMetadata?` | 构建前产物元数据；`null` 表示未提供快照 |
| `AfterArtifact` | `AbArtifactMetadata?` | 构建后产物元数据；`null` 表示未观察 |
| `SimulatedDigest` | `string?` | 模拟构建声明的产物摘要，64 位十六进制 |
| `SimulatedSizeBytes` | `long?` | 模拟构建声明的产物大小，≥0 |

`AbArtifactMetadata`：

| 字段 | 含义 |
|---|---|
| `Exists` | 该快照时产物是否存在 |
| `TargetName` | 产物归属目标；成功判定要求与请求目标精确一致 |
| `SizeBytes` | 字节数；存在但未知时为 `null` |
| `ContentDigest` | 64 位十六进制内容摘要；不计算，只接收 |
| `ModifiedAt` | 修改时间；只用于“仅时间变化”判断 |

主状态（17 个：15 个要求状态 + `InProgress` + `InvalidInput`）：

| 状态 | 代码 | 是否终态 | 是否适用于本任务 | 可报模拟构建成功 |
|---|---|---|---:|---:|
| `InvalidInput` | `INVALID_ARGUMENT` | 是 | 否 | 否 |
| `NotStarted` | `BUILD_NOT_STARTED` | 是 | 是 | 否 |
| `Rejected` | `BUILD_REJECTED` | 是 | 是 | 否 |
| `AwaitingConfirmation` | `BUILD_AWAITING_CONFIRMATION` | 否 | 是 | 否 |
| `InProgress` | `BUILD_IN_PROGRESS` | 否 | 是 | 否 |
| `Failed` | `BUILD_FAILED` | 是 | 是 | 否 |
| `Cancelled` | `BUILD_CANCELLED` | 是 | 是 | 否 |
| `TimedOut` | `BUILD_TIMED_OUT` | 是 | 是 | 否 |
| `Unknown` | `BUILD_RESULT_UNKNOWN` | 是 | 是 | 否 |
| `ArtifactMissing` | `ARTIFACT_MISSING` | 是 | 是 | 否 |
| `ArtifactEmpty` | `ARTIFACT_EMPTY` | 是 | 是 | 否 |
| `OnlyStaleArtifact` | `ARTIFACT_ONLY_STALE` | 是 | 是 | 否 |
| `TimestampOnly` | `ARTIFACT_TIMESTAMP_ONLY` | 是 | 是 | 否 |
| `DigestChanged` | `ARTIFACT_DIGEST_CHANGED` | 是 | 是 | 否 |
| `TargetMismatch` | `TARGET_MISMATCH` | 是 | 是 | 否 |
| `StaleGeneration` | `RESULT_STALE_GENERATION` | 是 | 否 | 否 |
| `SucceededSimulated` | `BUILD_SUCCEEDED_SIMULATED` | 是 | 是 | 是（仅模拟） |

状态图（主路径）：

```text
InvalidInput
NotStarted / Rejected / AwaitingConfirmation
        │
        ▼
StaleGeneration ──（仅 Approved 且代次不符）
        │
        ▼
Cancelled ──（CancelConfirmed）
        │
        ▼
TimedOut ──（TimedOut 或 EndState=TimedOut）
        │
        ▼
Unknown ──（未确认取消、EndState=Cancelled、EndState=Unknown、缺退出码等）
        │
        ▼
Failed ──（EndState=Failed 或退出码非 0）
        │
        ▼
ArtifactMissing / ArtifactEmpty / TargetMismatch
        │
        ▼
OnlyStaleArtifact / TimestampOnly
        │
        ▼
DigestChanged ──（内容变化但没有模拟输出声明）
        │
        ▼
SucceededSimulated ──（所有门禁 + 声明匹配）
```

`DigestChanged` 与 `SucceededSimulated` 的区别：

- `DigestChanged` 只表示“构建前后摘要不同，但没有可匹配的模拟输出声明”，因此不能报构建成功。
- `SucceededSimulated` 要求：退出码 0、目标匹配、产物存在且非空、构建前有基线、内容确有变化（摘要变化或新产物）、至少一个模拟声明存在且全部匹配。
- 内容变化本身不是下载成功证据；`DownloadOutcomeInferred` 恒为 `false`。

## 9. 构建结果判定优先级

`[DESIGN]` 判定顺序是固定且可测试的：

1. **输入校验**：空请求、非法目标名、代次 <1、非法枚举、非法摘要/大小、非法快照结构 → `InvalidInput`。
2. **运行前处置**：`NotRequested`/`Rejected`/`AwaitingConfirmation` 必须没有运行证据；否则 `InvalidInput`。
3. **错代结果**：仅对 `ApprovedSimulated`，`ResultGeneration != TaskGeneration` → `StaleGeneration`，`AppliesToTask=false`。在取消/超时之前丢弃，防止别的任务翻转本任务。
4. **已确认取消**：`CancellationConfirmed` → `Cancelled`，即使结束状态是 Completed、退出码 0、产物已变化。
5. **超时**：`TimedOut` 或 `EndState=TimedOut` → `TimedOut`。即使有迟到的 Completed/退出码 0，也不改判。
6. **未确认取消**：
   - `EndState=Cancelled` 但没有确认 → `Unknown`；
   - `CancellationRequested` 且 `EndState=Completed` → `Unknown`，不报成功；
   - `EndState=Failed` 仍按显式失败处理（`Failed`）。
7. **结束状态**：`NotStarted` → `NotStarted`；`Running` → `InProgress`；`Failed` → `Failed`；`Unknown` → `Unknown`。
8. **Completed 但退出码缺失** → `Unknown`；退出码非 0 → `Failed`。
9. **产物观察缺失**：`AfterArtifact=null` → `Unknown`；`After.Exists=false` → `ArtifactMissing`；后置产物存在但 `BeforeArtifact=null` → `Unknown`（没有基线）。
10. **目标归属**：后置产物目标缺失/不同 → `TargetMismatch`；构建前产物存在时目标缺失/不同也 → `TargetMismatch`。
11. **产物大小**：存在但大小未知 → `Unknown`；大小为 0 → `ArtifactEmpty`。
12. **旧产物**：同摘要同大小同时间 → `OnlyStaleArtifact`；同摘要同大小但时间不同 → `TimestampOnly`；这些状态即使模拟声明匹配也不能成功。
13. **内容变化**：
    - 摘要变化 → `DigestChanged` 证据；
    - 新产物（构建前不存在） → `NewArtifact` 证据；
    - 仅大小变化、摘要不可用 → `SizeChanged` 证据，但不足以判成功 → `Unknown`。
14. **声明匹配**：没有 `SimulatedDigest` 和 `SimulatedSizeBytes` 时，摘要变化 → `DigestChanged`，新产物 → `Unknown`；有声明时，所有提供的声明必须与观察值一致，否则 `Unknown`。
15. **全部通过** → `SucceededSimulated`。

优先级特例：

- 已确认取消高于超时：同时出现时 `Cancelled`。
- 错代结果高于已确认取消：别人代次的“取消”不能终止本任务。
- 运行前处置高于错代检查：已拒绝的任务不会因为一个错代结果变成别状态。
- 超时高于未确认取消。
- 任何自动重试都不允许：`AutomaticRetryPermitted` 恒为 `false`；重试必须是新的显式请求、新任务代次。

## 10. 旧产物识别策略

`[DESIGN]` 旧产物识别基于调用方提供的构建前/后快照，不读取文件、不计算哈希：

| 构建前 | 构建后 | 证据 | 判定 |
|---|---|---|---|
| 不存在 | 存在且非空 | `NewArtifact` | 可作为模拟成功的“新产物”证据；仍需声明匹配 |
| 存在 | 不存在 | `Missing` | `ArtifactMissing` |
| 存在 | 存在、摘要相同、大小相同、时间相同 | `OnlyStale` | `OnlyStaleArtifact` |
| 存在 | 存在、摘要相同、大小相同、时间不同 | `TimestampOnly` | `TimestampOnly` |
| 存在 | 存在、摘要不同、大小相同 | `DigestChanged` | 无声明 → `DigestChanged`；声明匹配 → 可成功 |
| 存在 | 存在、摘要相同、大小不同 | 不一致 | `InvalidInput`（同一内容哈希不能对应不同大小） |
| 存在 | 存在、摘要不可用、大小不同 | `SizeChanged` | `Unknown`，不凭大小判成功 |
| 存在 | 存在、摘要不可用、大小相同、时间不同 | `TimestampOnly` | `TimestampOnly` |
| 存在 | 存在、摘要不可用、大小相同、时间相同 | `OnlyStale` | `OnlyStaleArtifact` |

原则：

- 退出码 0 不等于产物有效。
- 产物存在不等于本次编译生成。
- 修改时间变化不等于内容变化。
- 内容变化不等于本次构建产出，更不等于下载成功。
- 没有构建前快照时，无法证明新鲜度 → `Unknown`。
- 模拟声明（摘要/大小）是“构建声称产出了什么”，不是“文件系统事实”；两者不一致时 `Unknown`，不把声明当成功。
- 摘要比较忽略大小写；摘要格式固定为 64 位十六进制，不接受任意字符串。
- 不计算摘要、不访问文件、不读取文件时间；所有元数据由调用方合成或注入。

`[ASSUME]` 真实构建工具的退出码、后置钩子失败传播、文件系统时间戳精度、输出复制/改名、缓存和杀毒软件写入延迟都可能影响“新鲜度”判断；本轮不验证。

## 11. 取消及超时语义

`[FACT]` `Doc/Development/DownloaderCases.md` 已明确：取消请求不等于取消确认；超时是结果未知，不是失败；取消后的迟到完成不能翻转成功；超时不允许自动重放/重试。B06-B 沿用这些原则，但不实现日志解析或下载器。

`[DESIGN]` 本候选的语义：

- 只有 `CancellationConfirmed=true` 才返回 `Cancelled`。
- 只有 `CancellationRequested=true`、没有确认：
  - `EndState=Completed` → `Unknown`；
  - `EndState=Cancelled` → `Unknown`；
  - `EndState=Failed` → `Failed`（显式失败仍可确认）；
  - `EndState=Running` → `InProgress`；
  - `EndState=NotStarted` → `NotStarted`。
- 已确认取消是终态；之后任何 Completed/退出码 0/摘要变化都不改变 `Cancelled`。
- 超时是终态 `TimedOut`；之后任何迟到成功/失败都不改变它。
- 同时有已确认取消和超时 → `Cancelled`（取消优先）。
- 错代结果先被丢弃，不能取消或完成当前任务。
- 不杀进程、不重启、不自动重试、不把“没有失败日志”当成功；本候选只做判定，不做进程控制。
- `AutomaticRetryPermitted` 恒为 `false`；即使 `Failed`，重试也必须由用户重新发起并产生新的任务代次。

`[ASSUME]` 真实 Code::Blocks/厂商工具在取消时是否真的停止子进程、是否仍写出部分产物、是否发出迟到的成功事件、超时后是否继续运行，均未验证。B06-B 只规定“收到什么事实时如何判定”，不声称已实现可靠的进程终止或资源清理。

## 12. 与现有 DuCom 架构的关系

`[FACT]` 当前架构约束来自 `Doc/Development/Plan.md`：

- ADR-03：Code::Blocks/Downloader 路径只配置一次；profile 保存工程文件、target、固件相对路径、设备身份和恢复策略；使用可信可执行文件与参数数组；编译前检查工程钩子；任务顺序包含确认目标、暂停发送、租约交出、原厂工具执行、验证本次结果与释放、恢复原状态；超时不强杀、不重试、不把丢失日志当成功。
- A04.0：先离线项目分析与模拟器，不等 138 项 CLI 全量迁移；B06 先交静态审查；下一步隔离副本、断开硬件、用户另行批准验证后置钩子、xmaker、AutoStart 和输出新鲜度；未排除自动下载联动，不开放真实编译。
- ADR-02/A03：CLI 通过本机命名管道和固定命令工作，PID 不是身份认证；敏感操作不能仅凭管道请求授权。B06 没有新增任何命令、管道或权限入口。

`[DESIGN]` 本轮与现有架构的隔离：

- 两个候选类型都在 `DuCom.ViewModels` 命名空间，但都是 `internal`，没有 `CommandSpec`、`CommandRegistry`、`DispatchRemoteAsync`、`MainViewModel`、`CompositionRoot`、`App`、CLI、Control、插件、SDK、串口、租约或 BES 引用。
- 没有修改 `MainViewModel.Commands.cs`、`App.StartupArguments.cs`、`CompositionRoot.cs`、`DuCom.csproj`、CLI 帮助、资源文件、项目文件、发布脚本或 `.workbuddy`。
- 没有新增依赖；测试使用现有 xUnit 和 `InternalsVisibleTo`。
- 没有生产注册，因此 GUI 和 CLI 都看不到 B06 能力；`commands.list` 不会出现新 ID。
- 没有长任务、后台线程、计时器、网络监听、文件监视或进程启动。

与未来 A04.1 的关系：

- B06-A 是“构建前静态门禁候选”，不是构建执行器。它只能告诉宿主：解析到了什么目标、声明了什么输出、发现了哪些钩子风险；不能证明“可以编译”。
- B06-B 是“结果判定候选”，不是日志解析器、下载器或发布门禁。它只能对宿主提供的合成事实做分类；不能证明“编译成功”或“下载成功”。
- 两者都不改变 ADR-03 的任务顺序；未来接线仍必须先确认目标、确认原状态、暂停发送、取得租约并交出串口，再执行原厂工具，最后验证结果与恢复。
- A01 Worker 仍阻塞正式发布；本轮不触碰 A01、不跑插件测试套件。

## 13. 后续 A04.1 接线需要解决的事项

以下事项在 A04.1 之前必须由架构师冻结，不能由执行者在本单内自行扩大：

1. **真实 .cbp 兼容性**：Code::Blocks 版本范围、`FileVersion`、命名空间、`Environment`、虚拟目标、工作区 `.workspace`、多项目、插件扩展、真实 `ExtraCommands` 位置和 `Mode` 语义。
2. **目标模型**：真实目标名大小写规则、同名目标、Debug/Release 之外的配置、目标继承、目标级编译器/链接器覆盖、目标输出扩展名和 `prefix_auto`/`extension_auto`。
3. **路径约束**：项目根规范化、`Path.GetFullPath` 后的根内约束、符号链接/ junction/重解析点、大小写、长路径、UNC、保留设备名、输出复制/改名/清理。
4. **工具链可信解析**：`compiler` 标识到可信可执行文件的映射、版本、PATH/环境、响应文件、include/lib 路径、编译器插件；禁止任意程序路径和任意参数拼接。
5. **钩子授权与执行**：真实钩子正文展示、逐条允许/拒绝、工作目录、环境、shell、超时、stdout/stderr、退出码、失败是否中止、`after=always`、钩子是否可能触发下载；禁止把钩子字符串交给通用 shell 执行。
6. **任务编排**：显式目标、无回退、进程树、取消确认、超时、迟到事件、任务代次、结果归属、串口租约交出与恢复、失败/取消后的清理。
7. **证据模型**：构建前/后快照的获取时刻、文件身份、摘要算法、大小、时间、目标绑定、工具身份、退出码、日志文件身份/偏移；摘要和日志不得伪造。
8. **编译与下载隔离**：如果真实工程的后置钩子会调用下载器，必须在构建前完成授权和串口让渡；不能先“仅编译”再发现已下载。若无法排除，必须把“仅编译”标为不支持。
9. **下载结果语义**：不得从构建产物摘要、退出码 0、设备枚举或耳机 SPP 回包推断下载成功；下载成功需要目标任务边界、目标端口下载起点、完成证据、工具退出和端口释放等独立证据。
10. **UI/CLI 接线**：显式参数、无 GUI 选中项回退、不在 UI 线程编译、长任务独立生命周期、取消/进度/终态、权限和审计；高频数据不走命令总线。
11. **安全与隐私**：钩子正文可能含路径、令牌、客户工程信息；日志和错误不得泄露；输入/响应限额；不引入反射、动态命令、网络监听或 P6+ 工作流。
12. **测试环境**：先隔离工程副本、断开硬件、禁止真实烧录；再另约测试设备验证端口、身份、释放、失败/取消恢复；真实厂商日志和协议表格不进入仓库或外部模型。

## 14. 原厂工具实际行为验证清单

`[ASSUME]` 以下全部未在本轮执行；必须由用户另行批准，在隔离副本、断开硬件的环境进行。清单只描述要观察的事实，不提供可执行的厂商命令行。

### 14.1 工程与目标

- Code::Blocks 的实际版本、工程 `FileVersion`、真实 `.cbp` 是否包含本候选白名单外元素。
- 工程名/目标名的实际大小写、空格、中文、重名规则。
- `Debug`/`Release`/自定义目标的实际继承关系；是否存在默认目标或虚拟目标。
- `riscv32-v3` 的实际含义、注册来源、对应编译器可执行文件和版本。
- 目标输出 `Option@output` 的实际解析：扩展名自动、前缀自动、输出目录、复制/改名/清理。

### 14.2 钩子

- 工程级与目标级是否都使用 `ExtraCommands`；是否还有其他钩子机制。
- 前/后钩子的工作目录、环境变量、shell、引号/转义、失败传播、退出码、`Mode after=always` 语义。
- 后置钩子是否调用 `postbuild.bat` 或其他脚本；脚本是否再调用 `xmaker`、`download.xm`、`app.dcf` 或 `AutoStart`。
- 仅执行构建时，是否可能实际触发下载、擦除、串口打开或设备重启。
- 钩子失败时，Code::Blocks 是否仍报构建成功；是否仍留下产物。
- 钩子是否读取客户路径、令牌、环境变量；日志是否泄露这些内容。

### 14.3 串口与下载

- 下载器/xmaker 是否需要串口；使用哪个 COM；是否与 DuCom 租约冲突。
- 设备身份、端口身份、左右耳/多端口关联、AutoStart 的实际行为。
- 下载开始的显式证据、完成证据、失败/取消/超时语义、端口释放时刻。
- 失败/取消后是否残留进程、端口占用、半写产物。
- 构建成功与下载成功是否可以独立证明；是否存在“编译后自动下载”的隐藏联动。

### 14.4 产物新鲜度

- 构建前/后文件的路径、大小、摘要、时间、文件身份。
- 构建工具是否在退出后才写完产物；是否存在缓存、延迟写入、复制/改名。
- 退出码 0 但产物缺失/为空/旧/目标不匹配的实际案例。
- 失败后残留产物是否会被误认为本次成功。
- 取消/超时后的迟到成功/失败事件是否真实存在。

### 14.5 证据记录

- 记录工具版本、工程副本身份、目标、开始/结束时间、退出码、前后产物元数据、钩子是否执行、串口占用/释放。
- 不记录客户固件内容、设备日志、产测协议表格或私有源码。
- 任何未知行为保留人工确认，不自动降级为“成功”。

## 15. 尚未确认的厂商协议和假设

| 编号 | 假设 | 影响 | 处置 |
|---:|---|---|---|
| A1 | 真实 `.cbp` 结构与本白名单一致 | 解析可能误拒真实工程 | 隔离副本验证后扩充白名单 |
| A2 | `ExtraCommands` 是唯一构建钩子容器 | 可能漏掉其他钩子机制 | 真实工程人工检查；未知结构拒绝 |
| A3 | `Add@before`/`after` 分别为前/后钩子 | 钩子方向可能误判 | 原厂环境观察执行顺序 |
| A4 | `Mode after=always` 不影响安全结论 | 失败后仍可能执行后置操作 | 原厂环境验证失败传播 |
| A5 | `riscv32-v3` 对应可信厂商编译器 | 工具链可能无法解析或不可信 | 冻结编译器映射与版本 |
| A6 | `Option@output` 能代表最终固件路径 | 实际产物可能被复制/改名/扩展名自动 | 构建前后快照验证 |
| A7 | `postbuild.bat` 由 Code::Blocks 调用 | 也可能由外部包装脚本调用 | 真实工程/工具链观察 |
| A8 | `xmaker` 是下载工具且 `download.xm`/`app.dcf` 参与下载 | 也可能只是配置/日志/其他用途 | 原厂环境验证；不得凭名称断言 |
| A9 | `AutoStart` 与下载/设备启动相关 | 可能触发自动下载或重启 | 隔离环境观察 |
| A10 | 退出码 0 与产物有效性、下载结果可靠相关 | 可能过早报成功 | 保留 B06-B 门禁；真实日志另验 |
| A11 | 文件时间/摘要能稳定识别本次产物 | 缓存、时钟、复制可能干扰 | 采集构建前后完整元数据 |
| A12 | 取消/超时后存在可识别的迟到事件 | 事件可能丢失或无任务号 | 不翻转终态；超时不重试 |
| A13 | 目标名大小写/重名规则与当前保守拒绝兼容 | 真实工程可能使用大小写变体 | 原厂环境确认后再放宽 |
| A14 | 构建与下载可以分离为“仅编译” | 后置钩子可能自动下载 | 未排除前禁止真实编译 |
| A15 | 耳机 SPP/协议回包可替代原厂下载验收 | 不能替代 | 明确拒绝该推断 |

未确认事项的共同处置：

- 不用字符串匹配替代原厂验证。
- 不把合成 XML 的解析成功写成真实蓝讯工程编译成功。
- 不把产物摘要变化写成下载成功。
- 不把“没有发现钩子”写成“工程安全”。
- 任何未知行为保留人工核验状态；B06 结果永远不是执行许可。

## 附录 A：合成测试覆盖

`[DESIGN]` 测试全部使用合成 XML、内存元数据和固定时间，不访问文件、串口、厂商程序或真实工程。

| 测试类 | 用例数 | 覆盖重点 |
|---|---:|---|
| `AbProjectInspectionTests` | 99 | 单/多目标、显式选择、缺失/重复/空白目标、未知/命名空间根、格式错误、空/超大输入、DTD/外部实体、中文与 XML 转义、空格/分隔符/绝对/UNC/越界/宏路径、工程与目标钩子、间接脚本、潜在下载、未知宏、未知钩子行为、输出缺失/歧义、结构白名单、目标上限、无泄露 |
| `AbBuildDecisionTests` | 67 | 未开始/拒绝/待确认/进行中、失败/取消/超时/未知、产物缺失/为空/旧/仅时间/摘要变化/目标不匹配/错代、退出码 0 非成功、无基线、声明匹配/不匹配、取消/超时迟到事件、非法输入、无自动重试/无下载推断 |
| 合计 | 166 | 全部通过 |

代表性合成用例（全部为虚构输入，不是客户工程）：

| 用例 | 合成输入 | 预期 |
|---|---|---|
| 正常单目标 | 根 `CodeBlocks_project_file`；Project title `app`；Target `Debug`；output `bin\Debug\app.bin`；compiler `riscv32-v3` | `OK`，目标 `Debug`，输出 `bin/Debug/app.bin` |
| 多目标显式选择 | `Debug` 与 `Release` 两个 Target；请求 `Release` | 选中 `Release`，不选 Debug |
| 目标缺失 | 只有 `Debug`；请求 `Custom` | `TARGET_NOT_FOUND`，无回退 |
| 重复目标 | 两个 `Debug`，或 `Debug` + `debug` | `TARGET_DUPLICATE` |
| 空白目标 | `title=""` 或无 title | `TARGET_BLANK` |
| 空 XML | `""` / 纯空白 | `XML_EMPTY` |
| DTD / 外部实体 | `<!DOCTYPE ...>` 或含 `SYSTEM` 实体 | `XML_UNSAFE`，不解析外部资源 |
| 输入上限 | 262144 字节 / 262145 字节 | 前者 `OK`；后者 `INPUT_TOO_LARGE` |
| 目标上限 | 64 / 65 个 Target | 前者可选中；后者 `TARGET_LIMIT_EXCEEDED` |
| 中文名称 | 工程 `研发工程`，目标 `调试目标` | 名称保留，选择精确 |
| 越界路径 | `..\..\app.bin`、`bin\..\app.bin` | `OUTPUT_PATH_UNSAFE` |
| 未知宏路径 | `%SDK_ROOT%\app.bin`、`$(CUSTOM_DIR)/app.bin` | `OUTPUT_PATH_UNRESOLVED` |
| 工程级前钩子 | `Project/ExtraCommands/Add before` 文本含 `postbuild.bat` | `ProjectPreBuildHook` + `IndirectScriptReference` + `UnknownHookBehavior` |
| 目标级后钩子 | `Target/ExtraCommands/Add after` 文本含 `xmaker`、`download.xm` | `TargetPostBuildHook` + `PotentialDownloadReference` |
| 未知宏钩子 | `Add before` 文本含 `$(UNKNOWN_TOOL)` 与 `app.dcf` | `UnknownMacro` + `PotentialDownloadReference` |
| 旧产物 | 退出码 0；前后摘要/大小/时间相同 | `OnlyStaleArtifact`，不是成功 |
| 仅时间变化 | 退出码 0；同摘要同大小；时间不同 | `TimestampOnly`，不是成功 |
| 摘要变化无声明 | 退出码 0；摘要不同；无模拟声明 | `DigestChanged`，不是成功 |
| 已确认取消 | 取消确认 + 迟到 Completed/退出码 0 | `Cancelled`，迟到成功不翻转 |
| 超时 | 超时 + 迟到 Completed/退出码 0 | `TimedOut`，不自动重试 |
| 错代结果 | 任务代次 7，结果代次 6 | `StaleGeneration`，`AppliesToTask=false` |
| 目标不匹配 | 目标 `app`，产物归属 `other` | `TargetMismatch` |
| 产物缺失 | 退出码 0；后置产物 `Exists=false` | `ArtifactMissing` |
| 产物为空 | 退出码 0；后置大小 0 | `ArtifactEmpty` |
| 模拟成功 | 退出码 0；目标匹配；摘要变化；前后非空；声明匹配 | `SucceededSimulated`，`DownloadOutcomeInferred=false` |

验证结果（本轮实际命令与退出码见交付报告）：

- Release 解决方案完整重建：0 错误，12 条既有警告（`DuCom.SetupWizard` 9 条、`DuCom.App.Tests` 2 条既有 CA1725、`DuCom.Plugins.Tests` 1 条）；新增文件未引入新警告。
- `DuCom.App.Tests`：699/699 通过（基线 533 + 本轮 166）。
- `DuCom.Core.Tests`：首次 834/835，失败为 Plan.md 已记录的 `Telnet.ImmediateStopCannotClearDeferredAcceptLoopGeneration` 时序偶发；未修改测试或 Telnet，单测复跑 1/1 通过，全量复跑 835/835 通过（与基线一致）。
- 未运行插件测试套件；未启动 GUI；未访问 COM3/COM5/COM6；未运行 artifacts 中的设备诊断程序。

## 附录 B：与 B06 工单的逐项对照

| 工单要求 | 本轮实现 |
|---|---|
| 纯内存解析 `.cbp`，不读文件 | `AbProjectInspection.Inspect(string, string)`；无文件 API |
| 禁用 DTD/外部实体/外部资源 | `DtdProcessing.Prohibit`、`XmlResolver=null`、DTD 预扫描 |
| 输入 ≤256 KiB、目标 ≤64 | `MaxInputBytes`、`MaxTargets` |
| 显式目标，不猜 Debug | 精确 `Ordinal` 匹配；`TargetNotFound` 无回退 |
| 工程名、目标名、Build、Target、Debug/Release、编译器线索 | 结果字段与目标分类 |
| 工程级/目标级前后钩子 | `ExtraCommands` 双层级解析 |
| 不返回脚本正文/绝对路径 | 结果只有计数/信号/相对路径 |
| 风险分类：无钩子/前后钩子/间接脚本/下载联动/未知宏/未知行为/未知结构 | `AbProjectFindings` + `AbHookProfile` |
| 未知行为人工核验 | `RequiresManualReview=true`，无安全布尔字段 |
| 纯函数构建结果，无真实进程 | `AbBuildDecision.Evaluate`；无进程/文件 API |
| 15 个状态 | 17 个状态（含 `InProgress`/`InvalidInput`） |
| 退出码 0 不等于产物有效 | 退出码 0 后继续检查产物/目标/新鲜度 |
| 存在固件不等于本次生成 | 旧产物/仅时间变化/无基线 → 非成功 |
| 内容变化不等于下载成功 | `DownloadOutcomeInferred=false` |
| 取消后迟到成功不翻转 | `CancellationConfirmed` 优先；未确认取消 → `Unknown` |
| 超时不自动重试 | `TimedOut` 终态；`AutomaticRetryPermitted=false` |
| 测试独立预期 | 测试直接调用候选函数，期望值手写 |
| 不改已有文件、不接生产 | 仅新增五个文件；无注册/CLI/项目文件改动 |

## 附录 C：本轮明确未做的事

- 未读取客户固件、客户源码、真实 `.cbp`、真实下载配置、设备日志、产测协议表格。
- 未启动 Code::Blocks、厂商编译器、xmaker、Downloader、postbuild.bat 或任何固件工具。
- 未访问 COM3、COM5、COM6 或任何真实串口/耳机。
- 未运行 `artifacts` 中的设备诊断程序。
- 未注册生产命令、未修改 `MainViewModel.Commands`、`CompositionRoot`、CLI、Control、插件、SDK、项目文件、资源或发布脚本。
- 未运行插件测试套件、GUI、打包、发布、提交、推送、重置或切分支。
- 未声称任何真实蓝讯工程编译成功、下载成功、设备启动成功或串口已释放。

最终结论由架构师独立复跑和审核；本文件不自签 PASS。
