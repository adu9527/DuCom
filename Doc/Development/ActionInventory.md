# DuCom GUI 操作盘点（B01-B / 原 D02；B02-C 修订）

- 工单：B01-B 原始盘点 + B02-C 勘误
- 基线：`main` / `437c244`，工作树含 A01/A03 修复、B01 已审核代码与 B02 改动
- 盘点日期：2026-12-14；B02-C 修订日期：2026-12-14
- 方法：只读源码；从 XAML 的 `Command` / `Click` / 快捷键 / 动态菜单向 ViewModel、Code Behind、插件公开贡献追踪；未启动 GUI、未接触设备、未扫描私有 BES
- 目的：为 P5 迁移提供去重后的业务操作底账，不代表已实现、已授权或已验收
- 本轮只修改本文档；原始 351 个入口和 120 个原始分组保留可追溯编号，新增“原始组 → 建议两段 ID”映射与权限拆分统计

## 统计口径

1. “原始入口”指用户可触发的 XAML 命令绑定、Click、动态菜单项族、快捷键注册，以及设置页中可编辑的控件；同一按钮上的 `Command` 与 `Click` 只算一个入口。
2. “去重后操作”按业务动作合并。例如侧栏的三个入口合并为 `view.sidebar`，主题的六个入口合并为 `app.theme`，设置页按页/功能组合并，插件页按插件公开命令族合并。
3. 动态项按“入口族”计数，不按运行时条数计数：编码列表、插件菜单、命令组命令、快捷键行、日志分析器列选择等均只算一个族，除非该页面的多个控件分别承担不同业务动作。
4. 纯展示、装饰、布局、导航展开、滚动、选中和窗口标题栏不作为业务命令；菜单按钮本身只负责打开 ContextMenu，不计入命令，菜单子项计入。
5. “未确认”只用于源码未授权扫描或运行时才能确定的项。BES 私有实现不在本盘点范围，仅记录公开入口。
6. 路径均相对仓库根；首次出现的文件给出完整路径，后续同目录文件用文件名简写。动态插件的清单位于各自插件项目根目录。

## 权限与验收代码

- 权限：`READ_ONLY`、`UI_ONLY`、`CONFIG_WRITE`、`SERIAL_OPERATION`、`FILE_OPERATION`、`PLUGIN_OPERATION`、`EXTERNAL_PROCESS`、`SENSITIVE_OPERATION`
- 验收：`A` 注册表 + 内存代理；`B` 临时文件/目录与故障注入；`C` 假串口/假租约，须 A03 之后；`D` WPF UI 自动化或人工；`E` 插件沙箱/假任务；`F` 仅静态核查
- 布尔列顺序：`串口/GUI/异步/副作用`；`opt` 表示按目标或会话可选；副作用 `R` 读、`W` 写、`X` 外部进程/设备、`UI` 纯界面状态

## 架构师复验补记（2026-12-14）

下方表格保留交接时快照。B02 的十项候选已通过代码与无硬件自动化复验，现累计 12 个业务 ID（6 读写、6 只读），另有 commands.list。125 项未实现，1 项待确认。未验桌面显示效果及设备行为；规划 ID 数并非完整按钮覆盖率。

## 汇总

原始入口与原始组保持不变；独立命令数按权限/状态拆分后计算，不能再用原始组数代替命令数。

| 模块 | 原始入口 | 原始组 | 独立命令 | 已验收 | 本次候选 | 未实现 | 待确认 |
|---|---:|---:|---:|---:|---:|---:|---:|
| A 主壳、菜单、端口与全局视图 | 87 | 38 | 42 | 2 | 7 | 33 | 0 |
| B 会话、发送、搜索与浮动窗 | 33 | 13 | 13 | 0 | 0 | 13 | 0 |
| C 命令组管理 | 12 | 9 | 9 | 0 | 0 | 9 | 0 |
| D 日志分析器 | 26 | 10 | 10 | 0 | 0 | 10 | 0 |
| E 协议解码 | 10 | 6 | 6 | 0 | 0 | 6 | 0 |
| F 变量绘图 | 8 | 4 | 4 | 0 | 0 | 4 | 0 |
| G 应用设置与快捷键 | 82 | 20 | 27 | 0 | 3 | 24 | 0 |
| H 工具中心 | 32 | 9 | 13 | 0 | 0 | 13 | 0 |
| I 插件管理与公开插件工具 | 61 | 11 | 14 | 0 | 0 | 13 | 1 |
| **合计** | **351** | **120** | **138** | **2** | **10** | **125** | **1** |

- 已验收 2：`view.sidebar`、`view.bottom-send`（B01 已审核）
- 本次候选 10：`view.line-numbers`、`view.current-line`、`view.spaces`、`view.tabs`、`settings.word-wrap`、`settings.control-characters`、`settings.font-size`、`settings.pause-wheel`、`settings.pause-focus`、`settings.pause-hint`
- 覆盖：只读覆盖 6（后六项）；读写覆盖 6（前四项 + 已验收两项）；未覆盖 125；待确认 1（BES 公开入口）
- 单向查询不等于完全覆盖：`settings.font-size` 只覆盖读取；`settings.pause-*` 只覆盖读取；`settings.word-wrap`/`settings.control-characters` 只覆盖读取，GUI 仍有写入口。
- 元命令 `commands.list` 不计入 GUI 业务操作，也未计入 138。
- 原始组 120 不等于独立命令 138；拆分关系见下一节。A38 是 I08 日志打包命令的入口别名，不单列命令。插件命令族按公开命令族抽象计数，未把族内每个子命令伪装成已独立验收。
- 统计复核：模块表入口求和 = 351，组行数 = 120，映射表独立命令求和 = 138 = 已验收 2 + 本次候选 10 + 未实现 125 + 待确认 1。B02 只把十项列入候选，不改变上述入口/组/命令总数。

## B02 十项候选复核（已实现，尚未验收）

本表复用 A22/A23/G01 的原始入口，不新增入口或独立命令；十项仍计入“本次候选”，不计入“已验收”。GUI 仍直接绑定原属性，未改造成所有界面都经命令总线；CLI 与 GUI 复用同一个属性 setter 和通知/持久化链。路径沿用统计口径第 6 条：`MainWindow.xaml`、`SessionWorkspace.xaml`、`DesignTokens.xaml`、`SettingsWindow.xaml` 位于 `DuCom/src/DuCom/`，`DisplaySettingCommands.cs` 位于 `DuCom/src/DuCom/ViewModels/`。

| 候选 ID | 原组 | 属性 | 访问/参数 | 返回 | GUI/绑定位置 | 产品映射 | 专项测试 |
|---|---|---|---|---|---|---|---|
| `view.line-numbers` | A22a | `ShowLineNumbers` | ViewState；`get\|on\|off` | `data.visible` | `MainWindow.xaml:122`；`SessionWorkspace.xaml:62` | `DisplaySettingCommands.cs:13-17` | `LineNumbersMapsToShowLineNumbers`；`AllTenCommandsReadBackCurrentValuesAndRemainIndependent` |
| `view.current-line` | A22b | `HighlightCurrentLine` | ViewState；`get\|on\|off` | `data.visible` | `MainWindow.xaml:123`；`DesignTokens.xaml:117` | `DisplaySettingCommands.cs:18-22` | `CurrentLineMapsToHighlightCurrentLine`；`AllTen...` |
| `view.spaces` | A22c | `ShowSpaces` | ViewState；`get\|on\|off` | `data.visible` | `MainWindow.xaml:125`；`SessionWorkspace.xaml:64` | `DisplaySettingCommands.cs:23-27` | `SpacesMapsToShowSpaces`；`AllTen...` |
| `view.tabs` | A22d | `ShowTabs` | ViewState；`get\|on\|off` | `data.visible` | `MainWindow.xaml:126`；`SessionWorkspace.xaml:65` | `DisplaySettingCommands.cs:28-32` | `TabsMapsToShowTabs`；`AllTen...` |
| `settings.word-wrap` | A22e | `WordWrap` | ReadOnly；仅 `get` | `data.value`（bool） | `MainWindow.xaml:121`；`SessionWorkspace.xaml:66` | `DisplaySettingCommands.cs:33` | `WordWrapMapsToWordWrap`；`AllTen...` |
| `settings.control-characters` | A22f | `ShowControlCharacters` | ReadOnly；仅 `get` | `data.value`（bool） | `MainWindow.xaml:124`；`SessionWorkspace.xaml:63` | `DisplaySettingCommands.cs:34` | `ControlCharactersMapsToShowControlCharacters`；`AllTen...` |
| `settings.font-size` | A23a | `LogFontSize` | ReadOnly；仅 `get` | `data.value`（number） | `MainWindow.xaml:129-134`；`SettingsWindow.xaml:593`；`SessionWorkspace.xaml:55` | `DisplaySettingCommands.cs:35` | `FontSizeMapsToLogFontSizeAsDouble`；`AllTen...` |
| `settings.pause-wheel` | G01b | `PauseFollowOnMouseWheel` | ReadOnly；仅 `get` | `data.value`（bool） | `SettingsWindow.xaml:230` | `DisplaySettingCommands.cs:36` | `PauseWheelMapsToPauseFollowOnMouseWheel`；`AllTen...` |
| `settings.pause-focus` | G01c | `PauseFollowOnFocus` | ReadOnly；仅 `get` | `data.value`（bool） | `SettingsWindow.xaml:231` | `DisplaySettingCommands.cs:37` | `PauseFocusMapsToPauseFollowOnFocus`；`AllTen...` |
| `settings.pause-hint` | G01d | `ShowPauseHint` | ReadOnly；仅 `get` | `data.value`（bool） | `SettingsWindow.xaml:233` | `DisplaySettingCommands.cs:38` | `PauseHintMapsToShowPauseHint`；`AllTen...` |

- 副作用：十项都只涉及全局显示属性；四个开关写入原属性，六个只读项不写。所有属性变更走原有 `Persist` 分类，触发原有的设置延迟保存；不进入串口、文件对话框、外部进程或插件路径。`SetGlobalBottomSendVisible` 在全局值未变时直接返回，不写 `PortOverrideStore` 的每端口覆盖。
- 测试证据：`DisplaySettingCommandTests.cs` 的 16 个用例覆盖精确映射、原类型、非法参数零写入、只读拒绝写动词、幂等和通知次数、十项隔离、列表/详情/访问级别/同步元数据，以及 sidebar/bottom-send 兼容性；本轮只把这些结果标为候选，不自行验收。
- “GUI/绑定位置”同时列出编辑入口和关键绑定消费位置；消费位置不计入口，原始入口仍以上方各组“入口”列为准。

## A. 主壳、菜单、端口与全局视图

| 原始组 | 入口 | 分类·操作 | XAML 位置 | 处理方法 | 建议参数 | 串口/GUI/异步/副作用 | 权限 | CLI | 验收 |
|---|---:|---|---|---|---|---|---|---|---|
| A01 | 1 | 文件·打开日志文件 | `DuCom/src/DuCom/MainWindow.xaml:74` | `DuCom/src/DuCom/ViewModels/MainViewModel.LogFiles.cs:46` | `path:string`（当前为对话框，需改为显式路径） | N/Y/N/R | FILE_OPERATION | none | B |
| A02 | 3 | 文件·保存可见日志（文本/Hex/二进制） | `MainWindow.xaml:76-78` | `MainViewModel.LogFiles.cs:60,83,111` | `format:text\|hex\|binary; path:string` | N/Y/Y/W | FILE_OPERATION | none | B |
| A03 | 2 | 文件·导入/导出配置 | `MainWindow.xaml:81-82` | `MainViewModel.ConfigurationSnapshot.cs:24,11` | `action:import\|export; path:string` | N/Y/Y/W | CONFIG_WRITE | none | B |
| A04 | 3 | 文件·打开日志目录 | `MainWindow.xaml:84`; `SessionWorkspace.xaml:231`; `SettingsWindow.xaml:430` | `MainViewModel.LogFiles.cs:17` | `port?:string` | N/Y/N/X | EXTERNAL_PROCESS | none | D |
| A05 | 1 | 文件·打开程序目录 | `MainWindow.xaml:85` | `MainViewModel.Commands.cs:25` | 无 | N/Y/N/X | EXTERNAL_PROCESS | none | D |
| A06 | 1 | 文件·退出应用 | `MainWindow.xaml:86` | `MainViewModel.Commands.cs:29`; `MainWindow.xaml.cs:189-246` | 无 | N/N/N/W | UI_ONLY | none | D |
| A07 | 3 | 窗口·最小化/最大化/关闭 | `Controls/WindowCaptionButtons.xaml:51,58,64` | `Controls/WindowCaptionButtons.xaml.cs` | `windowAction` | N/Y/N/UI | UI_ONLY | none | D |
| A08 | 2 | 端口·刷新 | `MainWindow.xaml:325`; `ShortcutManager.cs:23`（F5） | `MainViewModel.PortDiscovery.cs:26-27` | 无 | N/N/Y/R | READ_ONLY | none | C |
| A09 | 2 | 端口·可见/全部过滤 | `MainWindow.xaml:343-344` | `MainViewModel.PortDiscovery.cs:209-221` | `mode:visible\|all` | N/N/N/W | CONFIG_WRITE | none | A |
| A10 | 2 | 端口·显示串口/虚拟端口 | `MainWindow.xaml:346-353` | `ApplicationSettingsViewModel.cs:183-184` | `serial:bool; virtual:bool` | N/N/N/W | CONFIG_WRITE | none | A |
| A11 | 1 | 端口·恢复全部隐藏端口 | `MainWindow.xaml:355` | `MainViewModel.PortDiscovery.cs:223-230` | 无 | N/N/N/W | CONFIG_WRITE | none | A |
| A12 | 3 | 端口·排序 | `MainWindow.xaml:371-373` | `MainViewModel.PortDiscovery.cs:232-240` | `mode:name-asc\|name-desc\|connected-first` | N/N/N/W | CONFIG_WRITE | none | A |
| A13 | 1 | 端口·隐藏/恢复单个端口 | `MainWindow.xaml:434` | `PortItemViewModel.cs:93-94` | `port:string` | N/N/N/W | CONFIG_WRITE | none | A |
| A14 | 4 | 串口·打开/关闭 | `MainWindow.xaml:581`; `SessionWorkspace.xaml:174,121`; `ShortcutManager.cs:22` | `PortItemViewModel.cs:79-86`; `SessionViewModel.Connection.cs:110` | `port:string` | Y/opt/Y/X | SERIAL_OPERATION | none | C |
| A15 | 3 | 会话·关闭 | `MainWindow.xaml:815`; `SessionWorkspace.xaml:108`; `ShortcutManager.cs:33` | `SessionWorkspaceViewModel.cs:331-338` | `sessionId` | Y/opt/Y/W | SERIAL_OPERATION | none | C |
| A16 | 4 | 分屏·移到主窗/关闭右窗 | `MainWindow.xaml:856-860,897`; `ShortcutManager.cs:32` | `SessionWorkspaceViewModel.cs:362-363,410-411` | `action:move-to-main\|close-right; sessionId?` | N/opt/N/W | UI_ONLY | none | D |
| A17 | 3 | 视图·侧栏显示 | `MainWindow.xaml:116,381`; `ShortcutManager.cs:27` | `MainViewModel.Commands.cs:81-82`; `DuCom.Control/Commands.cs:107-108` | `action:get\|on\|off` | N/N/N/W | CONFIG_WRITE | accepted | A |
| A18 | 1 | 视图·底部发送栏全局显示 | `MainWindow.xaml:101` | `MainViewModel.Commands.cs:84-86`; `BottomSendViewCommand.cs:10-11` | `action:get\|on\|off` | N/N/N/W | CONFIG_WRITE | accepted | A |
| A19 | 3 | 视图·跟随末尾 | `MainWindow.xaml:96`; `SessionWorkspace.xaml:222`; `ShortcutManager.cs:26` | `MainViewModel.Commands.cs:89-91`; `SessionWorkspace.xaml.cs:140` | `port?` | opt/N/N/W | UI_ONLY | none | D |
| A20 | 1 | 视图·浮动发送窗 | `MainWindow.xaml:100` | `MainViewModel.ToolWindows.cs:39` | `port?` | opt/Y/N/X | UI_ONLY | none | D |
| A21 | 2 | 视图·协议解码/变量绘图窗口 | `MainWindow.xaml:106,110` | `MainViewModel.ToolWindows.cs:129,165` | `window:protocol\|plot` | opt/Y/N/X | UI_ONLY | none | D |
| A22 | 6 | 视图·日志显示选项 | `MainWindow.xaml:121-126` | `ApplicationSettingsViewModel.cs:81-86,209-214` | `wordWrap;lineNumbers;highlightCurrentLine;controlChars;spaces;tabs:bool` | N/N/N/W | CONFIG_WRITE | candidate（4 读写 + 2 只读） | A |
| A23 | 6 | 视图·日志字号 | `MainWindow.xaml:129-134` | `MainWindow.xaml.cs:287-295`; `ApplicationSettingsViewModel.cs:87` | `size:12\|13\|14\|16\|18\|20` | N/N/N/W | CONFIG_WRITE | candidate（仅只读） | A |
| A24 | 1 | 串口·编码选择（动态族） | `MainWindow.xaml:136-153` | `SerialParametersEditorViewModel.cs:300` | `encoding:string; port?` | Y/N/Y/W | SERIAL_OPERATION | none | C |
| A25 | 6 | 外观·明/暗主题 | `MainWindow.xaml:156-157,649,654`; `SettingsWindow.xaml:569-570` | `MainViewModel.Appearance.cs:26,34` | `mode:light\|dark` | N/N/N/W | CONFIG_WRITE | none | A |
| A26 | 4 | 外观·中/英文 | `MainWindow.xaml:160-161`; `SettingsWindow.xaml:574-575` | `MainViewModel.Appearance.cs:42,49` | `language:zh-CN\|en-US` | N/N/N/W | CONFIG_WRITE | none | A |
| A27 | 2 | 设置·打开/切换设置窗口 | `MainWindow.xaml:172,660` | `MainViewModel.SettingsWindows.cs:12` | 无 | N/Y/N/X | UI_ONLY | none | D |
| A28 | 1 | 设置·高亮过滤规则窗口 | `MainWindow.xaml:173` | `MainViewModel.HighlightRules.cs:50` | 无 | N/Y/N/X | UI_ONLY | none | D |
| A29 | 2 | 工具·日志过滤窗 | `MainWindow.xaml:174`; `SessionWorkspace.xaml:239` | `MainViewModel.ToolWindows.cs:58` | `port?` | opt/Y/N/X | UI_ONLY | none | D |
| A30 | 1 | 工具·日志分析器 | `MainWindow.xaml:175` | `MainViewModel.ToolWindows.cs:110` | 无 | N/Y/N/X | FILE_OPERATION | none | D |
| A31 | 1 | 工具·命令组窗口 | `MainWindow.xaml:176` | `MainViewModel.ToolWindows.cs:106` | 无 | N/Y/N/X | UI_ONLY | none | D |
| A32 | 1 | 工具·发送历史（工具中心） | `MainWindow.xaml:177` | `MainViewModel.ToolWindows.cs:102` | `page:send-history` | N/Y/N/X | UI_ONLY | none | D |
| A33 | 1 | 插件·动态菜单（族） | `MainWindow.xaml:181-187` | `MainWindow.xaml.cs:48-69`; `MainViewModel.Plugins.cs:88,91` | `pluginId;commandId;values` | N/Y/Y/X | PLUGIN_OPERATION | none | E |
| A34 | 2 | 帮助·用户手册 | `MainWindow.xaml:195`; `ToolCenterWindow.xaml:270` | `MainViewModel.Commands.cs:41` | 无 | N/Y/N/X | EXTERNAL_PROCESS | none | D |
| A35 | 2 | 帮助·反馈窗口 | `MainWindow.xaml:196,671` | `MainViewModel.Commands.cs:65` | 无 | N/Y/N/X | EXTERNAL_PROCESS | none | D |
| A36 | 3 | 更新·检查更新 | `MainWindow.xaml:198,665`; `SettingsWindow.xaml:796` | `MainViewModel.Commands.cs:58`; `UpdateViewModel.cs:71` | 无 | N/Y/Y/X | EXTERNAL_PROCESS | none | D |
| A37 | 1 | 帮助·关于 | `MainWindow.xaml:203` | `MainViewModel.Commands.cs:51` | 无 | N/Y/N/X | UI_ONLY | none | D |
| A38 | 1 | 插件·日志打包入口 | `MainWindow.xaml:209` | `MainViewModel.Plugins.cs:140` | 无 | N/Y/Y/X | PLUGIN_OPERATION | none | E |

## B. 会话、发送、搜索与浮动窗

| 原始组 | 入口 | 分类·操作 | XAML 位置 | 处理方法 | 建议参数 | 串口/GUI/异步/副作用 | 权限 | CLI | 验收 |
|---|---:|---|---|---|---|---|---|---|---|
| B01 | 4 | 显示·清空当前显示 | `SessionWorkspace.xaml:212`; `ShortcutManager.cs:24`; `FloatSendWindow.xaml:66`; `LogFilterWindow.xaml:65` | `SessionViewModel.DisplayProjection.cs:268` | `port?` | opt/N/N/W | UI_ONLY | none | D |
| B02 | 1 | 串口·打开参数窗口 | `SessionWorkspace.xaml:251` | `MainViewModel.SettingsWindows.cs:47` | `port?` | Y/Y/N/X | UI_ONLY | none | D |
| B03 | 1 | 串口·修改当前会话波特率 | `SessionWorkspace.xaml:261-269` | `SessionWorkspace.xaml.cs:183`; `MainViewModel.BaudRates.cs:16` | `port:string; baud:int` | Y/Y/Y/W | SERIAL_OPERATION | none | C |
| B04 | 1 | 命令组·选择当前组 | `SessionWorkspace.xaml:270-302` | `SessionWorkspace.xaml.cs:227-333`; `SessionViewModel.CommandGroups.cs` | `port:string; groupId:string` | N/N/N/W | UI_ONLY | none | D |
| B05 | 2 | 命令组·发送单条脚本命令 | `SessionWorkspace.xaml:325`; `FloatSendWindow.xaml:250` | `SessionViewModel.CommandGroups.cs:88` | `port:string; commandId:string` | Y/N/Y/X | SERIAL_OPERATION | none | C |
| B06 | 2 | 命令组·开始/停止循环 | `SessionWorkspace.xaml:389`; `FloatSendWindow.xaml:135` | `SessionViewModel.CommandGroups.cs:72` | `port:string; action:start\|stop` | Y/N/Y/X | SERIAL_OPERATION | none | C |
| B07 | 2 | 发送·发送当前编辑内容 | `SessionWorkspace.xaml:429`; `FloatSendWindow.xaml:228` | `SessionWorkspaceViewModel.cs:290` | `port:string; text:string` | Y/N/Y/X | SERIAL_OPERATION | none | C |
| B08 | 6 | 日志·搜索 | `SessionWorkspace.xaml:464-509`; `ShortcutManager.cs:28` | `SearchViewModel.cs:130,138,162,165,168,171,185` | `action:open\|close\|next\|prev; query?; matchCase?; wholeLine?` | opt/N/N/R | UI_ONLY | none | D |
| B09 | 2 | 日志·复制/全选 | `SessionWorkspace.xaml:69-70` | WPF `ApplicationCommands` | 无 | N/N/N/R | UI_ONLY | none | D |
| B10 | 4 | 浮动发送窗·显示/置顶/保存 | `FloatSendWindow.xaml:41,61,72,78` | `FloatSendWindow.xaml.cs:259,264,274,292` | `port:string; action` | opt/Y/N/W | UI_ONLY | none | D |
| B11 | 5 | 日志过滤窗·HEX/置顶/过滤/保存 | `LogFilterWindow.xaml:40,60,65,71,77` | `LogFilterWindow.xaml.cs:244,259,264,279,292` | `port:string; action; keyword?` | opt/Y/N/W | UI_ONLY | none | D |
| B12 | 2 | 布局·拖动分隔条 | `MainWindow.xaml:683,928` | `MainWindow.xaml.cs` / WPF GridSplitter | `orientation; ratio` | N/Y/N/W | UI_ONLY | none | D |
| B13 | 1 | 发送·Shift+Enter 插入换行 | `SessionWorkspace.xaml:376` | `SessionWorkspace.xaml.cs:97` | 无 | N/Y/N/UI | UI_ONLY | none | D |

## C. 命令组管理

| 原始组 | 入口 | 分类·操作 | XAML 位置 | 处理方法 | 建议参数 | 串口/GUI/异步/副作用 | 权限 | CLI | 验收 |
|---|---:|---|---|---|---|---|---|---|---|
| C01 | 1 | 命令组·新建组 | `CommandGroupsWindow.xaml:141` | `CommandGroupsViewModel.Editing.cs:55` | `name:string` | N/Y/N/W | CONFIG_WRITE | none | A |
| C02 | 2 | 命令组·重命名 | `CommandGroupsWindow.xaml:90,146,82` | `CommandGroupsViewModel.Editing.cs:81` | `groupId; name` | N/Y/N/W | CONFIG_WRITE | none | A |
| C03 | 2 | 命令组·删除 | `CommandGroupsWindow.xaml:91,153` | `CommandGroupsViewModel.Editing.cs:141` | `groupId` | N/Y/N/W | CONFIG_WRITE | none | A |
| C04 | 2 | 命令组·导出 | `CommandGroupsWindow.xaml:93,160` | `CommandGroupsViewModel.Persistence.cs:10` | `groupId; path` | N/Y/Y/W | FILE_OPERATION | none | B |
| C05 | 1 | 命令组·导入 | `CommandGroupsWindow.xaml:209` | `CommandGroupsViewModel.Persistence.cs:31` | `path` | N/Y/Y/W | FILE_OPERATION | none | B |
| C06 | 1 | 命令组·新增脚本命令 | `CommandGroupsWindow.xaml:347-348` | `CommandGroupsViewModel.Editing.cs:171` | `groupId; name; payload` | N/Y/N/W | CONFIG_WRITE | none | A |
| C07 | 1 | 命令组·删除脚本命令 | `CommandGroupsWindow.xaml:309` | `CommandGroupsViewModel.Editing.cs:191` | `rowId` | N/Y/N/W | CONFIG_WRITE | none | A |
| C08 | 1 | 命令组·启动选中组 | `CommandGroupsWindow.xaml:453` | `CommandGroupsViewModel.Execution.cs:8` | `groupId` | Y/N/Y/X | SERIAL_OPERATION | none | C |
| C09 | 1 | 命令组·停止选中组 | `CommandGroupsWindow.xaml:459` | `CommandGroupsViewModel.Execution.cs:31` | `groupId` | Y/N/Y/X | SERIAL_OPERATION | none | C |

## D. 日志分析器

| 原始组 | 入口 | 分类·操作 | XAML 位置 | 处理方法 | 建议参数 | 串口/GUI/异步/副作用 | 权限 | CLI | 验收 |
|---|---:|---|---|---|---|---|---|---|---|
| D01 | 1 | 分析器·打开日志文件 | `LogAnalyzerWindow.xaml:43` | `LogAnalyzerWindow.xaml.cs:97` | `paths:string[]` | N/Y/Y/R | FILE_OPERATION | none | B |
| D02 | 2 | 分析器·静态/实时模式 | `LogAnalyzerWindow.xaml:38-41` | `LogAnalyzerWindow.xaml.cs:176-227` | `mode:static\|realtime` | opt/N/Y/R | READ_ONLY | none | D |
| D03 | 1 | 分析器·清空 | `LogAnalyzerWindow.xaml:44` | `LogAnalyzerWindow.xaml.cs:349` | 无 | N/N/N/W | UI_ONLY | none | D |
| D04 | 1 | 分析器·跟随最新 | `LogAnalyzerWindow.xaml:45` | `LogAnalyzerWindow.xaml.cs:727` | `enabled:bool` | N/N/N/W | UI_ONLY | none | D |
| D05 | 3 | 分析器·规则导入/编辑/重置 | `LogAnalyzerWindow.xaml:59-62` | `LogAnalyzerWindow.xaml.cs:700,707,716` | `action:import\|edit\|reset; path?` | N/Y/Y/W | FILE_OPERATION | none | B |
| D06 | 1 | 分析器·导出分析结果 | `LogAnalyzerWindow.xaml:66` | `LogAnalyzerWindow.xaml.cs:607` | `path; format` | N/Y/Y/W | FILE_OPERATION | none | B |
| D07 | 4 | 分析器·源选择/显示/关闭/取消加载 | `LogAnalyzerWindow.xaml:97-99,164,232` | `LogAnalyzerWindow.xaml.cs:364,474,479,657` | `sourceId?; action` | opt/Y/Y/RW | FILE_OPERATION | none | B |
| D08 | 2 | 分析器·搜索过滤/导航模式 | `LogAnalyzerWindow.xaml:49,86` | `LogAnalyzerWindow.xaml.cs:389,391` | `query; mode:keywords\|time` | N/N/N/R | READ_ONLY | none | D |
| D09 | 8 | 分析器·结果列显示 | `LogAnalyzerWindow.xaml:169-176` | `LogAnalyzerWindow.xaml.cs:812-844` | `source,time,message,role,level,module,keywords,comment:bool` | N/N/N/UI | UI_ONLY | none | D |
| D10 | 3 | 分析器·查看记录详情/复制/关闭 | `LogAnalyzerWindow.xaml:183`; `LogMessageDetailsWindow.xaml:13-14` | `LogAnalyzerWindow.xaml.cs:419`; `LogMessageDetailsWindow.xaml.cs` | `recordId?` | N/Y/N/R | UI_ONLY | none | D |

## E. 协议解码

| 原始组 | 入口 | 分类·操作 | XAML 位置 | 处理方法 | 建议参数 | 串口/GUI/异步/副作用 | 权限 | CLI | 验收 |
|---|---:|---|---|---|---|---|---|---|---|
| E01 | 1 | 解码·选择端口与配置 | `ProtocolDecoderWindow.xaml:15-16` | `ProtocolDecoderWindow.xaml.cs:42-50` | `port; profileId` | Y/Y/N/R | SERIAL_OPERATION | none | C |
| E02 | 3 | 解码·开始/暂停/停止 | `ProtocolDecoderWindow.xaml:17-19` | `ProtocolDecoderWindow.xaml.cs:52-60` | `action:start\|pause\|stop` | Y/Y/N/X | SERIAL_OPERATION | none | C |
| E03 | 1 | 解码·清空 | `ProtocolDecoderWindow.xaml:20` | `ProtocolDecoderWindow.xaml.cs:61` | 无 | N/N/N/W | UI_ONLY | none | D |
| E04 | 1 | 解码·导出帧 | `ProtocolDecoderWindow.xaml:21` | `ProtocolDecoderWindow.xaml.cs:106` | `path; format:csv\|json\|hex` | N/Y/Y/W | FILE_OPERATION | none | B |
| E05 | 3 | 解码·重载/打开/重置配置 | `ProtocolDecoderWindow.xaml:22-24` | `ProtocolDecoderWindow.xaml.cs:62-64` | `action:reload\|open\|reset` | N/Y/N/W | FILE_OPERATION | none | B |
| E06 | 1 | 解码·查看帧/字段 | `ProtocolDecoderWindow.xaml:30,46` | `ProtocolDecoderWindow.xaml.cs:81-104` | `frameIndex?` | N/Y/N/R | UI_ONLY | none | D |

## F. 变量绘图

| 原始组 | 入口 | 分类·操作 | XAML 位置 | 处理方法 | 建议参数 | 串口/GUI/异步/副作用 | 权限 | CLI | 验收 |
|---|---:|---|---|---|---|---|---|---|---|
| F01 | 2 | 绘图·暂停/清空 | `VariablePlotWindow.xaml:15-16` | `VariablePlotWindow.xaml.cs:98-103` | `action:pause\|clear` | opt/N/N/W | UI_ONLY | none | D |
| F02 | 1 | 绘图·导出 CSV | `VariablePlotWindow.xaml:17` | `VariablePlotWindow.xaml.cs:106-112` | `path` | N/Y/Y/W | FILE_OPERATION | none | B |
| F03 | 2 | 绘图·重置视图/显示窗口 | `VariablePlotWindow.xaml:20-23,32-34` | `VariablePlotWindow.xaml.cs:104,133-138` | `seconds; seriesVisible` | N/N/N/UI | UI_ONLY | none | D |
| F04 | 3 | 绘图·重载/打开/重置配置 | `VariablePlotWindow.xaml:24-26` | `VariablePlotWindow.xaml.cs:113-126` | `action:reload\|open\|reset` | N/Y/N/W | FILE_OPERATION | none | B |

## G. 应用设置与快捷键

| 原始组 | 入口 | 分类·操作 | XAML 位置 | 处理方法 | 建议参数 | 串口/GUI/异步/副作用 | 权限 | CLI | 验收 |
|---|---:|---|---|---|---|---|---|---|---|
| G01 | 11 | 设置·常规页 | `SettingsWindow.xaml:192-233` | `ApplicationSettingsViewModel.cs` 对应属性 | `closeToTaskbar;preventSleep;showPortDetails;autoBackup;backupDays;privateMemory;threshold;pauseWheel;pauseFocus;freezeAfterSend;pauseHint` | N/Y/N/W | CONFIG_WRITE | candidate（3 只读；其余未实现） | A |
| G02 | 1 | 设置·恢复全部默认 | `SettingsWindow.xaml:240` | `MainViewModel.Defaults.cs:14` | 无 | N/Y/N/W | CONFIG_WRITE | none | A |
| G03 | 19 | 设置·传输页 | `SettingsWindow.xaml:260-346` | `SerialParametersEditorViewModel.cs`; `MainViewModel.Persistence.cs` | `baud;data;stop;parity;handshake;encoding;dtr;rts;discardNull;autoReconnect;sendMode;newline;bottomSend;receiveMode;timestamp;autoLog;replyOnNewline;follow;filter` | Y/Y/N/W | SERIAL_OPERATION | none | A/C |
| G04 | 1 | 设置·添加自定义波特率 | `SettingsWindow.xaml:376` | `MainViewModel.BaudRates.cs:27` | `baud:int` | N/Y/N/W | CONFIG_WRITE | none | A |
| G05 | 1 | 设置·删除自定义波特率（动态族） | `SettingsWindow.xaml:359` | `MainViewModel.BaudRates.cs:41` | `baud:int` | N/Y/N/W | CONFIG_WRITE | none | A |
| G06 | 1 | 设置·恢复传输默认 | `SettingsWindow.xaml:382` | `MainViewModel.Defaults.cs:54` | 无 | N/Y/N/W | CONFIG_WRITE | none | A |
| G07 | 11 | 设置·接收/日志页 | `SettingsWindow.xaml:397-466` | `ApplicationSettingsViewModel.cs`; `MainViewModel.Persistence.cs` | `mode;timestamp;format;logging;rotation;logDir;rotationSize;budget;fileName;prefixEnabled;prefix` | opt/Y/N/W | CONFIG_WRITE | none | A |
| G08 | 1 | 设置·恢复接收/日志默认 | `SettingsWindow.xaml:471` | `MainViewModel.Defaults.cs:83` | 无 | N/Y/N/W | CONFIG_WRITE | none | A |
| G09 | 5 | 设置·插件页管理 | `SettingsWindow.xaml:492-500` | `PluginManagerViewModel.Installation.cs:12,193`; `Lifecycle.cs:170,230,34` | `action:install\|enable-all\|disable-all\|refresh\|restore` | N/Y/Y/W | PLUGIN_OPERATION | none | E |
| G10 | 6 | 设置·发送页 | `SettingsWindow.xaml:522-548` | `ApplicationSettingsViewModel.cs`; `SerialParametersEditorViewModel.cs` | `mode;newline;loadPath;interpretEscapes;timed;interval` | opt/Y/Y/W | CONFIG_WRITE | none | B |
| G11 | 1 | 设置·恢复发送默认 | `SettingsWindow.xaml:555` | `MainViewModel.Defaults.cs:98` | 无 | N/Y/N/W | CONFIG_WRITE | none | A |
| G12 | 4 | 设置·外观页（除主题/语言外） | `SettingsWindow.xaml:578-597` | `ApplicationSettingsViewModel.cs`; `MainViewModel.Defaults.cs:116` | `searchOpacity;fontFamily;coverAnimation` | N/Y/N/W | CONFIG_WRITE | none | A |
| G13 | 1 | 设置·恢复外观默认 | `SettingsWindow.xaml:600` | `MainViewModel.Defaults.cs:107` | 无 | N/Y/N/W | CONFIG_WRITE | none | A |
| G14 | 7 | 设置·快捷键页 | `SettingsWindow.xaml:662-719` | `ShortcutsSettingsViewModel.cs:99-199` | `action:toggle\|edit\|reset\|reset-all\|save\|clear\|cancel; actionId?; gesture?` | N/Y/N/W | CONFIG_WRITE | none | A |
| G15 | 4 | 设置·工具快捷入口 | `SettingsWindow.xaml:737-740` | `MainViewModel.ToolWindows.cs:102` | `page:virtual-port\|telnet\|ascii\|monitor` | N/Y/N/X | UI_ONLY | none | D |
| G16 | 1 | 设置·打开诊断目录 | `SettingsWindow.xaml:742` | `MainViewModel.Commands.cs:38` | 无 | N/Y/N/X | EXTERNAL_PROCESS | none | D |
| G17 | 4 | 设置·更新操作 | `SettingsWindow.xaml:796-808`; `UpdateWindow.xaml:115,126,131` | `UpdateViewModel.cs:71-122` | `action:check\|download\|skip\|rollback\|release` | N/Y/Y/X | EXTERNAL_PROCESS | none | D |
| G18 | 1 | 设置·自动检查更新 | `SettingsWindow.xaml:816-818` | `ApplicationSettingsViewModel.cs` | `enabled:bool` | N/N/N/W | CONFIG_WRITE | none | A |
| G19 | 1 | 设置·打开备份目录 | `SettingsWindow.xaml:214` | `MainViewModel.SettingsWindows.cs:157` | 无 | N/Y/N/X | EXTERNAL_PROCESS | none | D |
| G20 | 1 | 设置·选择日志目录 | `SettingsWindow.xaml:429` | `MainViewModel.LogFiles.cs:32` | `path` | N/Y/N/W | FILE_OPERATION | none | B |

## H. 工具中心

| 原始组 | 入口 | 分类·操作 | XAML 位置 | 处理方法 | 建议参数 | 串口/GUI/异步/副作用 | 权限 | CLI | 验收 |
|---|---:|---|---|---|---|---|---|---|---|
| H01 | 3 | 监控·标题栏显示与刷新间隔 | `ToolCenterWindow.xaml:60-99` | `ApplicationSettingsViewModel.cs` | `show;processSeconds;systemSeconds` | N/Y/N/W | CONFIG_WRITE | none | A |
| H02 | 4 | 监控·规则增删存与导出 | `ToolCenterWindow.xaml:115-146` | `ToolCenterViewModel.Diagnostics.cs:63-99` | `action:add\|save\|delete\|export; rule?; path?` | opt/Y/Y/W | FILE_OPERATION | none | B |
| H03 | 4 | com0com·网站/目录/选择/使用 setupc | `ToolCenterWindow.xaml:183-186` | `ToolCenterViewModel.Com0Com.cs:111-172` | `action; path?` | N/Y/N/X | EXTERNAL_PROCESS | none | D |
| H04 | 1 | com0com·刷新虚拟端口 | `ToolCenterWindow.xaml:187` | `ToolCenterViewModel.Com0Com.cs:89` | 无 | N/N/N/R | READ_ONLY | none | C |
| H05 | 4 | com0com·配对安装/刷新/应用/删除 | `ToolCenterWindow.xaml:210-247` | `ToolCenterViewModel.Com0Com.cs:181-285` | `action; pair; options` | N/Y/Y/X | EXTERNAL_PROCESS | none | D |
| H06 | 6 | Telnet·端口/远程/认证/用户/密码/启停 | `ToolCenterWindow.xaml:277-302` | `ToolCenterViewModel.Telnet.cs:46`; `ToolCenterWindow.xaml.cs:46` | `port;allowRemote;auth;user;credentialRef?;action:start\|stop`（不传明文密码） | N/Y/Y/X | SENSITIVE_OPERATION | none | D |
| H07 | 3 | Telnet 桥·端口/刷新/启停 | `ToolCenterWindow.xaml:322-326` | `ToolCenterViewModel.Telnet.cs:111,131` | `port;action:start\|stop` | Y/Y/Y/X | SERIAL_OPERATION | none | C |
| H08 | 3 | 看门狗·规则增删存 | `ToolCenterWindow.xaml:340-380` | `ToolCenterViewModel.Diagnostics.cs:152-165` | `action:add\|save\|delete; rule?` | opt/Y/Y/W | CONFIG_WRITE | none | B |
| H09 | 4 | 发送历史·搜索/使用/删除/清空 | `ToolCenterWindow.xaml:396-418` | `ToolCenterViewModel.SendHistory.cs:30-51`; `ToolCenterWindow.xaml.cs:28-36` | `query?; entry?; action` | N/Y/N/W | UI_ONLY | none | D |

## I. 插件管理与公开插件工具

| 原始组 | 入口 | 分类·操作 | XAML/清单位置 | 处理方法 | 建议参数 | 串口/GUI/异步/副作用 | 权限 | CLI | 验收 |
|---|---:|---|---|---|---|---|---|---|---|
| I01 | 4 | 插件管理·卸载/启用/禁用/重启 | `PluginManagerControl.xaml:70-73` | `PluginManagerViewModel.Installation.cs:145`; `Lifecycle.cs:148-230`; `Restart.cs:12` | `pluginId;action` | N/Y/Y/W | PLUGIN_OPERATION | none | E |
| I02 | 3 | 插件管理·打开目录/页面/接入文档 | `PluginManagerControl.xaml:51,76,107` | `PluginManagerViewModel.Lifecycle.cs:60,278,310` | `pluginId` | N/Y/Y/X | PLUGIN_OPERATION | none | E |
| I03 | 1 | 插件管理·应用并重启 | `PluginManagerControl.xaml:115` | `PluginManagerViewModel.Restart.cs:82` | 无 | N/Y/Y/W | PLUGIN_OPERATION | none | E |
| I04 | 6 | 秒表·页面与公开命令 | `DuCom.Plugins.Timer/Plugin.cs:61-76,95-123,420-424`; `plugin.manifest.json` | 命令 `toggle-run\|lap\|reset\|export-csv\|export-xlsx` | `action` | N/Y/Y/W | PLUGIN_OPERATION | none | E |
| I05 | 3 | 固件校验·页面/打开文件/复制 | `DuCom.Plugins.Checksum/Plugin.cs:17-29`; `ChecksumWindow.xaml:119,125` | `ChecksumWindow.xaml.cs:54,62`; 命令 `open\|select` | `path?` | N/Y/Y/R | PLUGIN_OPERATION | none | E |
| I06 | 7 | CRC·页面/计算/文件/示例/清空/复制 | `DuCom.Plugins.Crc/Plugin.cs:14-67`; `CrcWindow.xaml:41-50` | `CrcWindow.xaml.cs:119-124`; 命令 `open\|calculate\|file` | `data;model;refin;refout` | N/Y/Y/R | PLUGIN_OPERATION | none | E |
| I07 | 15 | 耳机产测·项目/连接/运行/记录 | `DuCom.Plugins.Production/Plugin.cs:46-151`; `ProductionWindow.xaml:7-20` | `ProductionWindow.xaml.cs:137-289` | `project;side;mode;records` | Y/Y/Y/X | SENSITIVE_OPERATION | none | E/C |
| I08 | 6 | 日志打包·页面/表单/打包/取消 | `DuCom.Plugins.LogPackage/Plugin.cs:58-134`; `Plugin.Form.cs:75-91` | `MainViewModel.Plugins.cs:140`; 命令 `open\|save-form\|pack\|cancel\|browse-output\|refresh-sessions` | `selection;metadata;outputPath` | opt/Y/Y/W | PLUGIN_OPERATION | none | E |
| I09 | 10 | 语音合成·页面/生成/试听/导入/历史 | `DuCom.Plugins.Audio/Plugin.cs:33-125`; `AudioWindow.xaml:144-226` | `AudioWindow.cs:189-195`; 命令 `open\|voices\|preview\|generate\|import\|reset` | `text;voice;rate;pitch;volume;path?` | N/Y/Y/X | PLUGIN_OPERATION | none | E |
| I10 | 5 | 背景图·页面/选图/选目录/下一张/恢复 | `DuCom.Plugins.BackgroundImage/Plugin.cs:50-78`; `Plugin.Form.cs:8-34,102-109` | 命令 `open\|pick-image\|pick-folder\|next\|reset-defaults` | `enabled;playback;opacity;interval;path?` | N/Y/Y/W | PLUGIN_OPERATION | none | E |
| I11 | 1 | BES 烧录·公开菜单入口 | `MainWindow.xaml:181-187`；`Doc/Development/Plan.md:12`（仅公开说明） | 动态 `PluginMenuEntry`，私有实现未扫描 | 待确认 | Y/Y/待确认/X | SENSITIVE_OPERATION | none | F |

## 原始组 → 建议两段式命令 ID

组号对应上表；同一组列出多个 ID 表示按权限、读写方向或状态拆分。拆分行的“独立命令数”只统计命令数，不重复累计入口。所有建议 ID 均为 `group.action` 两段式，不使用三段式或 `get/set` 后缀作为 ID。

缺口代码：`G1` 文件/路径与失败契约；`G2` 仅 GUI；`G3` 串口/A03/租约；`G4` 插件权限/结果语义；`G5` 外部进程/授权；`G6` 配置写/幂等/持久化；`G7` 只读候选、写未覆盖；`G8` 读写候选、待 B02 复验；`G9` 已验收；`G10` 待确认；`G11` 敏感操作仅规划；`G12` UI/异步契约。

| 原始组 | 建议两段 ID（独立命令） | 独立命令数 | 状态/覆盖 | 缺口 |
|---|---|---:|---|---|
| A01 | `log.open` | 1 | 未实现 | G1 |
| A02 | `log.save` | 1 | 未实现 | G1 |
| A03 | `config.transfer` | 1 | 未实现 | G1 |
| A04 | `log.folder` | 1 | 未实现 | G5 |
| A05 | `app.folder` | 1 | 未实现 | G5 |
| A06 | `app.exit` | 1 | 未实现 | G2 |
| A07 | `window.caption` | 1 | 未实现 | G2 |
| A08 | `serial.refresh` | 1 | 未实现 | G3 |
| A09 | `serial.filter` | 1 | 未实现 | G6 |
| A10 | `serial.visibility` | 1 | 未实现 | G6 |
| A11 | `serial.restore` | 1 | 未实现 | G6 |
| A12 | `serial.sort` | 1 | 未实现 | G6 |
| A13 | `serial.hide` | 1 | 未实现 | G6 |
| A14 | `serial.connection` | 1 | 未实现 | G3 |
| A15 | `serial.close` | 1 | 未实现 | G3 |
| A16 | `layout.split` | 1 | 未实现 | G2 |
| A17 | `view.sidebar` | 1 | 已验收 | G9 |
| A18 | `view.bottom-send` | 1 | 已验收 | G9 |
| A19 | `view.follow` | 1 | 未实现 | G6 |
| A20 | `view.float` | 1 | 未实现 | G2 |
| A21 | `view.analysis` | 1 | 未实现 | G2 |
| A22 | `view.line-numbers`; `view.current-line`; `view.spaces`; `view.tabs`; `settings.word-wrap`; `settings.control-characters` | 6 | 候选（4 读写 + 2 只读） | G7/G8 |
| A23 | `settings.font-size` | 1 | 候选（仅只读） | G7 |
| A24 | `serial.encoding` | 1 | 未实现 | G3 |
| A25 | `app.theme` | 1 | 未实现 | G6 |
| A26 | `app.language` | 1 | 未实现 | G6 |
| A27 | `settings.open` | 1 | 未实现 | G2 |
| A28 | `highlight.open` | 1 | 未实现 | G2 |
| A29 | `log.filter` | 1 | 未实现 | G2 |
| A30 | `log.analyzer` | 1 | 未实现 | G1 |
| A31 | `commandgroup.open` | 1 | 未实现 | G2 |
| A32 | `history.open` | 1 | 未实现 | G2 |
| A33 | `plugin.menu` | 1 | 未实现 | G4 |
| A34 | `app.manual` | 1 | 未实现 | G5 |
| A35 | `app.feedback` | 1 | 未实现 | G5 |
| A36 | `app.update` | 1 | 未实现 | G5 |
| A37 | `app.about` | 1 | 未实现 | G2 |
| A38 | 见 I08 `plugin.logpackage`（入口别名，不单列命令） | 0 | 入口别名 | G4 |
| B01 | `display.clear` | 1 | 未实现 | G2 |
| B02 | `serial.parameters` | 1 | 未实现 | G3 |
| B03 | `serial.baud` | 1 | 未实现 | G3 |
| B04 | `commandgroup.select` | 1 | 未实现 | G2 |
| B05 | `commandgroup.send` | 1 | 未实现 | G3 |
| B06 | `commandgroup.run` | 1 | 未实现 | G3 |
| B07 | `serial.send` | 1 | 未实现 | G3 |
| B08 | `log.search` | 1 | 未实现 | G2 |
| B09 | `log.selection` | 1 | 未实现 | G2 |
| B10 | `float.control` | 1 | 未实现 | G2 |
| B11 | `logfilter.control` | 1 | 未实现 | G2 |
| B12 | `layout.resize` | 1 | 未实现 | G2 |
| B13 | `send.newline` | 1 | 未实现 | G2 |
| C01 | `commandgroup.add` | 1 | 未实现 | G6 |
| C02 | `commandgroup.rename` | 1 | 未实现 | G6 |
| C03 | `commandgroup.delete` | 1 | 未实现 | G6 |
| C04 | `commandgroup.export` | 1 | 未实现 | G1 |
| C05 | `commandgroup.import` | 1 | 未实现 | G1 |
| C06 | `commandgroup.addscript` | 1 | 未实现 | G6 |
| C07 | `commandgroup.scriptdelete` | 1 | 未实现 | G6 |
| C08 | `commandgroup.start` | 1 | 未实现 | G3 |
| C09 | `commandgroup.stop` | 1 | 未实现 | G3 |
| D01 | `analysis.open` | 1 | 未实现 | G1 |
| D02 | `analysis.mode` | 1 | 未实现 | G12 |
| D03 | `analysis.clear` | 1 | 未实现 | G2 |
| D04 | `analysis.follow` | 1 | 未实现 | G2 |
| D05 | `analysis.rules` | 1 | 未实现 | G1 |
| D06 | `analysis.export` | 1 | 未实现 | G1 |
| D07 | `analysis.source` | 1 | 未实现 | G1 |
| D08 | `analysis.filter` | 1 | 未实现 | G2 |
| D09 | `analysis.columns` | 1 | 未实现 | G2 |
| D10 | `analysis.details` | 1 | 未实现 | G2 |
| E01 | `decoder.source` | 1 | 未实现 | G3 |
| E02 | `decoder.run` | 1 | 未实现 | G3 |
| E03 | `decoder.clear` | 1 | 未实现 | G2 |
| E04 | `decoder.export` | 1 | 未实现 | G1 |
| E05 | `decoder.config` | 1 | 未实现 | G1 |
| E06 | `decoder.inspect` | 1 | 未实现 | G2 |
| F01 | `plot.run` | 1 | 未实现 | G2 |
| F02 | `plot.export` | 1 | 未实现 | G1 |
| F03 | `plot.view` | 1 | 未实现 | G2 |
| F04 | `plot.config` | 1 | 未实现 | G1 |
| G01 | `settings.general`; `settings.pause-wheel`; `settings.pause-focus`; `settings.pause-hint` | 4 | 部分候选（3 只读 + 1 未实现） | G6/G7 |
| G02 | `settings.reset` | 1 | 未实现 | G6 |
| G03 | `settings.transport` | 1 | 未实现 | G6 |
| G04 | `settings.baud-add` | 1 | 未实现 | G6 |
| G05 | `settings.baud-remove` | 1 | 未实现 | G6 |
| G06 | `settings.transport-reset` | 1 | 未实现 | G6 |
| G07 | `settings.receive` | 1 | 未实现 | G6 |
| G08 | `settings.receive-reset` | 1 | 未实现 | G6 |
| G09 | `plugin.install`; `plugin.enable-all`; `plugin.disable-all`; `plugin.refresh`; `plugin.restore` | 5 | 未实现 | G4 |
| G10 | `settings.send` | 1 | 未实现 | G6 |
| G11 | `settings.send-reset` | 1 | 未实现 | G6 |
| G12 | `settings.appearance` | 1 | 未实现 | G6 |
| G13 | `settings.appearance-reset` | 1 | 未实现 | G6 |
| G14 | `settings.shortcuts` | 1 | 未实现 | G6 |
| G15 | `tools.open` | 1 | 未实现 | G2 |
| G16 | `diagnostics.open` | 1 | 未实现 | G5 |
| G17 | `update.run` | 1 | 未实现 | G5 |
| G18 | `settings.update-auto` | 1 | 未实现 | G6 |
| G19 | `backup.open` | 1 | 未实现 | G5 |
| G20 | `logdir.select` | 1 | 未实现 | G1 |
| H01 | `monitor.settings` | 1 | 未实现 | G6 |
| H02 | `monitor.rules` | 1 | 未实现 | G1 |
| H03 | `com0com.path` | 1 | 未实现 | G5 |
| H04 | `com0com.refresh` | 1 | 未实现 | G3 |
| H05 | `com0com.pairs` | 1 | 未实现 | G5 |
| H06 | `telnet.settings`; `telnet.toggle` | 2 | 未实现；敏感 | G11 |
| H07 | `telnet.bridge` | 1 | 未实现 | G3 |
| H08 | `watchdog.rules` | 1 | 未实现 | G6 |
| H09 | `history.search`; `history.use`; `history.delete`; `history.clear` | 4 | 未实现 | G2 |
| I01 | `plugin.uninstall`; `plugin.enable`; `plugin.disable`; `plugin.restart` | 4 | 未实现 | G4 |
| I02 | `plugin.open` | 1 | 未实现 | G4 |
| I03 | `plugin.apply` | 1 | 未实现 | G4 |
| I04 | `plugin.timer` | 1 | 未实现 | G4 |
| I05 | `plugin.checksum` | 1 | 未实现 | G4 |
| I06 | `plugin.crc` | 1 | 未实现 | G4 |
| I07 | `plugin.production` | 1 | 未实现 | G4/G11 |
| I08 | `plugin.logpackage` | 1 | 未实现 | G4 |
| I09 | `plugin.audio` | 1 | 未实现 | G4 |
| I10 | `plugin.background` | 1 | 未实现 | G4 |
| I11 | `plugin.bes` | 1 | 待确认 | G10 |

独立命令数复核：A 42、B 13、C 9、D 10、E 6、F 4、G 27、H 13、I 14，合计 138。拆分来源：A22 +5、G01 +3、G09 +4、H06 +1、H09 +3、I01 +3；A38 与 I08 共用日志打包入口，净减 1；其余每组 1（120 + 19 − 1 = 138）。入口仍只按原始组统计，不因拆分或入口别名重复累计。

### 权限拆分子编号（子编号仅用于追踪，不是命令 ID）

| 子编号 | 原始组 | 建议两段 ID | 权限/覆盖 | 缺口 |
|---|---|---|---|---|
| A22a | A22 | `view.line-numbers` | ViewState；候选 | G8 |
| A22b | A22 | `view.current-line` | ViewState；候选 | G8 |
| A22c | A22 | `view.spaces` | ViewState；候选 | G8 |
| A22d | A22 | `view.tabs` | ViewState；候选 | G8 |
| A22e | A22 | `settings.word-wrap` | ReadOnly；候选 | G7 |
| A22f | A22 | `settings.control-characters` | ReadOnly；候选 | G7 |
| A23a | A23 | `settings.font-size` | ReadOnly；候选 | G7 |
| G01a | G01 | `settings.general` | LocalOnly/配置写；未实现 | G6 |
| G01b | G01 | `settings.pause-wheel` | ReadOnly；候选 | G7 |
| G01c | G01 | `settings.pause-focus` | ReadOnly；候选 | G7 |
| G01d | G01 | `settings.pause-hint` | ReadOnly；候选 | G7 |
| G09a | G09 | `plugin.install` | LocalOnly/插件；未实现 | G4 |
| G09b | G09 | `plugin.enable-all` | LocalOnly/插件；未实现 | G4 |
| G09c | G09 | `plugin.disable-all` | LocalOnly/插件；未实现 | G4 |
| G09d | G09 | `plugin.refresh` | LocalOnly/插件；未实现 | G4 |
| G09e | G09 | `plugin.restore` | LocalOnly/插件；未实现 | G4 |
| H06a | H06 | `telnet.settings` | LocalOnly/敏感；未实现 | G11 |
| H06b | H06 | `telnet.toggle` | LocalOnly/敏感；未实现 | G11 |
| H09a | H09 | `history.search` | UI_ONLY/只读；未实现 | G2 |
| H09b | H09 | `history.use` | UI_ONLY/写；未实现 | G2 |
| H09c | H09 | `history.delete` | UI_ONLY/写；未实现 | G2 |
| H09d | H09 | `history.clear` | UI_ONLY/写；未实现 | G2 |
| I01a | I01 | `plugin.uninstall` | LocalOnly/插件；未实现 | G4 |
| I01b | I01 | `plugin.enable` | LocalOnly/插件；未实现 | G4 |
| I01c | I01 | `plugin.disable` | LocalOnly/插件；未实现 | G4 |
| I01d | I01 | `plugin.restart` | LocalOnly/插件；未实现 | G4 |

拆分后独立命令为 138（A38 入口别名不另计）；上表 26 个子项均来自 120 个原始组，没有新增入口计数。A22 的 6 个、G01 的 4 个、G09 的 5 个、H06 的 2 个、H09 的 4 个、I01 的 4 个，均与映射表的“独立命令数”一致。

## 源码追踪抽查（13 条）

1. **B02 十项命令映射**：`DisplaySettingCommands.cs:13-38` 使用 `ViewCommands.Boolean` / `ViewCommands.ReadSetting` 创建 4 个视图开关和 6 个只读查询 → `MainViewModel.Commands.cs:75-79` 把工厂追加到同一个 `ControlCommands` → `Commands.cs:110-129` 分别赋予 `ViewState` / `ReadOnly` → `CompositionRoot.cs:58-60` 经 `DispatchRemoteAsync` 进入 → `ApplicationSettingsViewModel.cs:81-87,96-98,209-221` 的属性和通知链。`get` 只读，`on/off` 只在状态不同时写入。
2. **B01 侧栏/底部发送栏**：`MainWindow.xaml:101` → `MainViewModel.Commands.cs:84-86` → `BottomSendViewCommand.cs:10-11` → `Commands.cs:110-125`；侧栏为 `MainViewModel.Commands.cs:81-82` → `Commands.cs:107-108`。两者都返回 `data.visible`，且 B02 未改其 XAML 绑定。
3. **全局显示属性持久化**：`ApplicationSettingsViewModel.cs:210-214,221` 触发 `SettingChanged` → `MainViewModel.Persistence.cs:83-89` 调 `Workspace.SetGlobalBottomSendVisible` 并 `MarkSettingsDirty`；`SessionWorkspaceViewModel.cs:799-806` 只更新会话的瞬时全局门，`PortOverrideStore.cs:66` 的每端口覆盖未被改写。
4. **端口刷新**：`MainWindow.xaml:325` → `MainViewModel.PortDiscovery.cs:26-27` → `PortRefreshCoordinator.RequestRefreshAsync`；快捷键 F5 在 `ShortcutManager.cs:23` 注册，入口不同、动作相同。
5. **串口打开/关闭**：`MainWindow.xaml:581` → `PortItemViewModel.cs:79-85` → 工作区回调 → `SessionViewModel.Connection.cs:110-129` → 会话打开/关闭；`SessionWorkspace.xaml:174` 的工具栏按钮走同一命令，`ShortcutManager.cs:22` 是第三个入口。真实串口权限仍属 A03 审查范围。
6. **保存日志**：`MainWindow.xaml:76-78` → `MainViewModel.LogFiles.cs:60,83,111` 三个异步方法；均是文件写入，不是串口命令。
7. **搜索**：`ShortcutManager.cs:28` 注册 `Ctrl+F` → `ShortcutEngine.cs:61` → `SearchViewModel.cs:130` 打开搜索；`SessionWorkspace.xaml:484,493,505` 分别绑定上一处/下一处/关闭，`SearchViewModel.cs:171,185,138` 是对应处理器。
8. **命令组执行**：`SessionWorkspace.xaml:389` → `SessionViewModel.CommandGroups.cs:71-86` 切换运行；`SessionWorkspace.xaml:325` → 同文件 `:88` 发送单条脚本命令。两者都进入串口发送路径，不能放进短同步查询。
9. **插件菜单**：`MainWindow.xaml:181-187` 只有空 `ContextMenu` → `MainWindow.xaml.cs:48-69` 每次刷新时动态创建“插件管理”和公开 `PluginMenuEntry` → `MainViewModel.Plugins.cs:88-119` 通过控制器调用插件，未使用反射暴露任意方法。
10. **日志打包**：`MainWindow.xaml:209` → `MainViewModel.Plugins.cs:139-162` 查找 `com.ducom.log-package` 激活项并打开工具页；A38 是 I08 日志打包命令族的入口别名，不另计独立命令。插件公开清单 `DuCom.Plugins.LogPackage/plugin.manifest.json` 声明 `menu`、`tool-page` 权限，实际 `Plugin.cs:58-134` 只暴露有限命令。
11. **插件管理设置页**：`SettingsWindow.xaml:492-500` → `PluginManagerViewModel.Installation.cs:12,193` 与 `Lifecycle.cs:170,230`；安装/全部启用/全部禁用/恢复内嵌插件是异步文件/进程操作，不是短同步命令。
12. **日志分析器**：`MainWindow.xaml:175` → `MainViewModel.ToolWindows.cs:110-127` 创建窗口 → `LogAnalyzerWindow.xaml:43` 的“打开文件” → `LogAnalyzerWindow.xaml.cs:97` 异步读取；分析器自身还有静态/实时两种模式（同文件 `:176-227`），不能在 CLI 里用一次同步读取假装覆盖。
13. **Telnet 与桥**：`ToolCenterWindow.xaml:302` 的启停按钮 → `ToolCenterViewModel.Telnet.cs:46`；`ToolCenterWindow.xaml:325-326` 的刷新/桥开关 → 同文件 `:111,131`；`ToolCenterWindow.xaml.cs:46` 直接接收密码框，密码只保留运行时，不能作为普通配置导出。`commands list --details` 由 `Commands.cs:55-64` 生成；`Commands.cs:66,86` 的 `IsExposed`/`DispatchRemoteAsync` 只放行 ReadOnly/ViewState，`CompositionRoot.cs:58-60` 仅负责调度。

## 排除与未扫描范围

- 纯展示：封面动画、内存/运行时间文本、状态点、端口详情 Tooltip、ASCII 表、日志列表、DataGrid 列头、分隔线、标题栏装饰、空状态文本。
- 导航：`TopMenuButton_Click`、`ToolbarMenuButton_Click`、`DuComMenu_Click` 只负责打开 ContextMenu；其子项已计入。窗口最小化/最大化/关闭作为 UI_ONLY 单列 A07。
- 非命令交互：日志滚动暂停跟随、鼠标滚轮/焦点暂停、拖放会话、GridSplitter 拖动、Shift+Enter 插入换行；保留为 UI 行为，不进入命令总线。
- 未扫描：`DuCom/plugins/BesDownload` 私有实现与私有清单、`artifacts`、`bin`、`obj`、`.workbuddy`、客户工程/固件/真实日志；未连接真实串口或硬件；未运行 GUI 或原厂工具。
- 动态菜单、快捷键行、编码列表、命令组命令和插件公开命令的实际数量随运行时配置变化；本文只按“入口族”计数，未把运行时条数伪装成静态源码数量。
- 插件内部命令仅记录公开贡献和源码中可见的 `CommandId`；BES 只记录公开菜单入口，具体命令、参数和权限待架构师另行审查。

## 建议的第一批迁移顺序

1. **已验收**：`view.sidebar`、`view.bottom-send`；保持短同步、幂等、只改全局显示状态。
2. **只读查询（本次候选）**：`settings.word-wrap`、`settings.control-characters`、`settings.font-size`、`settings.pause-wheel`、`settings.pause-focus`、`settings.pause-hint`；参数只允许 `get`，返回 `data.value` 原类型。
3. **短同步显示写入（本次候选）**：`view.line-numbers`、`view.current-line`、`view.spaces`、`view.tabs`；参数 `get/on/off`，返回 `data.visible`，只在状态不同时写入。
4. **后续只读查询**：`view.follow`、`view.float`、`serial.encoding`、`app.theme`、`app.language` 等；必须先定义访问级别，不能默认暴露。
5. **显式路径的文件/日志操作**：`log.open`、`log.save`、`config.transfer`、`logdir.select`；先完成路径、覆盖/追加、失败与取消契约。
6. **串口能力**：`serial.connection`、`serial.send`、`commandgroup.send`、`commandgroup.run`、`telnet.bridge` 只能在 A03 通过后开放；CLI 不持有串口，必须复用租约与宿主会话。
7. **插件能力**：`plugin.logpackage`、`plugin.timer`、`plugin.checksum`、`plugin.crc`、`plugin.production` 按插件权限和结果语义分别审查；`plugin.bes` 最后，且需要 A02/A03 + 用户授权，不能把 PID 当身份认证。

## 复核提示

- 原始入口按各表“入口”列求和：351；原始组行数：120；独立命令按映射表“独立命令数”求和：138。
- 状态：已验收 2（`view.sidebar`、`view.bottom-send`）；本次候选 10；未实现 125；待确认 1（BES 公开入口）。已映射/未映射/待确认：12 / 125 / 1。
- 只读覆盖 6，读写覆盖 6；`settings.font-size`、`settings.pause-*` 等只有读取方向，不能声称已完全覆盖原 GUI 写入操作。
- `351` 包含设置页直接编辑控件和插件页公开命令入口族；若评审只接受“命令绑定/点击”口径，可剔除纯绑定控件，但不得把剔除后的数字当作全量操作数。
- 本文不宣称任何未实现操作为可用 CLI，也不替代 A03/A04 的权限与异步设计；BES 私有实现仍未扫描。
