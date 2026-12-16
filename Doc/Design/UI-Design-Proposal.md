# DuCom UI 优化设计稿 v2（已按 Apple HIG Skill 审查 + HTML 复刻）

> 状态：**仅设计稿与 HTML 复刻，未修改任何产品源码、项目文件、依赖、测试或插件源码**。
> 基线：`main` @ `26265a5` 加当前工作树已有改动（仅读取，未改动）。
> 设计稿位置：`Doc/Design/`。
> 审查依据：[`dickwu/apple-design-skill`](https://github.com/dickwu/apple-design-skill) commit `eb3fb3a`（独立社区项目，非 Apple 官方发布），正式审查报告见 [`Apple-HIG-Review.md`](Apple-HIG-Review.md)。
> 产出日期：2026-12-16（v2 修订：完成 skill 五镜法审查、HTML 高保真/可交互复刻、对比度修正与 200% 缩放；用户已确认“其他待确认项按推荐执行”）。

---

## 0. 先看结论

- **是否还有优化空间：有，而且主要问题不是配色，而是“控件皮肤不统一”。** 现有石墨深色 + 品牌蓝的底子是好的，但主窗口、设置窗口、插件页面分别混用了 WPF 默认控件、Fluent 控件、手写 `Path` 箭头和多个局部模板，导致同一个“选择框 / 复选框 / 按钮 / 窗口按钮”在不同页面长得不一样。
- **设计方向：Graphite Instrument · 石墨蓝精密仪表。** 保留现有深色石墨底与蓝色主色，减少层级噪音；蓝色只表达“主操作 / 当前连接 / 选中 / 焦点”，其余用三层表面、1px 细线、一致字阶和状态色。
- **下拉选择框：** 全部统一为同一 `Select` 视觉模板（32 / 34 / 36px 高，圆角 6–8，12px 线性 chevron，150ms 旋转，弹层圆角 10、选中项带对勾）。
- **复选框：** 主应用设置里的布尔项改为 `ON / OFF` 开关（38×22，滑块 16px，160ms 位移）；工具栏中的即时视图切换（如跟随末尾）仍保留图标 toggle 形态，不强行做成开关。
- **插件界面：** 严格按“**只换 UI 皮肤和交互动效、布局与交互零改动**”处理。窗口尺寸、Grid 行列、控件宽高/字号档位、文案、命令与焦点顺序全部冻结；插件里的复选框保持原 17 / 21px 几何尺寸，只升级边框、填充、对勾与状态过渡（不能换成更宽的 Switch，否则就是改布局）。
- **字体：** 系统字体优先，不新增依赖。UI 与标题使用 `Segoe UI Variable Text / Display` → `Segoe UI` → `Microsoft YaHei UI`；日志/数据使用 `Cascadia Mono` → `Consolas` → `Microsoft YaHei UI`。统一 `Display + ClearType` 渲染设置（当前宿主与插件存在 `Display/Auto` 与 `Ideal/ClearType` 混用）。
- **1K / 2K / 4K：** 不以物理宽度硬拉伸，而是用 WPF `PerMonitorV2` 下的**逻辑工作区（物理像素 ÷ 系统缩放）**选择 `Compact / Standard / Comfortable / Wide` 四档密度令牌；4K@100% 额外提供“界面缩放 150%”自动建议，避免对 4K@200% 二次放大。
- **本次没有改代码。** 下方“待确认项”用户已确认按推荐执行；设计决策已定，待明确进入实施阶段后按白名单工单修改 WPF 代码。

---

## 1. 视觉稿总览

所有设计稿已用 HTML/CSS/轻量 JS **高保真复刻**，可在浏览器中直接打开并交互审阅：

- **交互导航台：** [`mockups/index.html`](mockups/index.html)（切换主窗/设置/插件页，1K/2K/4K/最小窗预设，Dark/Light 切换）
- 可直接打开的复刻页：`main.html`、`settings.html`、`plugins.html`、`plugin-logpackage.html`、`plugin-background.html`、`system.html`
- 静态实拍 PNG 用于归档与对比（下方表格）。

| 稿号 | 文件 | 内容 | 尺寸 |
|---|---|---|---|
| 00 | [`mockups/00-design-system.png`](mockups/00-design-system.png) | 设计系统：色板 / 字阶 / 控件 / 动效 / 分辨率矩阵 | 1800×3563 |
| 01 | [`mockups/01-main-1080p-standard.png`](mockups/01-main-1080p-standard.png) | 主窗口 · 1K (1920×1080@100%) · Standard | 1920×1080 |
| 02 | [`mockups/02-main-1440p-comfortable.png`](mockups/02-main-1440p-comfortable.png) | 主窗口 · 2K (2560×1440@100%) · Comfortable | 2560×1440 |
| 03 | [`mockups/03-main-4k-150.png`](mockups/03-main-4k-150.png) | 主窗口 · 4K (3840×2160@150%，逻辑 2560×1440) 高清渲染 | 3840×2160 |
| 04 | [`mockups/04-settings-dark-light.png`](mockups/04-settings-dark-light.png) | 设置窗口：深色常规（mini 34×20 ON/OFF 开关） + 浅色外观（统一下拉/分段/滑块/200% 缩放） | 1880×720 |
| 05 | [`mockups/05-plugin-skin.png`](mockups/05-plugin-skin.png) | 插件皮肤规范 + 耳机产测窗口（几何冻结） | 1920×1602 |
| 06 | [`mockups/06-main-960x640-compact.png`](mockups/06-main-960x640-compact.png) | 主窗口最小尺寸 · 960×640 · Compact | 960×640 |
| 07 | [`mockups/07-plugin-logpackage.png`](mockups/07-plugin-logpackage.png) | 插件页复刻 · 日志打包（1080×900 几何冻结） | 1080×900 |
| 08 | [`mockups/08-plugin-background.png`](mockups/08-plugin-background.png) | 插件页复刻 · 背景图片（1080×900 几何冻结） | 1080×900 |
| 09 | [`mockups/09-html-replica-viewer.png`](mockups/09-html-replica-viewer.png) | HTML 复刻导航台实拍 | 1600×1000 |

### 01 · 主窗口 1K 设计稿

![主窗口 1080p 设计稿](mockups/01-main-1080p-standard.png)

### 04 · 设置窗口深浅双主题

![设置窗口设计稿](mockups/04-settings-dark-light.png)

### 05 · 插件界面皮肤（布局冻结）

![插件界面皮肤设计稿](mockups/05-plugin-skin.png)

更多 HTML 复刻实拍：[日志打包](mockups/07-plugin-logpackage.png) · [背景图片](mockups/08-plugin-background.png) · [最小窗 960×640](mockups/06-main-960x640-compact.png) · [HTML 复刻导航台](mockups/09-html-replica-viewer.png)

---

## 2. 现状审查

审查依据：用户截图 + 现有 `Image/` 截图 + 源码静态核查 + 在隔离 `LOCALAPPDATA` 下运行现有 `--ui-review-smoke` 实拍设置窗口（输出在系统临时目录，未写入仓库）。

### 2.1 截图批注对应的现状问题

| 位置 | 现状问题 | 证据 |
|---|---|---|
| 顶栏 `X10 / Debug ▾` | 选择器是普通按钮 + 纯文本 + 小箭头，没有明确的可交互控件轮廓；箭头与文字基线关系粗糙 | `MainWindow.xaml` 的 `AbStrip` / `AbProject_Click` 区域；用户截图箭头所指 |
| 顶栏暂停按钮 | 自绘 22px 圆环 + 粗块双竖线，外圈有额外半透明描边；成功/失败又通过圆环变色表达，动作控件承担了状态展示，语义混杂 | `MainWindow.xaml` 中 `AbPauseButton` 的 `ControlTemplate` 与 `AbStateIcon` 触发器 |
| 顶栏“编译并烧录” | 文本按钮与右侧下拉分离，缺少分组与主次关系 | `MainWindow.xaml` `AbStrip` 第 1、2 列按钮 |
| 内存胶囊 | `BorderThickness="2"` + 圆角 10，在深色下形成“双层描边”，像旧式仪表片 | `MainWindow.xaml` `AbTrailing` 内存芯片 |
| 设置页复选框 | 大量原生 WPF 方框，尺寸小、勾选是系统蓝块，与主窗风格割裂 | `SettingsWindow.xaml` 中 20+ 处 `CheckBox`；实拍 `Dark-settings-0-100.png` |
| 设置页滚动条 | 默认宽滚动条压住右侧卡片与圆角，文字贴边 | 实拍 `Dark-settings-0-100.png` 右侧 |
| 底部工具栏 | 按钮高度 30/32 混用；`BaudRateBox` 用默认 WPF `ComboBox` 样式，箭头仍是系统箭头，与“我的项目”按钮式下拉不一致 | `DesignTokens.xaml` `Style.ToolbarCombo` 未覆盖模板；`SessionWorkspace.xaml` |
| 发送区 | 两个 Fluent `ui:Button` 与手写 `Button` 模板混用，高度/圆角/色调不一致 | `SessionWorkspace.xaml` Send pane |
| 图标体系 | 同时存在 Fluent `SymbolIcon`、手写 `Path`、线宽 1.1–1.7 不等的多种图标 | `MainWindow.xaml`、`PluginUiStyles.xaml`、`ChecksumWindow.xaml`、`CrcWindow.xaml` |
| 字体/渲染 | 主窗用 `Display + Auto`，`PluginVisualTheme` 用 `Ideal + ClearType`，`PluginUiRenderer.ApplyTheme` 又设回 `Display + Auto`；插件字号统一 +2px | `App.xaml`、`PluginVisualTheme.cs`、`PluginUiRenderer.Generic.cs` |
| 插件配色 | `AudioWindow.xaml` 自建 `Audio.*` 调色板（#101216 / #466FE5），与主色 #2563EB / #18181B 不一致；`Checksum` / `Crc` / `Production` 各自局部模板 | 对应 XAML / `PluginUiStyles.xaml` / `BesCompactStyles.xaml` |
| 插件控件 | 复选框 17px 只有描边勾；ComboBox 是手写 `Path` 箭头；按钮/输入高度 40/42 与主窗 30/32 混用；禁用透明度 0.4/0.45/0.65 不一 | `PluginUiStyles.xaml`、`BesCompactStyles.xaml` |
| 插件窗口按钮 | 生产窗 34px、CRC 28px、Audio 46px、宿主 46×48px 多套画法 | `ProductionWindow.xaml`、`CrcWindow.xaml`、`AudioWindow.xaml`、`WindowCaptionButtons.xaml` |
| 分辨率适配 | `DensityService.Apply` 实际固定 12/13/14/20，`Factor=1`，仅输出诊断字段；没有按逻辑工作区切换密度；`PluginVisualTheme` 注释提到的 K/2K/4K 档位并未真正生效 | `DensityService.cs:20-29`、`PluginVisualTheme.cs` |

### 2.2 Apple HIG Skill 审查结论

已按用户指定使用 GitHub 社区项目 **`dickwu/apple-design-skill`**（commit `eb3fb3a`；README/NOTICE 注明为非 Apple 官方、非背书的独立项目），完整读取其 `SKILL.md`、`references/tokens.md`、`references/cross-platform.md`、`references/web-build.md` 与 12 个 HIG 参考页（accessibility / layout / typography / color / dark-mode / windows / toolbars / settings / toggles / combo-boxes / motion / design-principles），按五镜法与报告格式审查现状和 HTML 复刻稿。完整报告、逐项 “What / Why / Fix”、引文页码与对比度表见 [`Apple-HIG-Review.md`](Apple-HIG-Review.md)。

**现状审查（A 部分）摘要：Needs work**

- **Critical：** 会话关闭按钮 `Style.SessionCloseButton` 仅 18×18 DIP，低于桌面最小 20×20 / 默认 28×28（`accessibility.md › Mobility`）。复刻稿改为 28×28 命中区、图标视觉不变。
- **High：** 控件模板碎片化（`design-principles.md › Familiarity`、`toolbars.md › Best practices`）；顶栏工程选择/暂停控件语义含糊（`toolbars.md › Actions`、`color.md › Best practices`）；插件主题与字体渲染漂移（`color.md`、`dark-mode.md`、`typography.md`）；设置页复选框/滚动条细节（`layout.md › Visual hierarchy`、`accessibility.md › Mobility`、`toggles.md`）。
- **Medium / Low：** 状态仅靠颜色、减少动态效果覆盖不全、底部关键操作与 macOS 桌面指引的取舍（`layout.md`/`windows.md`）、应用内主题切换（`dark-mode.md`，复刻稿默认“跟随系统”并保留手动项）、字体字体栈统一、内存胶囊双层描边等。
- **复刻稿复审（B 部分）：Good（设计稿层）**。无 Critical/High 遗留；含 4 项已记录的平台/用户约束取舍（ON/OFF 替代复选框与 `toggles.md` 的张力、主题选项保留、底部栏保留、插件几何冻结限制应用内 200% 缩放）。运行时 UIA / 键盘遍历 / High Contrast / 多屏实测留待实施验收。

本轮按 `web-build.md › Verify` 实算并修复了初版复刻稿的浅色对比度问题：`--text-3 #6B7585`（canvas 4.23:1、raised 4.42:1）→ `#606A7B`（4.96 / 5.18:1）；浅色 success `#0E7A45` 在 success-soft/raised 4.47:1 → `#0C6F3F`（5.12:1）；浅色 warning `#9A5B00` 4.50:1 边界 → `#8C5200`（5.19:1）。修正后深浅两套所有文字对均 ≥4.5:1。

---

## 3. 设计系统规范

### 3.1 色板与对比度

深色（默认）：

| 令牌 | 色值 | 用途 | 对 Panel/底色对比度（实算） |
|---|---|---|---|
| Canvas / Shell | `#090A0D` | 窗口底、外壳 | — |
| Panel | `#111318` | 面板、侧栏、工作区 | — |
| Raised / Card | `#181B21` | 卡片、顶栏侧工具栏、选中底色候选 | — |
| Elevated / Popup | `#1F232B` | 下拉弹层、浮层 | — |
| Hairline | `#282D36` | 1px 分隔线 | — |
| Border Strong | `#3C4350` | 控件边框、悬停加强 | — |
| Text Primary | `#F4F6FA` | 正文/标题 | 17.2:1（对 Panel） |
| Text Secondary | `#B7BFCB` | 二级文字、按钮图标 | 10.0:1 |
| Text Muted | `#8D96A5` | 提示、时间戳、占位符 | 6.2:1 |
| Accent / Focus | `#6BB4FF` | 焦点环、强调文字、图标 | 8.5:1 |
| Accent Fill | `#2563EB` | 主按钮填充 | 白字 5.2:1 |
| Success | `#3DDC84` | 成功、已连接 | 10.4:1 |
| Warning | `#FFD166` | 警告/中等占用 | 12.9:1 |
| Danger | `#FF6B6B` | 错误/危险操作 | 6.7:1 |
| Log Surface / Text | `#0D0F13` / `#D8DDE6` | 日志画布 | 高对比（建议 ≥ 12:1） |

浅色：

| 令牌 | 色值 | 用途 | 对白底对比度（实算） |
|---|---|---|---|
| Canvas / Panel / Raised | `#F2F4F7` / `#FFFFFF` / `#F8F9FB` | 三层表面 | — |
| Hairline / Strong | `#E2E6ED` / `#C6CDD9` | 分隔与边框 | — |
| Text Primary / Secondary / Muted | `#1B1F27` / `#4F5967` / `#606A7B` | 文字三阶（Muted 修订以满足 canvas/raised ≥4.5:1） | 16.5 / 7.1 / 5.5:1（对白底） |
| Accent / Focus | `#0B5CD5` | 浅色下强调文字 | 6.0:1 |
| Accent Fill | `#2563EB` | 主按钮填充 | 白字 5.2:1 |
| Success / Warning / Danger | `#0C6F3F` / `#8C5200` / `#C62828` | 语义色（success/warning 修订以满足 soft 底 ≥4.5:1） | 6.3 / 6.3 / 5.6:1（对白底） |

规则：现有 `Brush.*` 键名保留，新增语义键（`Brush.ElevatedSurface`、`Brush.FocusRing`、`Brush.SwitchTrack`、`Brush.SwitchThumb`、`Brush.DialogScrim` 等）；禁止在控件模板里继续硬编码 `#...`。

### 3.2 字体与字阶

- **UI / 标题：** `"Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"`；标题可用 `Segoe UI Variable Display`，回退一致。Windows 11 启用 Variable，Windows 10 自动回退 `Segoe UI`。不下载/打包字体，不引入依赖与授权审查。
- **日志 / 数据：** `"Cascadia Mono, Consolas, Microsoft YaHei UI"`，补齐中文回退（当前日志字体只写 `Cascadia Mono, Consolas`）。等宽数字用于校验码、秒表、统计。
- **渲染统一：** 全应用与插件统一 `UseLayoutRounding=True`、`TextFormattingMode=Display`、`TextRenderingMode=Auto` + ClearType hint；消除 `PluginVisualTheme` 与 `PluginUiRenderer` 的 `Ideal/Display` 冲突。
- **字阶（Standard）：**

| 角色 | 字号 / 行高 | 字重 | 用途 |
|---|---|---|---|
| Display | 28 / 34 | 650–700 | 仅大标题、品牌、封面、关键大数字 |
| Title | 20 / 28 | 600–650 | 页面标题（设置、弹窗） |
| Heading | 15 / 22 | 600–650 | 卡片标题、分组标题 |
| Body | 14 / 20 | 400 / 500 | 正文、设置标签 |
| Small | 13 / 18 | 400 / 500 / 600 | 菜单、按钮、辅助信息、端口名 |
| Caption | 12 / 16 | 400 | 说明、状态、时间 |
| Micro | 11 / 14 | 600 | 小标签、设备类型 chip |
| Log | 13 / 20 | 400 | 日志，可由用户 12–20 调整 |
| Metric | 26–32 | 600 | 校验码/秒表/统计（插件按其现有固定字号，不改） |

### 3.3 控件规范

#### Select（下拉选择框）

- 高度：Compact 28 / Standard 30（工具栏）或 32（表单）/ Comfortable 32–34 / Wide 34–36。
- 背景 `InputSurface`，1px `InputBorder`，圆角见档位；左右 padding 10 / 8。
- 箭头：12×12 线性 chevron，1.5–1.6px 圆头描边（替换所有系统默认箭头与手写不一致 Path）。
- 悬停：背景 `ControlHover` + 边框 `BorderStrong`。
- 聚焦/打开：边框 `Accent` + 3px `AccentSoft` 光环；箭头 150ms 旋转 180° 并变为强调色。
- 弹层：`Elevated` 背景、1px `BorderStrong`、圆角 10、阴影 `0 18px 44px rgba(0,0,0,.58)`、padding 4；选项高 30、圆角 6；悬停 `RowHover`；选中 `AccentSoft` + 强调色文字 + 12px 对勾（不只靠颜色）。
- 顶部工程/目标选择 `X10 / Debug` 使用同一 Select 语汇：`X10` SemiBold 主文字、`/` 弱化、`Debug` 二级文字、右侧 12px chevron；去掉松散文本与不规则间距，或者将目标显示为紧凑 `Debug` chip（见 01 稿）。

#### Switch（ON / OFF，用户已确认）

- **分组设置表单（设置窗口）：** 建议用 **mini 34×20**，与 32px 行高协调（`toggles.md › Platform considerations › Desktop (macOS) → Switches` 建议分组表单用 mini switch）；整行可点，透明命中区 ≥44×32。
- 独立设置行可用 38×22；宽松档位 42×24；滑块 16px，内边距 2px，圆角全圆。
- Off：`ControlSurface` 轨道 + `InputBorder` 边框 + 中性滑块；On：`AccentFill` 轨道 + 白色滑块。
- 动效：轨道颜色 150ms、滑块 `translateX(16px)` 160ms `cubic-bezier(.2,0,0,1)`；无回弹、无缩放布局；`prefers-reduced-motion` / `ClientAreaAnimation=false` 时即时切换。
- 状态：Hover 边框/轨道提亮；Focus 3px `AccentSoft` 光环 + 1px 强调色描边；Disabled 42% 不透明度并保留状态可读。
- 点击整行与标签仍切换（保留原 CheckBox 标签点击行为）；不新增额外保存按钮或确认步骤。
- **范围权衡：** `toggles.md › Desktop (macOS) → Switches` 写明“In general, don’t replace a checkbox with a switch.” 本稿按用户明确要求采用 ON/OFF，但仅用于**独立单布尔设置**；多选/层级选项与插件窗口仍保留 CheckBox（见 3.5）。
- **不改的地方：** 工具栏即时开关（跟随末尾等）保持按钮 toggle；插件内 boolean 不换 Switch。

#### Button / Icon Button

- 统一高度：工具栏/紧凑 28–30、标准表单 32、插件 `PluginUi.Button` 保持 40（几何冻结）、BES 保持 44。
- 变体：Primary（AccentFill）、Secondary/Default（ControlSurface + BorderStrong）、Subtle（AccentSoft + Accent）、Ghost（透明 + 悬停 ControlHover）、Danger（DangerSoft + Danger 文字/边框，仅危险动作）、Disabled（42–45% opacity）。
- 圆角 6–8，按钮文字 13 / 500；图标 14–16px，统一 1.55–1.65 线宽；图标按钮 28–30px 命中区。
- 按压反馈：背景降一档；仅圆形暂停按钮与主发送按钮允许 0.96–0.98 缩放，其余不缩放，避免工具栏抖动。
- Focus：2px 外扩焦点环或 1px 边框 + 3px 柔和光环，始终键盘可见。

#### 复选框（仅插件 & 特殊多选场景）

- 保留现有几何：`PluginUiStyles` 17×17 / min-height 32；BES 21×21 / min-height 40。
- 选中：AccentFill 实心 + 白色对勾（替代旧“灰底 + 蓝线勾”）；未选中：`InputSurface` + `InputBorder`；悬停边框强调；聚焦 3px 光环；禁用 42–45%。
- 对勾 SVG/Path 线宽 2.2 圆头，视觉上比旧 1.6 线更干净。

#### 其它

- **数据表：** 表头 12px、次级色、底部 1px 分隔；行高保持插件现状（如生产表 52）；悬停 `RowHover`；选中 `AccentSoft` + 左侧 2px 强调色内轨；不改变列宽。
- **标签页：** 高 34–38（随密度），选中背景 `TabSelected` + 2px 强调色下划线；关闭按钮命中区 **28×28**（图标仍 11–12px；修正旧 18×18 低于桌面下限的问题），悬停红色柔和底。
- **滑块：** 轨道 4px 圆角，已选段强调色，滑块 14px 带 2px 强调色边框与悬停柔光；不改变插件 Slider 高度。
- **进度条：** 高 5–6，轨道 `ControlHover`，填充语义色（运行/成功/失败）；插件保留原高度。
- **滚动条：** 宽 8–10、无箭头按钮、圆角滑块；设置页滚动条内收，内容右侧保留 10px 安全距离，不压卡片圆角。
- **顶栏/插件窗口按钮：** 统一 10–11px 线性符号、1.2px 笔触；主窗 46×44–48，插件按各自现有命中尺寸不改；关闭悬停统一 `#C42B1C` 白图标。

### 3.4 动效规范

| 场景 | 时长 | 曲线 | 说明 |
|---|---|---|---|
| Hover / Focus 颜色、边框 | 140ms | `cubic-bezier(.2,0,0,1)` | 只插值颜色/边框/阴影，不改变布局 |
| Press | 90ms | ease-out | 背景降一档；仅圆形/主按钮 scale 0.97–0.98 |
| Switch 滑块 | 160ms | `cubic-bezier(.2,0,0,1)` | 平移 16px；轨道 150ms 颜色 |
| Select chevron / 弹层 | 150ms / 140ms | ease-out | 箭头旋转 180°；弹层淡入 + 4px 上移 |
| Busy 旋转 | 900ms 线性，无限循环 | linear | 仅执行中；完成/错误即停止；遵守 `SystemParameters.ClientAreaAnimation` |
| 状态出现/切换 | 160ms | ease-out | 状态文字带图标+颜色；日志区、进度更新零动画 |

**减少动态效果：** 当系统 `ClientAreaAnimation = false` 或用户开启“减少动画”时，取消旋转、位移、缩放、弹层淡入，只保留即时状态切换。任何动画不得导致重排、焦点丢失或数值不可读。

### 3.5 插件界面边界（硬约束）

**允许修改（仅视觉与交互动效）：**

- 颜色、边框、圆角、阴影、背景/前景、图标笔触与形态。
- 控件的 hover / focus / pressed / disabled / selected 视觉状态及其过渡。
- Select 箭头、弹层、列表选中、CheckBox 对勾与填充、Slider/Progress/表格/标签页皮肤。
- 用户点击触发的折叠箭头旋转、按钮按压反馈（不改变尺寸）。
- 宿主侧皮肤资源：`PluginUiStyles.xaml`、`BesCompactStyles.xaml`、`ProductionStyles.xaml`、`ChecksumWindow.xaml` / `CrcWindow.xaml` / `AudioWindow.xaml` 的样式块（若架构师确认属于本单白名单）。

**严禁修改：**

- 控件增删、换位、重排、包裹层级；窗口宽高/MinWidth/MinHeight；Grid 行列定义、Margin、Padding、Width/Height、列宽、行高。
- **字号档位**（包括 `PluginVisualTheme` 的 +2、BES 的 18/16/14、Production 的 13/15/17/19 等）——字号变化会改换行与高度，按“布局冻结”处理。
- 文案、语言资源、命令 ID、绑定、事件、点击区域、焦点顺序、Tab 顺序、快捷键、自动刷新与业务状态机。
- 插件页内容刷新时播放动画；`PluginUiRenderer` 为进度轮询重建树，任何入场/展开动画都会变成闪烁（现有 `PluginExpanderStyle` 的注释已说明这一点，应保持零页面动画）。
- 私有 BES 插件源码。`BesCompactStyles.xaml` / `BesCompactPresentation.cs` 属宿主侧适配层，但 BES 在仓库保留区；实施前需架构师确认白名单。

**插件验收门禁：**

1. 同一窗口、同一 DPI 下，实施前后逐控件边界框（`ActualWidth/Height` + 相对窗口位置）必须一致；截图叠加允许的差异只能是颜色/圆角/描边/阴影/图标。
2. 交互路径回归与现有 `plugin-ui-smoke` 保持通过；不修改或放宽测试断言。
3. 在 100% / 125% / 150% / 200% 缩放及最小窗口尺寸下检查文字不截断、不重叠、焦点可见。

**插件范围覆盖清单（设计审查用）：**

| 界面 | 现状要点 | 本轮皮肤动作 |
|---|---|---|
| 通用声明式插件页（日志打包、背景图、秒表/定时器、通用表单） | `PluginUiStyles.xaml` 扁平按钮/42px 输入/40px 下拉/17px 复选框；标题栏由宿主 `PluginToolWindow` 提供 | 替换为统一按钮/输入/下拉/复选框/滑块/进度/表格/标签视觉；不改渲染树尺寸与命令 |
| 插件管理页 `PluginManagerControl.xaml` | 210/10/* 两栏；卡片与按钮样式基本沿主窗，但空状态与列表项辨识弱 | 强化列表选中/状态色/能力 chip/主次按钮；保持两栏几何与高级折叠 |
| 耳机产测 `ProductionWindow.xaml` | 自绘标题栏 34px 按钮、单行压缩 XAML、13px 基础字号、行高 48/96/90/52 | 统一 Graphite 表面、按钮/下拉/复选框/表格/统计数字视觉；窗口 1180×820 与全部行列边距不变（见 05 稿） |
| 校验码查询 `ChecksumWindow.xaml` | 700×480；自绘 28px 窗口按钮；固定卡片/大号等宽校验码 | 统一调色板/按钮状态/状态点动效（仅完成时可淡变，不常驻闪烁）；尺寸与 48/68/*/48 行高不变 |
| CRC 计算 `CrcWindow.xaml` | 1040×900；自绘 28px 窗口按钮；手写标题图标；表格内联覆盖 | 统一标题栏图标、按钮、表达式/表格/Expander 皮肤；尺寸与控件几何不变 |
| DuAudio 语音合成 `AudioWindow.xaml` | 1180×900；自有 `Audio.*` 色板与控件模板（已较完整但和主色不一致） | 将 `Audio.*` 映射到全局语义色（保留局部命名兼容），统一按钮/输入/分段/滑块/列表/卡片皮肤与主窗协调；不改 310/22/* 两栏和所有尺寸 |
| BES 下载/产线插件（保留区） | 宿主侧 `BesCompactStyles.xaml` 固定 18px 字号、44px 控件、21px 复选框、Expander | 如获批准，只替换宿主侧颜色/边框/箭头旋转/复选框填充/弹层；不改 18/16/14 字号与 44/21 尺寸；不改私有插件源码 |

---

## 4. 主窗口优化点（对应 01 / 02 / 03 稿）

### 4.1 顶栏命令条

- 高：Standard 44 / Comfortable 46 / Wide 48；菜单项 30px 高、圆角 6、文字 13 次级色；悬停背景 `ControlHover`。
- 分隔线：工程条前 1px × 18px 细线，替代大段空白。
- 工程与目标选择 `X10 / Debug`：统一 Select 视觉，悬停浅底 + 细边；chevron 12px；不再出现松散间距与手绘下箭头。
- 主操作 `编译并烧录`：`Subtle` 分段按钮（强调色柔和底 15% + 强调色文字与 14px 闪电图标）；右侧独立 24px chevron 段，中间 1px 强调色细线；危险擦除态切 `DangerSoft` + `Danger`，不改变命令与确认逻辑。
- 暂停按钮：30×30 圆形、图标 14px；运行中状态为强调色柔和底+暂停双竖线；暂停后换播放三角；执行中为 14px 1.8px 旋转弧且禁用点击；停止/错误等由右侧状态文字+图标承载。删除“成功还让暂停环变绿”的语义冲突。
- 进度文字：左侧 14px 语义图标（成功圆勾 / 运行转圈 / 失败警示） + 文本；成功 `Success`、失败 `Danger`、运行 `TextSecondary`；仍显示 `AbProgress`，提示与无障碍实时区域保留。
- 内存胶囊：高度 28、单层 1px 边框、圆角 6；两个指标用 6px 状态点 + 弱化标签 + SemiBold 数值；`70%` 落在警告阈值时才显示警告色，低于阈值用成功/中性色（阈值语义需架构师确认，不改变采样）。
- 窗口按钮：沿用 46px 宽命中；最小化横线 10×1，最大化方框 10×10，关闭 10×10 斜线，1.1–1.2px 笔触；关闭 hover 红底白符号。

### 4.2 左侧端口栏

- 面板圆角 12、1px 细线；工具栏高 38；图标按钮 28；`显示` / `排序` 使用 Ghost 按钮，不再像输入框。
- 端口行高 44（随密度 40–52），左侧 2px 强调轨 + `AccentSoft` 选中底；状态点 7px；端口名 14/600；下方设备名 11 次级；右侧连接/隐藏图标按钮 28px，悬停显示控件底。
- 隐藏端口仍 55% 透明度 + eye-off 图标；删除选中项时左右跳动的问题（固定 44/36 两档规则不变）。
- 底部 `DuCom` 行高与工具栏呼应，顶部分隔线；`···` 弱化。
- 空状态：居中图标 + `未发现串口` + 次级提示（不新增按钮）。

### 4.3 会话标签与日志画布

- 标签栏高 34–38；激活标签 `TabSelected` + 底部 2px 强调色下划线；关闭按钮 20px 命中区，悬停 `DangerSoft` + `Danger`。
- 日志画布 `LogSurface`，内边距 12×8；行号右对齐、弱化（不抢正文）；行高 20–24；当前行仅加极淡强调色带（不遮挡选中/搜索高亮）。
- 自定义细滚动条 8–10px、无箭头、圆角滑块；水平滚动条保持底部且不遮最后一行。
- 保留 ANSI 配色（青/绿/黄/蓝/紫），亮度在浅深主题分别微调，确保 4.5:1 可读。
- 搜索浮层：圆角 10、阴影、内边距 6、输入框 30 高、紧凑选项；不改匹配逻辑。

### 4.4 底部操作栏与发送区

- 操作栏高度 40–44（由 30/32 控件 + 上下 5px 组成），按钮组间分隔 1×16；`连接` 保持唯一实心主操作，`清屏`/`串口参数` 为 Secondary，图标按钮 30×30；`跟随末尾` 激活态强调色柔和底+强调色图标；所有下拉统一 Select（波特率 110 宽、项目 112 宽）。
- 发送输入框保持 48/52/56 高 token（`Size.SendEditor` → 密度变量），圆角 6–8，内边距 10×8，聚焦强调色边框；禁用态清晰。
- 右侧两个按钮保持上下堆叠不变：上行“运行命令组”为 Subtle（播放/停止图标），下行“发送”为 Primary 实心蓝（纸飞机图标）；单按钮高度 = (输入高 − 5px 间隙) / 2，圆角与输入一致。

### 4.5 设置窗口

- 保留 920×660 / Min 800×520，左导航 190 + 间距 12 + 内容；导航项高 34、激活项 `AccentSoft` + 左侧 3px 强调轨；图标 15px。
- 卡片 `Raised`、1px 细线、圆角 10、内边距 16；页标题 Title 20/650；描述 Caption 次级色。
- **独立布尔设置 → Switch：** 分组表单使用 **mini 34×20 ON/OFF**（整行命中 ≥44×32；标签在左、开关在右）；仅独立单布尔设置使用，日志窗口列表、BES 擦除选择等多选/层级项仍保留 CheckBox。若某行原有 `Margin` 控制纵向间距，模板保持 38–40px 行高与原有间距，不破坏滚动位置。
- **下拉统一：** 备份周期、字体、串口参数（波特率/数据位/停止位/校验/流控/编码）统一 Select 模板与弹层；`SettingsComboBox` 局部样式收敛到公共模板。
- **分段控件：** 主题（浅色/深色/跟随系统，**默认跟随系统**，保留既有手动项）、语言（简体中文/English）、界面密度（自动/标准/宽松）、界面缩放（跟随系统/125%/150%/200%）用统一 Segmented（32 高，3px 内衬，选中段加细边与轻微投影）；交互方式仍为点击切换，立即生效。
- **滑块：** 搜索面板透明度改为 4px 轨道 + 14px 滑块，右侧显示数值；保留重置按钮。
- **滚动条：** 内容 `ScrollViewer` 右侧留 10px 内边距，细滚动条不压卡片圆角。
- **插件管理页：** 保留 210/10/* 两栏与按钮顺序；强化已安装列表、空状态、状态徽标、能力 chip（圆角 6、11px、`ControlSurface`）、危险确认按钮层次（不新增确认步骤，只改颜色/边框）。
- 其余窗口（工具中心、命令组、日志过滤/分析、协议解码、变量曲线、浮动发送、更新、反馈、关于、主题消息/输入框）：全部套用公共 Button/TextBox/ComboBox/CheckBox/Switch/Tab/ScrollBar 模板与色板，不改变各窗口现有布局与业务交互。

---

## 5. 1K / 2K / 4K 自适应方案

### 5.1 原则

1. **DPI 由 WPF PerMonitorV2 负责像素缩放**：同一逻辑尺寸在 4K@200% 会自动渲染成 2 倍物理像素，清晰度靠矢量与 ClearType 保证。
2. **密度档位由逻辑工作区决定**：`logicalW = PhysicalWidth / DpiScale`，`logicalH = PhysicalHeight / DpiScale`；不直接用 3840 宽度全局放大，避免 4K@200% 变成“巨无霸”。
3. **不让分辨率改变信息架构**：主窗口仍是顶栏 + 左栏 + 日志 + 底部栏；插件窗口几何冻结，不参与重排。
4. **可选界面缩放**：设置 → 外观增加“界面密度：自动 / 紧凑 / 标准 / 宽松”与“界面缩放：跟随系统 / 125% / 150% / 200%”（默认跟随系统）。4K@100% 时自动建议 150% 并在首次检测时给出不阻塞的提示；200% 对齐 `accessibility.md › Vision` 的大字号目标；不静默修改系统设置。插件窗口受“几何冻结”约束，不应用应用内缩放（仅系统 DPI 缩放）。

### 5.2 档位判定（按窗口所在显示器的逻辑工作区）

| 档位 | 条件（DIP） | 典型环境 | Body / Small / Caption | 标题 / 日志 | 顶栏 / 表单控件 | 侧栏宽 | 行高 | 圆角 S/M/L |
|---|---|---|---|---|---|---|---|---|
| Compact | `logicalW < 1600` 或 `logicalH < 860` | 1366×768；1920×1080@125% (1536×864)；4K@300% | 13 / 12 / 11 | 18 / 12 | 40 / 30 | 208 | 40 | 6/8/10 |
| Standard | `1600 ≤ logicalW < 2200` 且 `logicalH ≥ 860` | 1920×1080@100%；4K@200%；2560×1440@125% | 14 / 13 / 12 | 20 / 13 | 44 / 32 | 224 | 44 | 6/10/12 |
| Comfortable | `2200 ≤ logicalW < 3200` | 2560×1440@100%；4K@150%；3440×1440 | 15 / 14 / 12 | 22 / 14 | 46 / 34 | 240 | 48 | 7/11/14 |
| Wide | `logicalW ≥ 3200` | 3840×2160@100% | 16 / 15 / 13 | 24 / 15 | 48 / 36 | 260 | 52 | 8/12/16 |

补充规则：

- **高度不足优先 Compact 纵向间距**：如 2560×1440@150% 逻辑 1707×960 属 Standard，但高度 < 900 时压缩顶栏与卡片上下留白。
- **多显示器：** 监听窗口 `DpiChanged` / 移动到新显示器；防抖 150ms 后按新显示器工作区应用档位；保持窗口相对位置、选中项、编辑内容与滚动位置；不重建 ViewModel、不重开串口。
- **4K@100%：** Wide 档位只把字阶上调到 16/15/13 并放大间距；若用户希望与 27" 1080p 接近的视角，开启“界面缩放 150%”（等效逻辑 2560×1440）即可。该缩放应通过布局/令牌缩放体系实现，禁止用 `Viewbox` 或位图拉伸导致文字发虚和命中区错位。
- **插件窗口：** 几何锁定，不套用主窗密度档位；保留现有尺寸并仅按当前显示器工作区钳制 `Max/Min`；只继承主题色与减少动画开关。
- **性能：** 密度令牌切换只替换资源字典（`DynamicResource` 引用自动更新），不轮询、不增加后台定时器；日志编辑器仍保持现有虚拟化/自绘能力，不能因 UI 改动降吞吐。

### 5.3 验收矩阵

- 1920×1080 @100% / 125% / 150%；2560×1440 @100% / 125% / 150%；3840×2160 @100% / 150% / 200%。
- 每档位检查：最小窗口 960×640、插件窗口最小尺寸、主窗口最大化/还原、双屏不同 DPI 拖拽。
- 截图对比：`00`–`05` 设计稿作为基线；实施后按同样条件截图叠加核对。

---

## 6. 建议实施顺序（设计决策已按推荐确认；等待进入代码实施阶段）

| 阶段 | 内容 | 主要文件（仅评估，不在本稿修改） | 风险控制 |
|---|---|---|---|
| P0 基础令牌 | 补齐颜色/字阶/密度/圆角/动效令牌；统一 `Display + ClearType`；提供设计系统资源字典 | `DesignTokens*.xaml`、`CommonControls.xaml`、`App.xaml`、`DensityService.cs` | 先做无行为差异资源映射；构建 + 现有截图回归 |
| P1 主窗顶栏与控件 | 顶栏命令条（工程 Select、编译并烧录分段按钮、暂停/状态图标、内存胶囊）；Select / 开关 / 图标按钮公共模板；设置页布尔项改 Switch、滚动条/卡片修复 | `MainWindow.xaml`、`SettingsWindow.xaml`、`SessionWorkspace.xaml`、`DesignTokens.xaml` 等 | 只改 XAML 模板/资源与少量 code-behind 交互状态视觉；不改命令与串口逻辑 |
| P2 插件视觉皮肤 | `PluginUiStyles.xaml`、`BesCompactStyles.xaml`（需批准）、`ProductionWindow.xaml`、`ChecksumWindow.xaml`、`CrcWindow.xaml`、`AudioWindow.xaml`、`PluginManagerControl.xaml` 的样式层 | 对应 XAML 样式资源与少量 `PluginVisualTheme.cs` / `PluginUiRenderer.Generic.cs` 主题渲染设置 | **逐控件边界框对比门禁**；不改字号/尺寸/命令；不触碰私有插件源码 |
| P3 自适应档位 | `DensityService` 按逻辑工作区/显示器选择档位；外观密度与缩放设置；多屏防抖与新窗口工作区钳制 | `DensityService.cs`、`App.xaml.cs`、设置相关 XAML/VM | 性能与多屏手验；保持固定 token 的稳定行为；设置项持久化需兼容旧配置 |
| P4 视觉回归 | 扩展或复用 `--ui-review-smoke` 捕获主窗/设置/插件关键页多 DPI 截图；逐项对比 00–05 设计稿与布局边界 | 仅测试/诊断代码 | 不把自签当验收；由架构师独立复跑 |

**说明：** 本稿不创建工单、不修改 `Plan.md` / `Tasks.md`、不改变协议、SDK、插件系统、.workbuddy、依赖或发布脚本。用户已确认按推荐执行（见第 7 节）；正式代码实施前仍须由架构师按 AGENTS.md 签发白名单工单。

---

## 7. 已确认项（用户指示：其他待确认按推荐执行）

1. **方向：** 采用「Graphite Instrument · 石墨蓝精密仪表」、上述色板与系统字体栈；按 `dickwu/apple-design-skill` 审查，HTML 高保真/可交互复刻。已执行，见 `Apple-HIG-Review.md`。
2. **开关范围：** 主应用独立单布尔设置改 ON/OFF（分组表单 mini 34×20）；插件内复选框保持原 17 / 21px 几何，仅换视觉。已确认。
3. **4K@100% 策略：** 自动密度档位 + 可选界面缩放（跟随系统 / 125% / 150% / 200%，4K@100% 自动建议 150%），不对 4K@150%/200% 二次放大。已确认。
4. **插件白名单：** 后续实施工单可修改宿主侧 `PluginUiStyles.xaml`、`BesCompactStyles.xaml`、`ProductionWindow.xaml`、`ChecksumWindow.xaml`、`CrcWindow.xaml`、`AudioWindow.xaml`、`PluginManagerControl.xaml` 的样式层；BES 仅宿主侧皮肤映射、不触碰私有插件源码，正式改动仍须遵循 AGENTS.md 保留区与架构师工单白名单。
5. **首期范围：** 进入实施后先做 P0 + P1（主窗口与设置），视觉与交互验收通过后再做 P2 插件皮肤和 P3 分辨率自适应。当前仍只交付设计稿，未改 WPF 源码。

---

## 8. 附：设计稿源文件与复现

`Doc/Design/mockups/` 下包含可直接在浏览器打开的 HTML/CSS/JS 复刻源：

- `index.html`：交互式复刻导航台（切换主窗/设置/插件页、1K/2K/4K/最小窗预设、Dark/Light）
- `theme.css`：色板、密度令牌、控件样式、`prefers-reduced-motion` 降级
- `replica.js`：仅原型交互（项目下拉、构建更多菜单、暂停/继续、跟随 toggle、发送演示、Switch/Segmented 键盘与 ARIA 状态）
- `main.html`：主窗口（`?density=standard|comfortable|wide|compact`、`?theme=dark|light`）
- `settings.html`：设置双主题
- `plugins.html`：插件皮肤规范 + 耳机产测窗口
- `plugin-logpackage.html` / `plugin-background.html`：日志打包、背景图片插件页复刻
- `system.html`：00 设计系统总板

截图通过本机 Chrome Headless 以 `--force-device-scale-factor` 生成；`03-main-4k-150.png` 为 2560×1440 逻辑视口 × 1.5 设备像素比渲染的 3840×2160 图像，用于预览 4K@150% 的清晰度与 Comfortable 档位效果；`06-main-960x640-compact.png` 验证最小支持窗口。HTML 复刻中的控件与脚本仅用于视觉/交互审阅，不包含产品逻辑，也不代表已经实现或验收通过。完整审查记录见 [`Apple-HIG-Review.md`](Apple-HIG-Review.md)。
