# Apple HIG Design Review · DuCom UI

> 审查依据：用户明确指定使用 GitHub 社区项目 [`dickwu/apple-design-skill`](https://github.com/dickwu/apple-design-skill)（commit `eb3fb3a0dccdd957c53a48a28c258cd9163d942b`，2026-12-16 拉取）。该仓库 README / NOTICE 明确写明是独立社区项目，**不是 Apple 官方发布或背书**；本报告按该 skill 的 Review Process 与 Improvement Mode 执行，引用页码与标题来自其 `references/hig/*.md` 镜像页面。
>
> 审查对象：DuCom（Windows / WPF 桌面串口调试与产线工具）的现有界面 + `Doc/Design/mockups/` 中的 HTML 高保真复刻稿。仅设计审查，没有修改任何 DuCom 产品源码。

---

## 0. 审查上下文（Step 1）

| 项目 | 内容 |
|---|---|
| 平台 / 框架 | Windows 桌面 / WPF（.NET），PerMonitorV2 DPI；非 SwiftUI/AppKit，按 `references/cross-platform.md` 转译 Apple 术语 |
| 应用类别与受众 | 嵌入式 / 蓝牙产测工程师；长时间盯日志、切串口、执行编译烧录与插件工具；高密度、键盘与鼠标并重 |
| 审查材料 | 用户截图；`Image/` 现有界面截图；XAML 源码静态核查；隔离 `LOCALAPPDATA` 下现有 `--ui-review-smoke` 实拍的设置页；`Doc/Design/mockups/` HTML 复刻稿与 PNG |
| 设计论点（thesis） | 当前：石墨深色 + 品牌蓝的底子成立，但缺少单一控件语言，看起来像多套界面拼接。<br>复刻稿：**Graphite Instrument · 石墨蓝精密仪表**——三层石墨表面、一条信号蓝、统一的 Select / Switch / 图标 / 焦点与克制动效，记忆点是“顶栏命令条 + 高可读日志画布”。 |
| 用户目标 | 用 `dickwu/apple-design-skill` 审 UI，用 HTML 复刻设计稿；主应用可用 ON/OFF 开关、插件只改 UI/动效不改布局交互、4K 方案等按推荐执行 |
| 证据边界 | 静态截图与 HTML 可核对布局、层次、颜色、控件状态；**不能**证明 WPF 运行时键盘遍历、UIA 朗读、High Contrast、真实 4K 屏幕拖拽与插件边界框回归，这些必须在实施阶段实测 |

---

## Design review: DuCom Desktop UI（现状 + HTML 复刻稿）

---

## Part A · 现状审查（Existing UI）

### Summary

**Overall rating: Needs work（需要改进）。** 现有界面有清晰的任务导向（左侧端口、中央日志、底部连接/发送、顶栏 AB 构建条）与可用的深色石墨底，但控件实现分裂成多套：WPF 默认控件、Fluent `ui:Button`、手写 `Path` 箭头、`PluginUiStyles` 与各插件局部样式，导致同一个“下拉 / 复选框 / 暂停 / 关闭按钮”在不同窗口表现不同。存在 1 个 Critical 可访问性问题、4 个 High 问题；现有日志工作区、菜单命令完整性与深浅主题基础值得保留。

### 八项设计原则检查（`design-principles.md`）

| 原则 | 现状判定 | 依据 |
|---|---|---|
| Purpose（有意义） | 基本符合 | 日志与连接是中心任务；但顶栏 AB 条、底部栏控件主次不够清晰，部分装饰（双层内存胶囊、圆环状态）分散注意力 |
| Agency（自主可控） | 符合 | 保留菜单、右键菜单、快捷键、可隐藏侧栏、独立插件窗口；没有锁定流程 |
| Responsibility（负责） | 符合 | 设计稿不新增权限、网络或数据收集；BES 属保留区，只讨论宿主侧皮肤，不触碰私有插件 |
| Familiarity（熟悉一致） | **违反** | 同类控件外观/状态不一致；见 High-01/02 |
| Flexibility（灵活适配） | 部分违反 | `DensityService` 固定 12/13/14/20，未实现 1K/2K/4K 密度档位；会话关闭按钮 18×18 低于桌面可点击尺寸 |
| Simplicity（简洁直接） | 基本符合 | 功能密度合理，但设置页复选框、滚动条、顶栏控件轮廓增加理解成本 |
| Craft（工艺细节） | 部分违反 | 手绘箭头、暂停圆环、图标线宽 1.1–1.7 不统一、字体渲染模式在宿主与插件间冲突 |
| Delight（愉悦） | 不足 | 缺少可记忆的视觉签名；当前更像默认控件拼装 |

### Critical（必须修复）

- **C-01 [Critical] 会话关闭按钮命中区 18×18 DIP，低于桌面最低标准**
  - **What：** `Resources/DesignTokens.xaml` 的 `Style.SessionCloseButton` 将宽高固定为 18×18，`MainWindow.xaml` 的主/右分屏会话 tab 都使用该样式；用户截图中的 `COM3 ×` 与现有截图的 `COM51 ×` 命中区同样偏小。18×18 DIP 小于桌面默认 28×28，也小于最小 20×20。
  - **Why：** `accessibility.md › Mobility`：macOS 默认控件 28×28、最小 20×20；同节强调“Consider spacing between controls as important as size”。`color.md` 不相关，不作引用。
  - **Fix：** 命中区改为 **28×28**（透明底，图标视觉 11–12px 不变），tab 最小高度 34 可容纳；HTML 复刻已在 `.session-tab .tab-close` 使用 28×28，并在 `06-main-960x640-compact.png` 验证最小窗口下不挤压日志区。

### Improvements

- **H-01 [High] 控件语言碎片化，平台内不熟悉、不一致**
  - **What：** 主窗混用 Fluent `ui:Button`（发送区）、手写 `Button` 模板（工具栏）、原生 WPF `ComboBox`（`Style.ToolbarCombo` 仅设基础属性，未覆盖箭头模板）与 Fluent 设置下拉；插件页又分别使用 `PluginUiStyles.xaml`、`BesCompactStyles.xaml`、`ProductionWindow.xaml` 内联属性、`CrcWindow.xaml` / `ChecksumWindow.xaml` 局部模板、`AudioWindow.xaml` 独立 `Audio.*` 样式。仅 ComboBox 模板至少 4 套箭头/弹层写法。
  - **Why：** `design-principles.md › Familiarity`：“Keep visuals and interactions consistent.”；`toolbars.md › Best practices`：“Prefer using standard components in a toolbar.”；`color.md › Best practices` 要求同一颜色不表达不同含义。
  - **Fix：** 建立统一 `Select / Button / IconButton / Switch / Checkbox / Input / Slider / Progress / Tabs` 模板与 `Brush.* / Radius.* / Fs.*` 令牌；HTML 复刻的“设计系统总板”与主窗/设置/插件稿均已按单一模板呈现，实施时只替换资源与模板，不触碰业务命令。

- **H-02 [High] 顶栏工程选择与暂停控件语义含糊**
  - **What：** `X10 / Debug ▾` 是普通文字按钮 + 小箭头，缺少可交互控件轮廓；暂停按钮是 22px 圆环 + 粗块双竖线，且圆环在 `AbStateIcon=Success/Error` 时被染绿/染红。一个“暂停/继续”动作控件同时承担了“烧录成功/失败”的状态颜色，用户截图中正好出现“蓝环暂停图标 + 烧录成功文字”的混淆。
  - **Why：** `toolbars.md › Actions`：“Make sure the meaning of each control is clear.”；`color.md › Best practices`：“Avoid using the same color to mean different things.”；`toolbars.md › Best practices`：工具栏分组应服务于动作频率与逻辑归属。
  - **Fix：** 工程/目标选择改为统一 Select 语汇（12px 线性 chevron、悬停浅底、弹层选中带对勾）；`编译并烧录` 为 Subtle 分段动作；暂停按钮使用 30×30 圆形动作按钮，只在“可暂停/已暂停/执行中”间变化；成功/失败由右侧状态文字 + 语义图标 + 颜色共同表达。详见 `01-main-1080p-standard.png` 与 `00-design-system.png`。

- **H-03 [High] 插件与主窗主题、字体、控件令牌漂移**
  - **What：** `PluginVisualTheme.cs` 在全局字号上统一 `+2`，且设 `TextFormattingMode.Ideal` + `ClearType`；`PluginUiRenderer.Generic.cs` 的 `ApplyTheme` 又设回 `Display` + `Auto`；`AudioWindow.xaml` 自建 `Audio.Bg #101216 / Audio.Panel #191C22 / Audio.Accent #466FE5` 等另一套色板；`ChecksumWindow.xaml` 局部写死 `#382027 / #F87171 / #10B981`；`ProductionWindow.xaml`、`CrcWindow.xaml` 窗口按钮尺寸/线宽/悬停色各不相同。
  - **Why：** `color.md › Best practices`：自定义颜色必须同时提供浅/深变体并保持语义；`dark-mode.md › Dark Mode colors`：自适应语义色，不硬编码；`typography.md › Ensuring legibility`：“Minimize the number of typefaces”；`layout.md › Visual hierarchy`：用对齐、分组与一致结构表达层级。
  - **Fix：** 插件只做**视觉覆盖层**：保留所有几何/字号档位/文案/事件，映射到全局 `Brush.* / Radius.* / 字体栈`；统一窗口按钮图标笔触及关闭悬停色；`Display + ClearType` 统一。HTML 复刻 `05-plugin-skin.png`、`07-plugin-logpackage.png`、`08-plugin-background.png` 展示统一后的皮肤；`PluginVisualTheme +2` 因属于几何锁定范围，实施时保留字号、只统一字体家族与渲染模式，并用逐控件边界框回归确认 0 位移。

- **H-04 [High] 设置页控件与容器细节拉低可读性**
  - **What：** `SettingsWindow.xaml` 中 20+ 处布尔项是原生 WPF `CheckBox`（方框约 13px，缺少显式 `MinHeight`，行点击高度接近 18–20 DIP）；实拍 `Dark-settings-0-100.png` 中默认宽滚动条压在右侧卡片圆角与文字边缘；分组卡片内对比/间距不统一。
  - **Why：** `layout.md › Visual hierarchy`：“Group related items to clearly express related information or functions.”；`accessibility.md › Mobility`：桌面控件默认 28×28、最小 20×20，间距同样重要；`toggles.md › Platform considerations › Desktop (macOS) → Switches`：分组表单可用 mini switch 保持行高一致。
  - **Fix：** 按用户确认将主应用独立单布尔设置行改为 ON/OFF Switch；分组设置页用 **34×20 mini switch**，整行可点且命中区 ≥44×32（视觉不变）；滚动条改为 8–10px 细滚动条并给内容右侧留 10px；卡片统一圆角/内边距/分组标题。见 `04-settings-dark-light.png`。

- **M-01 [Medium] 状态点只靠颜色，冗余编码不足**
  - **What：** 侧栏端口与 tab 的打开/忙/错误主要由小圆点颜色表达（虽连接图标有形态变化，但状态文字不在行内）；忙碌/恢复中/故障点分别用黄/红，色弱用户在密集侧栏里不易区分。
  - **Why：** `accessibility.md › Vision`：“Convey information with more than color alone.”；`color.md › Inclusive color`：颜色必须辅以文字或形状。
  - **Fix：** 保留颜色 + 图标/文字双编码；端口行在 tooltip 与可访问名称中给出状态文本，打开/连接图标使用不同形态；复刻稿在选中行/状态区继续使用背景、下划线、图标和文字多种线索。

- **M-02 [Medium] 系统“减少动态效果”覆盖不完整**
  - **What：** `AbPauseButton` 的旋转已检查 `SystemParameters.ClientAreaAnimation`，但封面页动画由应用内 `CoverPageAnimationEnabled` 控制，未确认自动遵循 Windows“显示动画”关闭状态；设置页又额外提供“封面页动画效果”应用内开关。
  - **Why：** `accessibility.md › Vision`：Reduce Motion 开启时应减少自动与重复动画；`motion.md › Best practices`：“Make motion optional.”；`motion.md › Providing feedback`：频繁交互避免多余动效。
  - **Fix：** 实施时统一读取 `SystemParameters.ClientAreaAnimation`（关闭时同时禁用封面扫描、Busy 旋转、开关滑块位移与弹层淡入，仅保留即时状态）；日志区、插件进度刷新保持零动画；封面页应用内开关可保留但不再是唯一控制。HTML 复刻已加入 `prefers-reduced-motion: reduce` 全量降级。

- **M-03 [Medium] 桌面端底部关键操作与既定平台指引冲突（保留并说明取舍）**
  - **What：** 连接、发送、串口参数在会话工作区底部，发送按钮在右下；`layout.md` 与 `windows.md` 的 macOS 桌面章节建议避免把关键控件/信息放在底部，因为窗口下沿可能被移出屏幕。
  - **Why：** `layout.md › Platform considerations › Desktop (macOS)`：“Avoid placing controls or critical information at the bottom of a window.”；`windows.md › Desktop (macOS)` 同样建议底栏只放少量状态信息。
  - **Fix / 取舍：** DuCom 是 Windows 串口工具，底部连接/发送栏是既有核心交互，用户要求不改交互与插件布局；因此**保留位置**，但确保对应命令在顶部菜单/快捷键与浮动发送窗口都有等价入口，状态不回退为仅底部可见。此为有意保留的平台差异，不伪装成符合 macOS 规则。HTML 复刻保留该结构。

- **M-04 [Medium] 应用内主题切换与“跟随系统”期望冲突（保留并补默认项）**
  - **What：** 现有菜单提供浅色/深色应用内切换，没有“跟随系统”。macOS HIG 建议避免应用专属外观设置，优先响应系统外观。
  - **Why：** `dark-mode.md › Best practices`：“Avoid offering an app-specific appearance setting.”；`color.md › Best practices`：颜色在浅/深与增强对比下都要成立。
  - **Fix / 取舍：** 用户未要求移除既有主题功能；复刻稿在“外观”中增加 **跟随系统** 并推荐为默认，保留浅色/深色以兼容现有习惯；两套色板全部通过对比度实算（见下）。

- **M-05 [Medium] 字体字族与渲染模式不统一**
  - **What：** 主窗 `App.xaml` 用 `Display + Auto`，插件 `PluginVisualTheme` 用 `Ideal + ClearType`，插件渲染器又写回 `Display + Auto`；日志字体缺少中文回退，存在 `Cascadia Code` 与 `Cascadia Mono` 混用。
  - **Why：** `typography.md › Ensuring legibility`：减少字体种类、保证各种背景下可读；`layout.md › Adaptability`：文本变化时布局要可读。
  - **Fix：** UI 统一 `"Segoe UI Variable Text/Display, Segoe UI, Microsoft YaHei UI"`；日志/数据统一 `"Cascadia Mono, Consolas, Microsoft YaHei UI"`；全应用与插件统一 `Display + ClearType` 与布局取整。HTML 复刻采用同一字体栈且不加载外部字体。

- **L-01 [Low] 顶栏内存胶囊双层描边、窗口按钮与图标线宽不统一**
  - **What：** `MainWindow.xaml` 内存胶囊 `BorderThickness="2"`、圆角 10，在深色下显厚重；不同窗口的关闭/最小化图标笔触 1.1–1.7 不等。
  - **Why：** `design-principles.md › Craft`：“Care about every detail.”；`layout.md › Visual hierarchy`：减少无意义容器层级。
  - **Fix：** 胶囊改单层 1px 细线、高 28、圆角 6；统一 10–12px 线性图标、1.1–1.65px 笔触、关闭悬停 `#C42B1C`。见 `00-design-system.png`。

### Craft notes（A 部分）

- **观点：** 当前界面是一套“好用的深色串口工具”，但视觉签名停留在通用深色 IDE 模板；没有一处元素让人一眼认出是 DuCom。
- **字体：** 系统字体路线正确，但大小/渲染模式由多个局部样式各自决定，层级感被削弱。
- **克制：** 深色下 `#202023` 卡片 + `#60A5FA` 强调是稳的；真正需要做减法的是控件模板数量与无意义的边框/圆环，而不是继续加装饰。

### What works（必须保留）

- 日志优先的三段式工作区结构、可隐藏侧栏与分屏；
- 石墨深色 + 单一品牌蓝的总体方向，现有深/浅色核心文字对比度基本达标；
- 顶栏 5 个菜单 + 视图菜单对命令的覆盖，右键菜单、快捷键、独立任务栏插件窗口；
- 封面页的像素栅格/DUCOM 识别图形与封面动画（作为品牌签名保留，但响应减少动效）；
- 每个插件窗口独立任务栏、置顶与关闭流程；
- 既有测试与 smoke 检查（`plugin-ui-smoke` 等）为后续视觉回归提供基础。

### Platform notes（A 部分）

- 这是 Windows/WPF 桌面应用：菜单栏/标题栏/快捷键应按 Windows 惯例保留，**不**照搬 macOS 红黄绿交通灯；`windows.md › Best practices` 提醒避免自定义窗口 UI，但 DuCom 已有 WPF `WindowChrome` 自绘标题栏，正确做法是统一视觉与命中规范，而非重写窗口系统。
- `settings.md › Desktop (macOS)` 建议设置窗弱化最小化/最大化按钮；DuCom 设置窗可调整大小（最小 800×520）是既有 Windows 习惯，复刻稿保留并在 Part B 记为 Low 取舍。
- 底部连接/发送栏与 macOS HIG 的底栏指引冲突，已在 M-03 记录为有意取舍，不宣称为 HIG 合规项。

---

## Part B · HTML 复刻稿复审（Redesign）

### Summary

**Overall rating: Good（设计稿层；尚非运行时验收）。** 复刻稿把“Graphite Instrument · 石墨蓝精密仪表”落成可交互 HTML：主窗口、设置双主题、插件皮肤规范、日志打包、背景图片与设计系统总板。8 项原则中 Purpose / Familiarity / Flexibility / Simplicity / Craft / Delight 均有明确落点；**无 Critical 或 High 遗留**。全部文字对背景的对比度已按 `web-build.md › Verify` 的方法用实际十六进制数值计算并修正，浅深两套均 ≥4.5:1；最小支持窗口 960×640 在 Compact 档位下完整可用。未评 Excellent 的原因：HTML 只是静态/轻交互复刻，WPF 运行时键盘、读屏、High Contrast 与真实多屏 DPI 需实施后独立验证。

### 已在本轮修正的复刻稿问题

- 浅色 `--text-3` 原 `#6B7585` 在 canvas/raised/control 上分别为 **4.23 / 4.42 / 4.30:1**，低于 `web-build.md › Verify` 的 4.5:1 全文字门槛 → 改为 `#606A7B`，对应 **4.96 / 5.18 / 5.04:1**（对 panel 5.46:1）。
- 浅色 `--success #0E7A45` 在 `success-soft/raised` 混合底上 **4.47:1** → 改为 `#0C6F3F`（**5.12:1**）。
- 浅色 `--warning #9A5B00` 在 `warning-soft/raised` 上 **4.50:1** 处于边界 → 改为 `#8C5200`（**5.19:1**）。
- 会话关闭按钮命中区从原型初稿 20×20 提升到 **28×28**（现有 WPF 为 18×18，见 C-01）；`switch` 视觉 38×22 / mini 34×20 / large 42×24 全部加透明扩展命中区（≥44×32）并支持 Enter / Space 与焦点环。
- 增加 `prefers-reduced-motion: reduce` 全局动效降级；HTML 内所有交互均补充 `aria-label`/`role`/`aria-pressed` 等原型级语义；主窗、设置、日志打包、背景图片与规范板均不加载外部字体、图标或图片。
- 设置“外观”加入 `界面缩放：跟随系统 / 125% / 150% / 200%`，与 `accessibility.md › Vision` 的 200% 可读性目标对齐。

### Remaining Improvements / Trade-offs（复刻稿）

- **T-01 [Medium] 用 Switch 取代复选框与 HIG 默认建议存在张力（按用户明确要求执行）**
  - **What：** 复刻稿将主应用设置的分组布尔行改为 34×20 mini ON/OFF 开关（整行命中 ≥44×32）。
  - **Why：** `toggles.md › Platform considerations › Desktop (macOS) → Switches`：“In general, don't replace a checkbox with a switch.” 同节也指出 switch 视觉重量更大、适合强调控制更多功能的设置，分组表单可用 mini switch 保持一致行高。
  - **Fix / 取舍：** 用户明确要求“可选框改成 ON/OFF 那种开关”，因此仅对**独立单布尔设置行**采用 ON/OFF；插件窗口（布局冻结）与多选/层级选项（日志窗口选择、BES 擦除芯片等）保持复选框，只升级皮肤。HTML 复刻的 `04-settings-dark-light.png` 与 `05-plugin-skin.png` 分别体现这个边界。

- **T-02 [Medium] 应用内主题选项保留，但默认改为跟随系统**
  - **What：** 现有 Light/Dark 设置保留，新增“跟随系统”并默认推荐；“外观”页可手动切换用于兼容既有用户流程。
  - **Why：** `dark-mode.md › Best practices`：“Avoid offering an app-specific appearance setting.” 直接删除既有功能会改变交互且超出用户本次范围。
  - **Fix / 取舍：** 建议实施时把“跟随系统”设为初始默认，并在 `SystemParameters.StaticPropertyChanged` / 主题变化时响应；既有手动选项仅作为兼容保留，不新增更多外观开关。

- **T-03 [Medium] 底部操作栏与发送区保持在既有位置**
  - **What：** 复刻稿保留会话底部的连接/清屏/串口参数/波特率/发送区。
  - **Why：** `layout.md › Platform considerations › Desktop (macOS)` 与 `windows.md › Desktop (macOS)` 不建议把关键操作放底栏。
  - **Fix / 取舍：** 保留 Windows 串口工具既有工作流与用户“不改交互”要求；顶部菜单仍包含所有命令，且发送栏可通过现有浮动窗口迁出；视觉上以统一高度/分组/语义色降低拥挤感。

- **T-04 [Medium] 插件布局冻结限制了应用内大字号与重排能力**
  - **What：** 插件窗口不应用 200% 界面缩放、不调整字号档位与行高；只有系统 DPI 的像素缩放生效。
  - **Why：** `accessibility.md › Vision` 鼓励文本可放大至约 200%，`layout.md › Adaptability` 要求文本变大时布局能适应；但用户明确要求插件“绝对不允许修改布局、交互，只能修改 UI 和交互动效”，两者冲突。
  - **Fix / 取舍：** 主应用提供 200% UI 缩放与四档密度；插件按用户硬约束保持几何，并在设计说明与验收中单列为限制项。若后续允许插件重排，再单独评审。

- **T-05 [Medium] 尚未覆盖 High Contrast / 焦点遍历 / 读屏运行时验证**
  - **What：** 复刻稿验证了颜色对比度、可见焦点样式与原型 ARIA，但 WPF 运行时 UIA 名称、Tab 顺序、800×520 设置最小窗、High Contrast 主题尚未实测。
  - **Why：** `accessibility.md › Vision` 要求支持更高对比度与无障碍技术；`web-build.md › Verify` 要求检查控制台/宽度/主题，运行时行为不能由静态稿证明。
  - **Fix：** 实施阶段补 `--ui-review-smoke` 扩展、键盘遍历手验、High Contrast 主题色映射与 `AutomationProperties.Name` 检查；不把静态稿自签为运行时 PASS。

- **T-06 [Low] 设置窗保留最小化/最大化按钮**
  - **What：** 与现有窗口一致保留标题栏最小化/最大化；`settings.md › Desktop (macOS)` 建议设置窗弱化这两个按钮。
  - **Why：** Windows 上设置窗支持 800×520 到较大尺寸的缩放是现有行为，且不能破坏布局与用户操作。
  - **Fix / 取舍：** 保留可缩放；仅统一窗口按钮视觉与 hover/focus 状态。

- **T-07 [Low] 图标为自绘线性风格，不是平台系统符号**
  - **What：** HTML 复刻使用统一的 16px 网格、约 1.6px 描边线性图标（Select chevron、暂停/播放/停止/发送等）。
  - **Why：** `web-build.md › Limits` 要求网页原型不要使用 SF Symbols；`toolbars.md › Actions` 要求图标含义清晰、线宽与文字匹配。
  - **Fix：** 在实施阶段优先复用现有 WPF UI `SymbolIcon` 中语义匹配的图标；仅对暂停/播放/停止等补齐同线宽矢量，保持 14–16px 视觉尺寸与 28–30px 命中区。

### What works（复刻稿）

- **层级：** 三层石墨表面 + 1px 细线 + 单一品牌蓝；顶栏命令条、日志画布、侧栏与工具栏主次清晰，符合 `layout.md › Visual hierarchy` 与 `color.md › Best practices`。
- **控件一致性：** 一个 Select 模板（12px chevron、150ms 旋转、选中对勾）、一个 Button 体系、一个焦点环、一个窗口按钮图标语言，回应 `design-principles.md › Familiarity`。
- **可访问性：** 所有文字对背景实算 ≥4.5:1；全部主要交互命中区 ≥28×28（多数 30–44）；默认可见焦点；状态用“图标 + 文字 + 颜色”；提供 `prefers-reduced-motion` 降级；系统字体栈零外部依赖。
- **适配：** Compact / Standard / Comfortable / Wide 四档令牌按逻辑工作区选择；1920×1080、2560×1440、3840×2160@150% 高清渲染与 960×640 最小窗均实拍通过；4K@100% 给 Wide + 界面缩放 150% 建议，避免二次放大 4K@200%。
- **插件边界：** 复刻的 3 个插件表面（皮肤规范/耳机产测、日志打包、背景图片）明确标注并保持原窗口尺寸、两栏/卡片/控件几何与交互；只换皮肤与状态过渡，符合 `motion.md › Best practices` 对频繁交互保持克制的要求。
- **工艺签名：** “Graphite Instrument” 有明确观点：像精密仪表而不是通用深色模板；暂停按钮只表达动作，状态由状态文字/图标承载，回应 `color.md` 一色一义。

### Platform notes（复刻稿）

- 保持 Windows 桌面习惯：原生菜单 + `WindowChrome` 自绘标题栏、右侧窗口按钮、右键菜单、Esc/Enter 语义、独立任务栏窗口；不引入 macOS 交通灯、Liquid Glass 或玻璃模糊。
- 插件窗口的自绘标题栏在 `windows.md › Best practices` 下属有意的定制，但应保持与宿主按钮一致的笔触、hover、close 红与命中尺寸；不要为此改变各插件当前尺寸。
- 设计稿中 HTML 的键盘交互、ARIA、`prefers-reduced-motion` 是原型级验证；WPF 实施需映射为 `AutomationProperties.Name`、`FocusVisualStyle`、`SystemParameters.ClientAreaAnimation` 与主题资源字典。

---

## 1. 对比度实算（WCAG 2.x 公式，`web-build.md › Verify`）

计算方式：sRGB 相对亮度 `((c+0.055)/1.055)^2.4`（`c ≤ 0.04045` 用 `c/12.92`）；半透明 soft 色按 `a × fg + (1 − a) × bg` 逐通道混合后再算。`tokens.md` 说明该 skill 把全部文字统一要求 4.5:1（比 Apple 对 18pt+/粗体的 3:1 更严格，来源类别：Skill suggestion）；本表按更严格的 4.5:1 检查。

### 深色主题（全部通过）

| 文字角色 | 对 Canvas `#090A0D` | 对 Panel `#111318` | 对 Raised `#181B21` | 对 Elevated `#1F232B` | 对 Control `#20242C` |
|---|---|---|---|---|---|
| Text Primary `#F4F6FA` | 18.30 | 17.17 | 15.94 | 14.55 | 14.38 |
| Text Secondary `#B7BFCB` | 10.68 | 10.02 | 9.30 | 8.49 | 8.39 |
| Text Muted `#8D96A5` | 6.63 | 6.23 | 5.78 | 5.28 | 5.21 |
| Accent `#6BB4FF` | 9.05 | 8.49 | 7.88 | 7.20 | 7.11 |
| Success `#3DDC84` | 11.09 | 10.41 | 9.67 | 8.83 | 8.72 |
| Warning `#FFD166` | 13.73 | 12.89 | 11.96 | 10.92 | 10.79 |
| Danger `#FF6B6B` | 7.13 | 6.70 | 6.22 | 5.67 | 5.60 |
| On-Fill `#FFFFFF` / `#2563EB` | — | 5.17 | — | — | — |

Soft 状态底（混合后）：Accent on AccentSoft/Panel **6.56**、Raised **5.96**；Success 7.99 / 7.26；Warning 9.39 / 8.60；Danger 5.58 / 5.11。均 ≥4.5。

### 浅色主题（修正后全部通过）

| 文字角色 | 对 Canvas `#F2F4F7` | 对 Panel `#FFFFFF` | 对 Raised `#F8F9FB` | 对 Elevated `#FFFFFF` | 对 Control `#F4F6F9` |
|---|---|---|---|---|---|
| Text Primary `#1B1F27` | 14.98 | 16.51 | 15.67 | 16.51 | 15.25 |
| Text Secondary `#4F5967` | 6.44 | 7.10 | 6.74 | 7.10 | 6.56 |
| Text Muted `#606A7B`（原 `#6B7585`） | **4.96**（原 4.23 ❌） | **5.46**（原 4.66） | **5.18**（原 4.42 ❌） | 5.46 | **5.04**（原 4.30 ❌） |
| Accent `#0B5CD5` | 5.44 | 5.99 | 5.69 | 5.99 | 5.53 |
| Success `#0C6F3F`（原 `#0E7A45`） | 5.67 | 6.25 | 5.93 | 6.25 | 5.77 |
| Warning `#8C5200`（原 `#9A5B00`） | 5.74 | 6.32 | 6.00 | 6.32 | 5.84 |
| Danger `#C62828` | 5.10 | 5.62 | 5.34 | 5.62 | 5.19 |
| On-Fill `#FFFFFF` / `#2563EB` | — | 5.17 | — | — | — |

Soft 状态底：Accent on AccentSoft/Panel **5.29**、Raised **5.05**；Success 5.41 / 5.12（原 raised 4.47 ❌）；Warning 5.48 / 5.19（原 raised 4.50 边界）；Danger 4.89 / 4.64（均 ≥4.5）。

命中区核验（按 CSS 规则）：工具栏图标按钮 30×30、会话关闭 28×28、顶栏菜单 30 高、Select 30–36 高、Switch 视觉 34×20/38×22/42×24 + 透明扩展命中 ≥44×32、侧栏行按钮 28×28、插件按钮 40 / 复选框 min-height 32、插件窗口按钮按现有 28/34/46 尺寸保留不改。桌面默认 28×28 / 最小 20×20 来自 `accessibility.md › Mobility`（Source class: Apple text）。

---

## 2. HTML 复刻与验证记录

| 文件 | 规格 | 验收点 |
|---|---|---|
| `mockups/index.html` | 可交互复刻导航台 | 切换主窗/设置/插件规范/日志打包/背景图片/设计系统；主窗预设 1K/2K/4K@150%/4K@100%/最小窗 + Dark/Light |
| `mockups/main.html` | 主窗口可交互 HTML | 项目下拉、构建更多菜单、暂停↔继续、跟随 toggle、可输入/发送演示日志、键盘焦点、aria；`?density=standard|comfortable|wide|compact&theme=dark|light` |
| `mockups/settings.html` | 设置双主题 HTML | Switch 可点击/Enter/Space 切换；Segmented 可切换；外观含跟随系统/125/150/200%；颜色对比全部通过 |
| `mockups/plugins.html` | 插件皮肤规范 + 耳机产测 | 1180×820 几何与行高 48/96/90/52 保持；只换视觉；BES 标注保留区边界 |
| `mockups/plugin-logpackage.html` | 日志打包 1080×900 | 960px 内容宽、双栏信息卡、选择日志窗口、问题描述、底部置顶/关闭；仅换皮肤 |
| `mockups/plugin-background.html` | 背景图片 1080×900 | 900px 内容宽、启用卡/设置卡/预览卡、控件尺寸保持；仅换皮肤 |
| `mockups/system.html` | 设计系统总板 | 色板/对照度/字阶/Select/Switch/暂停图标/插件复选框/动效/分辨率矩阵 |

实拍截图（Chrome Headless，本地文件、无网络资源）：

- `00-design-system.png` 1800×3563
- `01-main-1080p-standard.png` 1920×1080
- `02-main-1440p-comfortable.png` 2560×1440
- `03-main-4k-150.png` 3840×2160（2560×1440 逻辑视口 × 1.5 DPR，即 4K@150%）
- `04-settings-dark-light.png` 1880×720（两个 920×660 窗口并排）
- `05-plugin-skin.png` 1920×1602
- `06-main-960x640-compact.png` 960×640（最小窗口 Compact，验证无横向溢出/操作栏完整）
- `07-plugin-logpackage.png` 1080×900
- `08-plugin-background.png` 1080×900
- `09-html-replica-viewer.png` 1600×1000（HTML 复刻导航台实拍）

检查结果：

- 对比度实算：先用 Python 脚本对浅/深两套令牌逐对计算，发现并修复 3 处浅色不达标后复算，全部文字对 ≥4.5:1（最小危险色软底 4.64:1）。
- 最小宽度 960×640：`06-main-960x640-compact.png` 顶栏（菜单/工程选择/分段动作/暂停/状态/内存/窗口按钮）、侧栏、日志、底部工具栏与发送区均完整显示，无水平滚动或被裁切。
- 外部资源：HTML/CSS/JS 全部本地，字体使用系统字体栈，图标为内联 SVG，无外部字体/图片/脚本请求。
- 未测项：WPF 运行时 UIA 朗读、键盘 Tab 顺序、High Contrast 主题、真实 4K 多屏 PerMonitorV2 拖拽、插件逐控件边界框回归、既有 `--ui-review-smoke`/`plugin-ui-smoke` 运行结果——这些属于后续实施阶段验收，本报告不宣称已通过。

---

## 3. 加载的 skill 参考文件（Step 2）

实际读取并用于本报告的文件：

- `SKILL.md`（Review Process / Design improvement mode / 报告格式 / 引用规则）
- `references/cross-platform.md`、`references/tokens.md`、`references/web-build.md`
- `references/hig/design-principles.md`
- `references/hig/accessibility.md`
- `references/hig/layout.md`
- `references/hig/typography.md`
- `references/hig/color.md`
- `references/hig/dark-mode.md`
- `references/hig/windows.md`
- `references/hig/toolbars.md`
- `references/hig/settings.md`
- `references/hig/toggles.md`
- `references/hig/combo-boxes.md`
- `references/hig/motion.md`

> 引用格式说明：`页面.md › 标题` 均对应上述仓库 `references/hig/` 页面中实际存在的标题；`tokens.md` 中的数字按其 Source class 标注（Apple text / Computed / Skill suggestion / Not verifiable here）。
