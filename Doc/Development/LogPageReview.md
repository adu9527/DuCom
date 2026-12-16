# B04 日志只读分页候选 · 授权、预算与接入评审

> 结论先行：本轮只交付离线候选与合成数据测试。`log.tail` / `log.next` **没有**接入
> `MainViewModel.ControlCommands`、CompositionRoot、CLI、DuCom.Control 或任何生产启动路径；
> 当前产品的 `commands.list` 和 CLI 帮助仍然没有日志读取入口。候选中的授权、句柄和游标
> 只是注入式模拟边界，不是生产认证、令牌服务或脱敏方案，不能据此宣称 D05 放行或实机通过。

- 基线：`main` `437c244` 加当前未提交工作树；本单开始前 `git status --short --branch -uall`
  只记录既有成果，未重置、暂存、提交或切换分支。
- 新增文件仅五个：`LogPageCommands.cs`、`LogPageBudget.cs`、两个测试文件、本文件。
- 数据：全部为测试内存合成数据。未读取真实日志、串口、文件、客户工程、设备实例 ID 或
  原厂工具输出；未启动 GUI、未打包、未运行插件测试套件。
- A03.2 的 `--enable-control --allow-serial-read` 只放行四个串口/会话只读查询
  （`Doc/Development/Plan.md:56-62`，`DuCom/src/DuCom/CompositionRoot.cs:55-71`，
  `DuCom/src/DuCom/App.xaml.cs:82-84`）。本单的日志授权是独立模拟边界，不能复用该开关。

## 1. 候选契约

### 1.1 命令与访问级别

| ID | usage | 访问级别 | 同步 |
|---|---|---|---|
| `log.tail` | `log tail <handle> <limit>` | `ReadOnly` | 是 |
| `log.next` | `log next <handle> <cursor> <limit>` | `ReadOnly` | 是 |

实现位置：`DuCom/src/DuCom/ViewModels/LogPageCommands.cs:58-74`。复用现有
`CommandSpec`、`CommandRegistry`、`CommandAccess.ReadOnly`、`Reply` 与
`DispatchRemoteAsync`（`DuCom/src/DuCom.Control/Commands.cs:12-24`、`:28-42`、`:82-102`），
没有新增总线、异步查询、后台线程或缓存。

### 1.2 注入边界

`LogPageCommands.Create(ILogPageSource source, LogPageCursorTable cursors)`
（`LogPageCommands.cs:58-74`）只接受注入的模拟授权源和有界游标表。候选本身不创建隐藏的
游标状态；测试通过 `LogPageTestSupport.Registry` 显式注入这两者。

- `source.IsEnabled`：宿主是否显式开启模拟读取。为 `false` 时返回空 spec 数组，命令既不
  被发现也不可执行。
- `source.CheckGrant(handle)`：返回 `Missing` / `Active` / `Revoked`。每次有效请求先调用，
  `Missing` → `PERMISSION_DENIED`，`Revoked` → `AUTHORIZATION_REVOKED`，均不调用
  `ReadSnapshot`。
- `source.ReadSnapshot(handle)`：只在 `Active` 后调用一次，返回有界快照。候选不再把
  `MainViewModel`、`IWorkspaceSession`、`SerialPort`、文件路径或内部运行时 ID 传给提供者。
- `cursors.Issue` / `cursors.TryResolve`：由注入的有界表签发和解析不透明游标；表只保存
  `(handle, generation, position)`，不保存日志正文。句柄归属由 `source.CheckGrant` 验证，
  游标归属由该表验证。

`handle` 与 `cursor` 都只接受 ASCII 字母、数字、下划线、短横，长度 1–64
（`LogPageBudget.cs:62-78`）。`limit` 只接受规范 ASCII 十进制 1–100，禁止前导零
（`LogPageBudget.cs:80-106`）。任何参数错误在授权检查与快照读取之前返回
`INVALID_ARGUMENT`（`LogPageCommands.cs:78-83`、`:151-157`）。

### 1.3 成功响应字段白名单

```json
{
  "lines": ["..."],
  "count": 1,
  "truncated": false,
  "nextCursor": "c........"
}
```

匿名类型显式投影（`LogPageCommands.cs:331-351`）；没有直接序列化快照、ViewModel、
路径、设备信息或异常。`nextCursor` 为空表示 tail 的空快照；next 在末尾空页时原样返回
调用方游标，保证空页不前移。

### 1.4 tail / next 语义

- `tail` 返回**最新后缀**。从快照末尾向前累积，最多 `limit` 段，且完整 Reply 的
  UTF-8 ≤ 32768 字节。早期段被丢弃时 `truncated=true`；被丢弃的早期段**不能**通过
  返回的 `nextCursor` 再读，候选不承诺向前补读（`LogPageCommands.cs:103-146`）。
- `next` 返回游标之后的**最早前缀**。游标位置是“最后已返回段之后”的段序号；返回页
  从该位置开始，按旧到新，最多 `limit` 段，预算不足时截断并前移
  （`LogPageCommands.cs:192-239`）。
- 空快照 tail 返回 `lines=[]`、`count=0`、`truncated=false`、`nextCursor=null`
  （`LogPageCommands.cs:98-101`）。next 在游标等于快照末尾时返回空页、`truncated=false`、
  原游标（`LogPageCommands.cs:228-231`）。
- `truncated` 只表示“当前页因数量或字节预算遗漏了本可继续返回的段”，不表示未来不会
  有新日志；也不保证遗漏段仍可补读。
- 段是基本单位：同一逻辑行的多个 `StoredLine` 段不会被合并、拆分或重新排序；候选不把
  段数宣称为逻辑行数。

### 1.5 错误码

| 错误码 | 触发条件 | 内容读取 |
|---|---|---|
| `INVALID_ARGUMENT` | 参数数量、句柄/游标格式、limit 格式非法 | 0 次 |
| `PERMISSION_DENIED` | 句柄未授权；或页内段未标记为可公开 | 授权检查 1 次；撤销/未授权时快照 0 次 |
| `AUTHORIZATION_REVOKED` | 已授权句柄被撤销 | 快照 0 次 |
| `CURSOR_EXPIRED` | 游标未知、跨句柄、位置越界或游标位置之前已淘汰 | 跨句柄/未知游标在读取前拒绝；淘汰需读取一次有界快照 |
| `SESSION_CHANGED` | 游标绑定的会话代次与当前快照不同 | 读取一次有界快照 |
| `SNAPSHOT_TOO_LARGE` | 段数 >256、单段字符 >16384、总字符 >262144 | 读取一次有界快照 |
| `LINE_TOO_LARGE` | 第一条必需段单独超过 32768 字节 | 读取一次有界快照；不跳过该段 |
| `INVALID_CONTENT` | 快照含非法 UTF-16 代理项 | 读取一次有界快照；整页拒绝 |
| `COMMAND_FAILED` | 提供者抛错、返回 null 或内部快照结构非法 | 由现有注册表统一吞掉异常文本 |
| `CANCELLED` | 调用前 token 已取消 | 0 次 |

`CURSOR_EXPIRED` 同时覆盖“游标失效”和“数据已淘汰”，是 B04-A 明确要求的对外码；
候选内部通过位置与 `FirstSequence` 区分原因，但不把保留细节返回给客户端。若架构师
希望在线上区分这两个原因，需要单独评审新错误码，不能在 B04 自行扩展协议。

实现顺序是：参数 → 授权 → 游标句柄绑定（仅 next）→ 一次有界快照 → 输入硬限/UTF-16 →
会话代次/位置 → 页选择。因此 257 段快照即使游标代次已经变化，也先返回
`SNAPSHOT_TOO_LARGE`；这是“输入上限无条件生效”的选择，测试
`SnapshotSizeLimitIsCheckedBeforeGenerationMismatch` 锁定该行为。

## 2. 日志原始数据接收路径

调用关系（RX）：

```text
ISerialTransport 读取
  -> ReceivePipeline / ReceiveSessionSink.ProcessAsync
  -> StatefulReceiveFormatter.Append
  -> ReceiveSessionSink.CommitAsync
  -> BudgetedLineStore.AppendReceiveSegment / AppendContinuation / CompleteContinuation
  -> SessionLogWriter.WriteBatchAsync（磁盘日志，独立路径）
  -> SessionTapHub.PublishReceive（显示/辅助 tap，独立路径）
```

- `DuCom/src/DuCom.Core/Sessions/ReceiveSessionSink.cs:37-54`：`ProcessAsync` 先发布 raw tap
  （`:39`），再在 formatter 锁内追加格式化行（`:43-46`），最后发布 display tap（`:47`）。
- `ReceiveSessionSink.cs:137-201`：`CommitAsync` 对每条格式化行决定是否进入显示存储；
  `:155-156` 调 `_lineStore.AppendReceiveSegment(_softWrappedLogicalId, ...)`，同一逻辑行
  的软换行续段在这里合并；`:89`、`:95`、`:151` 调 `CompleteContinuation`。
- `ReceiveSessionSink.cs:100-101`：TX 记录通过 `lineStore.Append(LineDirection.Tx, ...)`
  进入同一显示存储，同时发布 TX display tap。
- `ReceiveSessionSink.cs:196-200`：格式化记录独立写入 `SessionLogWriter`；写失败抛
  `IOException`，不会把显示存储当成磁盘日志成功。
- `DuCom/src/DuCom.Core/Storage/BudgetedLineStore.cs:28-36`：`Append` 创建新逻辑行；
  `:38-58` 的 `AppendReceiveSegment` 只允许在活动尾部续接，避免新 TX 行成为 reader 游标
  后继续段错误并入；`:60-74` 的 `AppendContinuation` 按逻辑 ID 追加。
- `BudgetedLineStore.cs:325-353`：`CreateLogicalLine` 按 `_maxSegmentCharacters` 把文本切成
  多个 `StoredLine`；`DuCom/src/DuCom.Core/Sessions/SerialSession.cs:17` 的
  `DefaultMaximumSegmentCharacters = 16 * 1024` 是该切分上限，`:78` 在构造时传入。
- 高频路径不经过命令总线：raw/display taps 由 `SerialSession.Taps.cs:27-31` 暴露，
  `SessionTapHub`/`SessionRawTapHub` 独立分发；B04 候选不引用这些类型。

## 3. 显示快照如何获取

GUI 的显示快照不是“完整日志”，而是从内存行存储按段拉取的投影：

- `DuCom/src/DuCom/ViewModels/MainViewModel.Rendering.cs:10-43`：`CompositionTarget.Rendering`
  触发 `OnCompositionRendering`；只有主窗口可显示/激活时才投影，工具窗口激活时可推迟
  重绘但继续接收。
- `MainViewModel.Rendering.cs:45-47`：`RefreshSessionDisplay` 在 `projectDisplay` 时调用
  `session.PullDisplaySnapshot(...)`，否则只 `RefreshStatus()`。
- `MainViewModel.Rendering.cs:68-104`：只投影 `SelectedSession` 与 `SelectedRightSession`
  （`:70-79`），并按会话数分配投影预算（`:88`）；慢投影会记录诊断（`:94-103`）。
- `DuCom/src/DuCom/ViewModels/SessionViewModel.DisplayProjection.cs:80-233`：
  `PullDisplaySnapshot` 先刷新连接状态（`:85`），用 `_renderedLastLogicalId` /
  `_renderedLastSegmentIndex` 组成 `LineCursor`（`:86-88`），正常路径调用
  `_session.GetDisplaySnapshot(cursor, MaximumSegmentsPerRender)`（`:111`），
  `MaximumSegmentsPerRender=128`（`:20`）。
- 欠载保护：当 pending 段/字符超限（`:90-91`）时改用
  `GetLatestDisplaySnapshot(PendingSegmentsLowWatermark, PendingCharactersLowWatermark)`
  并只取 128 段（`:96-99`）；阈值在 `:21-24`。
- 投影会跳过已渲染段（`:157-164`），对不可见行也先提交游标（`:166-183`），避免隐藏行
  在下一次快照重复投递；同一逻辑行且总长 ≤4096 时会把显示文本拼接到上一行
  （`:186-201`），这不是日志存储层的合并。
- `DuCom/src/DuCom/Services/SerialWorkspaceSession.cs:101-108`：把
  `GetDisplaySnapshot` / `GetLatestDisplaySnapshot` 转给 `SerialSession`；
  `DuCom/src/DuCom.Core/Sessions/SerialSession.Taps.cs:7-14` 再转给
  `BudgetedLineStore.SnapshotAfter` / `SnapshotTail`。
- `BudgetedLineStore.cs:145-195`：`SnapshotAfter` 先按逻辑 ID 二分定位，再按
  `(LogicalId, SegmentIndex)` 过滤，最多 `maximumSegments` 段。

**结论**：GUI 显示缓存只覆盖已投影的会话，且经过 ANSI/过滤器投影、可见行裁剪和 UI 刷新
节奏；不能把它当作“所有会话的完整日志”，也不能把 `VisibleLines.Count` 当作逻辑行数。

## 4. LineStoreSnapshot 的真实语义

`DuCom/src/DuCom.Core/Storage/LineStoreSnapshot.cs:3-9`：

```csharp
public sealed record LineStoreSnapshot(
    long? FirstLogicalId,
    long? LastLogicalId,
    long EvictedLineCount,
    IReadOnlyList<StoredLine> Lines);

public readonly record struct LineCursor(long LogicalId, int SegmentIndex);
```

- `FirstLogicalId` / `LastLogicalId` 是**逻辑行 ID**，空存储为 `null`
  （`BudgetedLineStore.cs:137-141`、`:285-289`）。
- `Lines` 是当前存活逻辑行的**段扁平列表**，不是逻辑行列表；`Snapshot` 统计
  `Segments.Count` 后逐个复制（`BudgetedLineStore.cs:121-136`）。
- `EvictedLineCount` 统计被淘汰的**逻辑行数**，不是段数：`EvictOldest` 每淘汰一个
  `LogicalLine` 加 1（`:376-383`）；`Clear` 把当前 `LiveLineCount` 累加进去（`:90-99`）。
- `LineCursor.LogicalId` 是逻辑行 ID，`SegmentIndex` 是该逻辑行内的段序号
  （`LineStoreSnapshot.cs:9`）；不是文件偏移、字节偏移或游标令牌。
- `SnapshotAfter` 的比较规则在 `BudgetedLineStore.cs:178-183`：跳过逻辑 ID 更小的行，
  以及同一逻辑 ID 且段序号 ≤ 游标的段。
- `SnapshotTail` 按段数和字符数从尾部反向收集（`:251-283`），返回的 `Lines` 仍是段列表；
  它不会因为逻辑行边界而多取或少取整行。

B04 候选使用自己的 `LogPageSnapshot.FirstSequence + 段序号` 作为游标位置，不暴露
`LogicalId`/`SegmentIndex`，理由见第 5 节。

## 5. LineCursor 的逻辑行与分段索引

- `DuCom/src/DuCom.Core/Storage/StoredLine.cs:3-8`：`LogicalId`、`SegmentIndex`、
  `Direction`、`TimestampUtc`、`Text`、`IsTerminated`。
- `BudgetedLineStore.cs:325-353`：一条逻辑行按 `_maxSegmentCharacters` 切段；`SegmentIndex`
  从 0 递增。
- `BudgetedLineStore.cs:300-313`：续段追加到已有逻辑行时，从 `existing.Segments.Count`
  继续编号，不重置。
- `SessionViewModel.DisplayProjection.cs:14-15`、`:86-88`、`:216-217`：显示投影自己维护
  “最后渲染的逻辑 ID + 段索引”，并在每段提交后推进；`:166-183` 明确先提交游标再做
  可见性过滤，保证隐藏行不会被后续快照重复投递。
- `BudgetedLineStore.cs:145-195`：`SnapshotAfter` 的过滤是段粒度的；同一逻辑行内可以
  只返回部分段。

**候选选择**：`LogPageSnapshot` 只携带 `Generation`、`FirstSequence`、`Segments`，游标
绑定 `(handle, Generation, Position)`（`LogPageBudget.cs:141-175`、`LogPageCommands.cs:142`、
`:223-225`）。这样外部看不到逻辑 ID、段索引、文件偏移或运行时 ID；段顺序由
`FirstSequence + index` 表达。生产接线时适配器必须把 `LineStoreSnapshot` 的段顺序稳定
映射为这个序号，并在清空/轮转/重建时更换 `Generation`；同一 generation 内必须是只追加
的段序列，不能插入、重排或替换已有位置，否则游标会出现重复或遗漏。

## 6. 日志清空、数据淘汰与内存预算

### 6.1 清空

- `DuCom/src/DuCom/ViewModels/MainViewModel.Commands.cs:16`：
  `ClearDisplayCommand` → `Workspace.ClearActiveDisplay()`。
- `SessionWorkspaceViewModel.cs:123`：`ClearActiveDisplay` → `ActiveSession?.ClearDisplay()`。
- `SessionViewModel.DisplayProjection.cs:268-280`：清空 `VisibleLines`、字符计数、投影器，
  并把 `_renderedLastLogicalId`/`_renderedLastSegmentIndex` 重置为 `null`/`-1`。
- `SerialSession.Taps.cs:16`：`ClearDisplay()` → `_lineStore.Clear()`。
- `BudgetedLineStore.cs:90-99`：`Clear` 把当前存活逻辑行数累加到 `_evictedLineCount`，
  清空列表和字节计数，但**不重置** `_nextLogicalId`；因此新日志逻辑 ID 继续增大，旧
  逻辑 ID 不会再出现。

**对游标的影响**：清空后，旧的 `LineCursor` 逻辑 ID 已不在存储中；`SnapshotAfter` 会从
当前第一条存活行开始返回，**不会**报告“中间缺了一段”。B04 候选因此要求生产适配器在
清空时更换 `Generation`，否则旧游标可能被当成有效并从新数据继续，造成跨清空的隐式
拼接。候选的 `SESSION_CHANGED` 检查在 `LogPageCommands.cs:180-183`。

### 6.2 淘汰与内存预算

- `BudgetedLineStore.cs:18-26`：构造参数 `maxTextBytes`、`maxSegmentCharacters`；
  `_effectiveMaxTextBytes` 可被内存压力下调（`:9-10`、`:101-115`）。
- `BudgetedLineStore.cs:315-323`：每次追加后 `while (_textBytes > _effectiveMaxTextBytes)`
  淘汰最旧逻辑行；`:376-383` 释放该行段列表并累加 `_evictedLineCount`；`:385-396` 在死
  前缀足够大时压缩列表。
- 显示预算：`DuCom/src/DuCom/Services/SettingsCatalog.cs:16-17` 默认日志轮转 40 MB、
  显示预算 64 MB；`SessionWorkspaceViewModel.cs:682`、`:752` 把显示预算夹在 16–512 MB。
- `SessionViewModel.DisplayProjection.cs:16-24`：可见段上限 10,000、可见字符 1,400,000；
  内存压力下降到 1,000 段/140,000 字符；pending 上限 4,096 段/2 MB；`:235-249`
  `TrimVisibleLines` 只裁可见投影，不删除 `BudgetedLineStore` 中的数据。
- 淘汰是逻辑行粒度，不是段粒度；一条逻辑行最多可含多个 16 KB 段。因此“段数”既不是
  逻辑行数，也不是磁盘文件行数。

**候选边界**：输入最多 256 段、单段最多 16,384 字符、总字符最多 262,144
（`LogPageBudget.cs:13-19`）。超过即 `SNAPSHOT_TOO_LARGE`，不静默裁剪
（`LogPageCommands.cs:285-312`）。通过校验的快照最多约 512 KB UTF-16 文本引用/字符，
候选再复制一次段引用数组（`:291-323`），不会持有真实日志或磁盘文件。

## 7. 会话重建、运行时代次与断线重连

- `DuCom/src/DuCom.Core/Sessions/SerialSession.Taps.cs:33-37`：
  `RuntimeId` 是 `SerialSession` 实例级 GUID，跨关闭/重开保持不变；`RuntimeGeneration`
  是当前传输运行时的代次，关闭时为 `null`，打开后为新的 GUID。
- `DuCom/src/DuCom/Services/SerialWorkspaceSession.cs:59-61`：原样转发二者；
  `DuCom/src/DuCom/Services/LeaseAwareWorkspaceSession.cs:13-14` 继续转发。
- `SessionWorkspaceViewModel.cs:693-717`：`CreateSession` 每次创建新的
  `SessionViewModel` 和新的 `SerialSession`；`RuntimeId` 因此是新的。
- `SessionWorkspaceViewModel.cs:719-743`：`RebuildClosedSessionAsync` 先 dispose 旧
  session，再 `CreateSession` 替换；`:734` 通知关闭，`:736-741` 插入替换并恢复分屏/选中。
- `SessionWorkspaceViewModel.cs:158-248`：`OpenPortAsync` 在已发现端口上重建/创建会话，
  打开失败不会返回 `IsOpen=true`。
- `DuCom/src/DuCom/Services/SessionProbeProvider.cs:160-168`：探针把 `RuntimeId` 传给
  变量监控，把显示拉取闭包绑定到捕获的会话；这说明运行时会话身份是内部概念，不能直接
  作为外部授权凭据。
- 断线：`DuCom/src/DuCom.Core/Ports/PortLifecycle.cs:224-232` 在传输断开且状态为
  `Open`/`Opening` 时发布 `Closed` 和故障消息；
  `SessionViewModel.Diagnostics.cs:61-104` 把 `PortLifecycleState.Open` 映射为
  `IsOpen`（`:71`），并在 `previousIsOpen && !IsOpen && HasFault` 时触发
  `ConnectionFaulted`（`:98-99`）。
- 设备移除/重连：`SessionWorkspaceViewModel.cs:435-456` 标记移除、异步关闭；
  `:499-515` 仅在会话仍存在、等待重连、非忙/非打开、端口重新出现且未重入时重建并打开。
  `:517-527` 关闭被移除端口的会话。

**对游标的含义**：断线关闭、会话重建、清空、日志轮转都应让旧游标失效。候选用
`Generation` 表达“同一句柄下的会话代次”；生产适配器必须在这些事件上更换 generation，
不能只依赖 `RuntimeId`（它跨关闭/重开不变）或 COM 名称。

## 8. 日志文件轮转与磁盘日志

- `DuCom/src/DuCom.Core/Logging/SessionLogWriter.cs:30-40`：默认
  `RotationBytes=40 MiB`、`QueueCapacity=4096`、`RotationEnabled=true`、
  `FolderQuotaBytes=LogFolderQuota.DefaultQuotaBytes`。
- `SessionLogWriter.cs:110-129`：`CreateSnapshotAsync` 通过有界 channel 请求一次
  “当前已创建文件 + 长度”快照；`:360-364` 在写循环中 flush 后返回
  `SessionLogFileSnapshot(Path, Length)`。
- `SessionLogWriter.cs:204-434`：单个后台写循环；`:367-419` 在记录会超过轮转大小时
  flush、dispose、保护旧段、创建新段并执行目录配额；`:436-464` 生成新文件名。
- `DuCom/src/DuCom.Core/Logging/LogFolderQuota.cs:7-17`：软配额 30 MB，活动/最近完整段受
  保护；`:79-120` 按最旧文件清理，锁定或消失文件跳过。
- `SessionLogWriter.cs:108` 的 `CurrentFilePath` 和 `:110-129` 的文件快照都包含完整路径，
  只能用于宿主内部；不能进入 B04 响应。

**候选不读文件**：`LogPageCommands` 没有任何 `File`/`Directory`/`SessionLogWriter` 引用；
`ILogPageSource` 只接收已授权句柄。生产接线若使用磁盘日志，必须单独评审全文件读取、
轮转边界、路径脱敏和慢磁盘风险，不能复用本候选的“内存段”语义。

## 9. GUI 显示缓存与磁盘日志的区别

| 维度 | GUI 显示缓存 | 磁盘日志 |
|---|---|---|
| 数据源 | `BudgetedLineStore` 的内存段 | `SessionLogWriter` 异步写出的格式化文本 |
| 范围 | 仅被 `PullDisplaySnapshot` 投影的选中会话；右侧分屏独立 | 每个打开会话自己的文件，轮转/配额 |
| 文本 | 经 ANSI 投影、高亮/过滤、可见行裁剪；可能把同一逻辑行显示文本拼接 | 原始格式化记录 + 换行；可能含部分行 |
| 容量 | 显示预算 16–512 MB；可见段/字符另有上限 | 轮转 40 MB/段，目录软配额 30 MB |
| 生命周期 | 清空/关闭/重建即变化 | 文件在会话关闭后仍可能存在 |
| 标识 | `LogLineViewModel` 的 `LogicalId`/`SegmentIndex` | 文件路径 + 偏移/长度 |

- `SessionViewModel.DisplayProjection.cs:34` 的 `VisibleLines` 是 `BatchObservableCollection`；
  `:63-78` 的搜索快照只复制可见行，并强制 `IsTerminated=true`，不是完整日志。
- `MainViewModel.LogFiles.cs:79`、`:102`、`:130` 的导出使用 `VisibleLines`，进一步证明
  GUI 可见行只是投影。
- `DuCom/src/DuCom.Core/LogAnalysis/LogAnalyzerFileLoader.cs:24-86`：静态文件分析会
  `FileStream` 全文件 `ReadLine`（`:48-50`），队列最多 `maximumRecords` 条（`:33`、
  `:68-69`），并把 `source.Path` 写入记录来源（`:55`）；`LogAnalyzerWindow.xaml.cs:128`
  甚至把完整文件路径作为 `AnalyzerSourceRow.Id`，`:979` 定义该行类型。**这些路径和全文件
  扫描都不能直接复用为 B04 的响应标识或读取路径。**
- 实时分析器 `LogAnalyzerWindow.xaml.cs:241-259` 用 `session.GetDisplaySnapshot(cursor,
  RealtimePullPageSize)` 拉取显示段；它仍然是显示投影，不是磁盘文件。

## 10. UI 线程边界与慢客户端

- 控制管道在 UI Dispatcher 上执行命令：
  `DuCom/src/DuCom/CompositionRoot.cs:55-71` 的 `StartLocalControl` 用
  `dispatcher.InvokeAsync(... DispatchRemoteAsync ..., DispatcherPriority.Normal, token)`
  （`:66-68`）；串口快照捕获在 `:60-64` 用 `dispatcher.VerifyAccess()` 保证 UI 线程。
- 会话集合是 `ObservableCollection<SessionViewModel>`（`SessionWorkspaceViewModel.cs:70-71`），
  没有跨线程锁；`VisibleLines` 也是 UI 绑定的可观察集合
  （`SessionViewModel.DisplayProjection.cs:34`、`:139-227`）。生产适配器必须在 UI
  Dispatcher 内同步复制基元/字符串，不能把集合或 `SessionViewModel` 引用带出 UI 线程。
- `DuCom/src/DuCom.Control/LocalPipe.cs:52-85`：单连接串行 accept；连接/读取总预算 3 秒
  （`:61`），命令执行预算 2 秒（`:66-75`），写回复用剩余 3 秒 token（`:76`）；
  格式错误、断开、JSON 异常或取消直接丢弃客户端（`:78-81`），不重试、不补发。
- `LocalPipe.cs:18-26`：写回复时用 `JsonSerializerOptions.Web` 序列化完整 `Reply`，
  并限制 65536 字节；`:28-37` 读取请求同样限制 65536。
- 慢客户端只占用控制管道循环，不会进入串口接收线程；但单连接设计意味着一个慢请求
  最多可让后续控制请求等待约 3 秒。B04 候选把成功页限制在 32768 字节，且不读全文件、
  不缓存，目的是把持有时间限制在一次有界快照复制 + 一次序列化内。
- **待接线实现**：生产适配器应在 Dispatcher 上尽快复制有界数据，然后释放 UI 线程；
  不得在 UI 线程 `Wait`/`.Result`，不得为日志查询启动轮询或后台定时器。

## 11. 用户如何明确授权单个日志会话

现状（A03.2）：

- `DuCom/src/DuCom/App.StartupArguments.cs:9-14`：`enable-control` 与
  `allow-serial-read` 是两个独立布尔开关，后者仅在前者为真时生效。
- `DuCom/src/DuCom/App.xaml.cs:82-84`：只有 `control.Enabled` 才启动本地控制；
  `CompositionRoot.cs:55-65` 只在 `allowSerialRead` 时注入串口快照提供者。
- `MainViewModel.Commands.cs:74-86`：生产注册表只有在 `capture` 非空时才追加
  `SerialSnapshotCommands.Create(capture)`；日志候选没有对应的生产分支。

B04 候选的模拟授权：

- `LogPageCommands.Create` 在 `source.IsEnabled=false` 时返回空数组
  （`LogPageCommands.cs:62-66`），所以默认既不发现也不执行。
- 每个有效请求先 `CheckGrant(handle)`（`:85-88`、`:156-159`），`Missing` 与 `Revoked`
  在读取快照前拒绝；测试用 `LogPageTestSource` 的 `GrantChecks`/`SnapshotReads` 证明
  拒绝路径零次内容读取（`LogPageCommandTests.cs` 的
  `PermissionDeniedAndRevokedNeverReadContent`、`DisabledHostDoesNotDiscoverOrExecuteLogCommands`）。

**生产建议（仅建议，未实现）**：

1. 新增独立启动开关（例如 `--allow-log-read`），与 `--enable-control`、
   `--allow-serial-read` 分开；默认关闭，关闭时不注册、不发现、不执行。
2. 用户对“哪个会话/哪段日志”做显式确认；不能用当前选中会话、COM 名、活动串口或
   串口列表授权替代。句柄由宿主签发，绑定会话身份 + 代次 + 授权范围，长度/字符集
   与候选一致。
3. 授权记录只保存在内存，进程退出即失效；不做真实令牌加密，不把令牌写入配置/日志。
4. 提供撤销入口；撤销后立即拒绝后续请求，并使在途快照/游标失效。
5. 审计只记录时间、命令、结果码、授权句柄的不可逆短标识；不记录日志正文、路径、
   设备实例 ID 或异常文本。

## 12. 如何安全撤销授权

候选行为：

- `LogPageTestSource.Revoke` 把 grant 置为 `Revoked`；下一次 `CheckGrant` 返回
  `Revoked`，`LogPageCommands.CheckGrant` 在调用 `ReadSnapshot` 前返回
  `AUTHORIZATION_REVOKED`（`LogPageCommands.cs:242-261`）。
- 已成功读取过的请求不会回滚，但撤销后的新请求不再取内容；测试
  `PermissionDeniedAndRevokedNeverReadContent` 验证 `SnapshotReads` 不增加。
- 游标表是有界 FIFO（容量 1024，`LogPageBudget.cs:19`、`:141-175`）；撤销/过期/淘汰
  后旧游标不会变成新的读取权限。

**生产建议**：

1. 撤销时同时：注销命令（或让命令返回固定拒绝码）、清除该句柄的所有游标、递增
   generation、清除适配器缓存；不要让客户端用旧游标继续。
2. 会话关闭、清空、重建、断线、日志轮转都应触发撤销或 generation 更换；具体策略需
   架构师决定。
3. 撤销不能只改 UI 开关而保留后台可执行命令；必须以宿主注册表和授权表为准。
4. 不做自动重试或“撤销后补发”；失败/取消直接结束。

## 13. 隐私、脱敏与错误响应

- 成功响应只有 `lines`、`count`、`truncated`、`nextCursor`
  （`LogPageCommands.cs:331-351`）；不返回句柄、generation、序号、逻辑 ID、路径、
  设备实例 ID、运行时 ID、异常或堆栈。
- 错误响应统一 `Reply.Error`，`data=null`（`DuCom.Control/Commands.cs:15`）；测试
  `ResponsesExposeOnlyWhitelistedFieldsAndNoInternalMetadata` 逐字段检查完整 JSON。
- 非公开段：页内任一段 `IsPublic=false` 时整页 `PERMISSION_DENIED`，不返回部分内容
  （`LogPageCommands.cs:114-118`、`:204-208`；测试
  `NonPublicSegmentRejectsTheWholePageWithoutPartialContent`、`...InNextPage...`）。
  **待架构确认**：当前实现只检查“会进入本页”的段；快照中更早的非公开段若因 limit/
  预算未进入本页，不会阻止本页。若产品要求“快照内任何非公开段都阻止所有读取”，需要
  在适配器层先做全量公开性判定，不能由候选自行扩大语义。
- 非法 UTF-16：`LogPageBudget.IsValidUtf16` 扫描所有段（`LogPageBudget.cs:112-133`），
  快照校验阶段返回 `INVALID_CONTENT`（`LogPageCommands.cs:314-318`），不交给 JSON
  序列化器替换/转义。
- 异常：`LogPageCommands` 不捕获并拼接异常文本；提供者异常由
  `CommandRegistry.DispatchRemoteAsync` 的 `catch (Exception ...)` 统一变成
  `COMMAND_FAILED`（`DuCom.Control/Commands.cs:88-102`）。测试
  `ProviderFailuresReturnCommandFailedWithoutLeakingDetails` 检查路径、用户名、异常类型
  均不出现在 JSON。
- 日志正文可能包含客户数据；`IsPublic` 必须由生产授权/脱敏层给出，不能因为“端口只读”
  就默认公开。候选不实现真实脱敏规则，也不宣称能识别全部业务秘密。生产适配器不应把
  未获内容许可的正文放入快照；`IsPublic` 只是候选的第二道整页拒绝，不是主要脱敏边界。

## 14. 候选复杂度、字节预算与最坏情况

### 14.1 复杂度

设快照段数 `n ≤ 256`，返回页段数 `k ≤ 100`：

- 参数校验 O(1)。
- 授权检查 O(1)（提供者实现可更复杂，候选不计）。
- 快照校验 + 复制 O(n)，同时检查每段字符数和 UTF-16；最坏 262,144 字符扫描。
- tail 选择：从末尾向前最多 `min(n, 100)` 次；每次测量一个 JSON 字符串字面量；可能的
  `count` 对应的空行信封在进入选择循环前预计算一次。时间 O(n + k)，空间 O(k) 行数组 +
  O(n) 段引用副本 + O(k) 信封大小数组。
- next 选择：从游标位置向前最多 100 段；时间 O(k)，空间 O(k)。
- 游标表：O(1) 插入/查找，固定容量 1024，空间 O(1024)。
- 最终 `Reply` 序列化一次（`Page` 的安全检查），空间 ≤32768 字节。

没有后台线程、轮询、磁盘 I/O、网络访问或跨请求缓存。`MeasureEnvelopes` 在进入段选择
循环前预计算最多 100 个“空 lines”的 Reply 信封（每个约 200 字节），段选择循环只做
字符串测量和算术；整页只在最后 `Page` 中序列化一次（外加安全校验一次）。

### 14.2 实际 UTF-8 验证

测试使用 `JsonSerializerOptions.Web`（与 `Reply.Ok`、`LocalPipe` 相同）对完整 `Reply`
求 UTF-8 字节数：

- 精确单段边界：`envelope=206`，段字面量 `32562`，实际 `32768` 字节；
  再加 1 个 ASCII 字节返回 `LINE_TOO_LARGE`。
- 精确两段边界：`envelope=206`，第一段字面量 `32558`，加逗号和第二段后实际 `32768`
  字节，验证了 `count`、逗号和 `truncated=true` 的信封核算。
- 最坏混合中文/控制字符页：100 段候选，最终 13 段，实际 `31666` 字节，`truncated=true`。
- 主要成功页测试均断言 ≤32768 字节（`LogPageTestSupport.AssertWithinBudget` 使用
  字面量 32768，不引用被测预算常量）。
- 注意：`JsonSerializerOptions.Web` 默认 encoder 会把中文/控制字符转义为 `\uXXXX`，
  因此不能拿字符数或 `string.Length` 代替 UTF-8 字节数；候选对每个段使用
  `JsonSerializer.SerializeToUtf8Bytes(text, Web)` 测量（`LogPageBudget.cs:23-24`）。

### 14.3 最坏空间

- 输入快照通过校验的上限：256 段 × 16,384 字符 = 4,194,304 字符；但总字符上限
  262,144 更紧，所以实际通过校验的文本最多 262,144 UTF-16 字符（约 512 KB 原始
  字符数据，不含对象头/字符串开销）。
- 候选复制段引用数组最多 256 项；行数组最多 100 项；游标表最多 1024 项。
- 成功回复 ≤32768 字节；没有把完整日志或磁盘文件读入内存。

## 15. 测试与验证边界

### 15.1 测试覆盖

- 78 个 LogPage 专项测试（`LogPageCommandTests` + `LogPageBoundaryTests`），
  使用真实 `LogPageCommands.Create` 与临时 `CommandRegistry`，不接真实管道。
- 覆盖：空快照、单段、1/100/101 limit、256/257 段、16,384/16,385 字符、262,144/262,145
  总字符、精确 32768 单段/两段、超长单段、预算截断、分页连续性、游标过期/跨句柄/
  代次变化/淘汰、有界游标表、未授权/撤销/拒绝后零读、取消、提供者异常、空页不前移、
  中文/引号/反斜杠/控制字符/非 BMP/非法代理项、JSON 字段白名单、命令发现与权限。
- 测试预期独立编写：例如精确边界测试用测试侧 `Reply.Ok` + `JsonSerializerOptions.Web`
  计算信封和字面量，不用被测预算函数生成预期；字节上限用字面量 32768。

### 15.2 未验证

- 未接真实 GUI、真实串口、真实日志、真实命名管道、真实 WPF Dispatcher、真实租约、
  插件套件、性能门禁或 win-x64 打包。
- 未验证生产授权 UX、真实脱敏、日志轮转/清空适配器、跨进程重启后的游标行为。
- 模拟授权不是安全认证；`LogPageTestSource` 只是测试替身。

## 16. 生产接线建议（禁止直接接线）

1. **独立开关与注册**：新增独立日志读取开关；默认不注入 `ILogPageSource`，不追加
   `LogPageCommands.Create`。不要在 B04 修改 `MainViewModel.Commands.cs`、
   `CompositionRoot`、`App`、CLI 或 `DuCom.Control`。
2. **适配器边界**：在 UI Dispatcher 内从目标会话的 `BudgetedLineStore` 复制有界段；
   只投影串口会话；排除文件分析器、隐藏端口、未确认会话和当前选中项推断。
   `SessionViewModel`/`Workspace.Sessions` 不得带出 UI 线程。
3. **句柄与代次**：句柄由宿主签发，绑定会话 `RuntimeId` + `RuntimeGeneration` + 授权
   scope；不要把 COM 名、路径、`RuntimeId` 直接作为外部句柄。清空、关闭、重建、断线、
   轮转时更换 generation 并使游标失效。
4. **公开性判定**：`IsPublic` 必须来自显式内容授权/脱敏层；默认拒绝。是否需要“快照内
   任一非公开段阻止整页”需架构师确认（见第 13 节）。
5. **预算**：沿用候选的完整 Reply UTF-8 核算；不要在 `LocalPipe` 之外另设一套“字符数”
   上限。生产若提高页大小，必须同时评审 65536 管道上限、2 秒执行预算和慢客户端。
6. **错误码**：`AUTHORIZATION_REVOKED`、`SESSION_CHANGED`、`CURSOR_EXPIRED`、
   `SNAPSHOT_TOO_LARGE`、`LINE_TOO_LARGE`、`INVALID_CONTENT` 需要架构师冻结；
   不要把内部淘汰原因、路径或异常拼进错误。
7. **审计与撤销**：最小审计（时间、命令、结果码、不可逆句柄标识），不记录正文；撤销
   必须注销命令/清空游标/换 generation，不能只改 UI。
8. **D05 另审**：真实日志读取涉及用户同意、脱敏、轮转、磁盘性能、慢客户端和管道认证，
   不能因为 B04 候选测试通过就放行。

## 17. 未解决项、阻塞与建议审查点

| 项 | 状态 | 说明 |
|---|---|---|
| 生产日志数据源 | **待架构决策** | `BudgetedLineStore` 是内部存储，`IWorkspaceSession` 只暴露 `GetDisplaySnapshot`/`GetLatestDisplaySnapshot`；没有“按句柄取有界完整段”的公共 API。需要适配器/新接口评审。 |
| 会话身份与代次 | **待接线实现** | `RuntimeId` 跨关闭/重开不变，`RuntimeGeneration` 才反映传输代次；清空不换 generation 会导致旧游标拼接。 |
| 公开性判定范围 | **待架构确认** | 候选只检查进入本页的段；是否要求快照内任一非公开段阻止整页，需要产品/安全决策。 |
| 错误码冻结 | **待架构确认** | B04-A 明确淘汰/跨目标/过期用 `CURSOR_EXPIRED`；候选新增 `SESSION_CHANGED`、`INVALID_CONTENT`，需审核是否接受。 |
| 游标容量 | **候选策略** | 1024 个游标 FIFO；高频 tail 可淘汰仍有效的旧游标。生产是否需要更大/按句柄配额需评审。 |
| 慢客户端 | **未实测** | 候选不读全文件，但单连接管道仍可能被慢请求占用约 3 秒；需要真实管道/性能测试。 |
| 真实硬件/日志/GUI | **未验证** | 本单禁止；不能宣称实机或 D05 通过。 |
| 模拟授权安全性 | **明确不足** | 句柄/游标是模拟标识，不是生产认证或令牌服务；不能作为安全验收依据。 |

建议首席架构师重点审查：

1. `LogPageCommands.cs:76-147` 的 tail 后缀选择、首段超限和 `truncated` 语义。
2. `LogPageCommands.cs:149-240` 的 next 游标绑定、跨句柄零读、代次/淘汰判断和空页不前移。
3. `LogPageCommands.cs:267-326` 的快照硬限、UTF-16 校验和一次有界复制。
4. `LogPageBudget.cs:30-60` 的完整 Reply UTF-8 核算是否与未来生产序列化选项一致。
5. `LogPageBudget.cs:141-175` 的有界游标表容量/淘汰策略，以及撤销后的失效路径。
6. `LogPageCommands.cs:331-351` 的最终字节安全检查是否应保留（当前超限返回
   `COMMAND_FAILED`，理论上不可达）。
7. 第 16 节的独立开关、句柄签发、公开性判定和清空/轮转 generation 策略。

## 18. 生产注册确认

- 本单未修改 `DuCom/src/DuCom/ViewModels/MainViewModel.Commands.cs`：其生产注册仍只有
  sidebar、bottom-send、显示/设置命令；只有注入 `capture` 时才追加四个串口/会话查询
  （`MainViewModel.Commands.cs:74-86`）。没有日志命令分支。
- 本单未修改 `DuCom/src/DuCom.Cli/Program.cs`、`DuCom/src/DuCom.Control/*`、
  `CompositionRoot`、`App`、`SessionWorkspaceViewModel`、`SerialLeaseCoordinator`、
  插件 SDK 或项目文件。
- `log.tail` / `log.next` 只出现在新增候选、测试和本文件；实际产品 `commands.list`
  与 CLI 帮助仍没有日志读取入口。
- 不打包、不提交、不发布；最终验收由架构师独立复跑。
