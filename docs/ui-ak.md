# 悬浮窗 UI 设计记录

> **当前样式（v1.1.1，死亡搁浅 HUD 风格）**：以深海军蓝黑画布、开罗尔蓝线框、货物橙动作色、地图节点/绳索装饰和「BRIEFING」播报语汇统一小窗、设置、进展汇报、审批/提问、截图提问窗。
>
> - **画布/层级**：`Canvas #05080D`、`Panel #080D15`、`Raised #0D1521`、`Line #204062`、`LineQuiet #142840`、`Text #E6F0F8`、`TextSecondary #8CA6BE`、`TextQuiet #587492`；信息蓝 `#2EA0FF`、行动橙 `#EEA22E`、强调橙 `#FF8422`、成功绿 `#46C47C`、危险红 `#E2423A`。
> - **控件统一**：按钮、输入框、选择项、提示卡统一为细线直角/右下切角；自绘复选框 `AkCheck`；滑条为细轨 + 方形滑块；开关为直角滑块式；语义主按钮为橙色「发送 / 提交回答 / 完成」，审批保留绿「允许一次」/红「拒绝」。
> - **信息层级**：标题使用字号/字重/颜色分工（基础磅值：标题约 10–11pt、正文 9pt、说明 8.5pt、元信息 7.6–8.2pt；v1.1.1 起再统一乘字号系数 1.18）；长问题自动换行、选项随内容增高并滚动；无预设选项时不再提示“请选择下面的选项”。
> - **窗口缩放与 DPI**：`Ui.K = max(1, DpiX/96 * 5/6)`，150% 系统缩放下约 1.25×（窗体 450×703）；所有坐标/间距走 `Ui.S()`，窗体 `AutoScaleMode=None` 避免系统二次放大。`Program.Main` 在 `SetProcessDPIAware()` 后调用 `Ui.Init()`。字号由 `Ui.Font(points, style)` 按 `points * 96 / 72 * K * Ui.TypeScale` 转成像素，`TypeScale = 1.18`；待回答页的“发送回答 / 提交回答”按钮宽度随字号加宽到逻辑 90，避免省略号。
> - **截图回归**：`test/ui-shots.cs` 每次清空专用 `_data` 并固定默认外观（透明度 10% / 毛玻璃 60%），报告时间戳用 Unix 毫秒；只截取小窗自身，不抓取窗口外桌面。2026-12-29 在 150% 缩放下重新实拍 13 张状态（`docs/ui-overview.png` 为其中六张总览）。
>
> 以下 ak-ui 章节为早期方案与版本演进记录，其中的色值、字号/DPI 描述已被上面的当前方案取代，请勿作为新改动的样式依据。

## 早期方案：ak-ui 风格（历史）

悬浮窗原先是通用 WinForms 深色样式；1.1.0 起参考开源项目 [ak-ui](https://ak-ui.yyj.moe/) 的「系统级」语言，把控件统一为硬边、切角、低饱和石墨表面与少量信号色。ak-ui 是非官方、明日方舟启发的样式库；这里只借鉴其设计原则与 token，不引入其 CSS/JS 运行时，也不使用任何游戏美术或 Logo。参考的核心约束是「先建立信息层级，再使用几何与色彩」，而不是复刻某个具体画面。

## 设计原则

- **信息优先**：深色不透明画布（`Opacity = 1.0`），不靠透出桌面或背景图制造层次，保证长文本与权限提示可读。
- **硬几何**：直角 + 仅右下角切角的按钮/输入框/面板；不使用大圆角与柔和投影。
- **橙色克制**：`#ff5e19` 只出现在顶栏 2px 品牌基线、聊天框左轨和输入框聚焦左轨，提示「当前活动区域」，不铺大面积。
- **信号色语义**：
  - 行动黄 `#f1c644`：主按钮「发送」及助手标签；
  - 信息蓝 `#4aaabe` / `#2b9fd9`：用户标签、常驻芯片、选中下拉项左轨、聚焦边；
  - 成功绿 `#46c47c`：允许一次；
  - 危险红 `#e33b3b`：拒绝；
  - 提醒黄 `#ffb648`：需要处理的待办标题。
- **状态可见**：运行中/空闲/断开用方块状态点 + 标题变化 + 底栏文案三重表达；悬停、按下、键盘焦点、禁用都有独立绘制状态。
- **中文排版**：`Microsoft YaHei UI`；标题/标签粗体，正文常规，按钮 9.2pt 粗体，小字 8.5pt；窄按钮（≤2 字）禁用省略号，长会话标题用 EndEllipsis。

## 色彩 Token

| 角色 | 值 |
| --- | --- |
| 画布 / 顶栏 / 面板 | `#111315` / `#17191b` / `#202326` |
| 控件面 / 悬停 | `#1b1e21` / `#25292d` |
| 边框 / 分隔线 | `#353a3f` / `#2a2e33` |
| 主文本 / 次文本 / 弱文本 | `#f8f8f5` / `#a9aaa7` / `#74777c` |
| 品牌橙 | `#ff5e19` |
| 行动黄 | `#f1c644`（按下 `#d8ae32`） |
| 信息蓝 | `#4aaabe` / `#2b9fd9` |
| 成功绿 / 危险红 / 提醒黄 | `#46c47c` / `#e33b3b` / `#ffb648` |

## 控件实现

- `AkGeometry.Notch`：统一的右下切角路径。
- `AkButton`：`Primary / Success / Danger / Secondary / Ghost` 五种语义；自绘悬停、按下、焦点虚线、禁用与切角。
- `AkPanel`：石墨面板 + 1px 边框 + 可选左轨（聊天区橙、输入框黄/蓝、待办黄/蓝）。
- `AkCombo`：覆盖 ComboBox 的系统亮边，保留原生下拉列表/键盘操作，并套用 `DarkMode_Explorer` 主题。
- `RichTextBox`：无边框透明底，套用 `DarkMode_Explorer`，滚动条随暗色主题。
- 顶栏：方块状态点、标题、`常驻` 芯片开关、`锁定` 芯片开关（高亮表示位置已锁定，再点一次解锁）、`−` 折叠（展开时为 `□`）、`×`。
- 会话 / 模型选择：`AkCombo` 深色下拉，两行紧凑排列；会话行带 `★` 置顶与 `· 运行中` 状态，模型行只显示简洁模型名（重名时追加 `· 提供方`），避免截断。
- 自绘区域：窗口外框细描边、顶栏橙色基线、表单右下切角（`Region`）。
- `AkTokens`：集中维护 Canvas / Panel / Raised / Inverse、Text、Line、Info、Action、Success、Danger、Emphasis 语义色，避免颜色在控件间漂移。
- 可访问性：会话、模型、对话记录、输入框、发送/提交、常驻/折叠/关闭和「在 DSH 中处理」均保留 Tab 顺序并设置 `AccessibleName`；按钮焦点环保持可见。
- DPI：窗体启用 `AutoScaleMode.Dpi`，避免高 DPI 或中文环境下的弱文本过小。

## 回归检查

- `build.ps1` 重建 exe 后，用 mock bridge 实拍：展开空态、对话、权限审批、模型选择提问、下拉列表、折叠条。
- 实际插件态（`float_widget show`）确认会话下拉显示当前工作区会话及其标题与运行状态，底栏显示当前连接的会话标题。
- 实际插件态确认「模型」下拉列出 24 个模型、当前显示 `DeepSeek-V4.1-Flash`；在非运行会话上切到 `DeepSeek-V4-Pro` 后底栏显示 `已切换模型: DeepSeek-V4-Pro`，再切回原模型，最后切回当前会话。
- AK UI 优化后实拍 `scratch/widget-ak-refined.png`：暗色石墨分层、橙色强调轨、黄色动作色与切角轮廓保持一致，正文和按钮字号提升，Host mock 回归测试通过。
- 边缘吸附（v1.4.1）：顶栏鼠标拖动使用应用内锚点拖动（`Cursor.Position` 相对按下时的偏移），避免系统 `WM_MOVING` 返回强制矩形后无法再次拖动的问题；20px 内贴齐当前显示器工作区四边/四角；贴边锁定后向内拖超过 10px 脱离（`ShouldSnapToEdge` 状态机），脱离后再次接近边缘可重新吸附。实拍 `scratch/widget-snap-live.png` 与 `scratch/widget-snap-final.png`，`widget.json` 持久化 `{"x":2200,"y":1058,"resident":true}`。
- 位置锁定（v1.5.0）：顶栏新增 `锁定` 芯片按钮（`btnLock`，`Active = positionLocked`）；锁定后 `HeaderMouseDown` 直接返回，既不进入拖动也不捕获鼠标；再次点击解锁恢复拖动。`locked` 经 `/settings` 由 Host 写入 `widget.json`，并随 `/state` 在启动时恢复；Host mock 测试覆盖 `locked` 布尔持久化、非法值忽略与解锁。
- 锁定锚点修复（v1.5.1）：锁定后 `SetExpanded` 改走 `ComputeToggleBounds(..., locked=true)`，放大/缩小都回到锁定时记录的左上角 `lockedAnchorX/Y`，不再因右下角锚点或临时贴屏产生位移；`ClampToScreen` 只负责放大时临时留在工作区内，收起时恢复锚点。`SaveSettingsInternal` 在锁定状态下保存锚点而不是临时位置；`test/lock-toggle-test.ps1` 覆盖核心几何与多次切换稳定性。
- 未锁定锚点统一（v1.5.2）：`FloatForm` 增加所有模式共用的布局锚点 `toggleAnchor`（拖动结束、锁定/解锁、首次加载/远端设置应用时捕获）。`SetExpanded` 改调 `ComputeAnchoredToggleBounds`：锁定态固定左上角；未锁定时普通悬浮位置固定顶栏左上角，真正吸附在工作区边缘的锚点保留对应贴边方向（展开仍齐边、收起可逆）。收起时回到锚点本身，不再对基准位置二次套用 8px 夹紧，因此不会出现反复放大/收起漂移；`SaveSettingsInternal` 在所有模式下保存锚点而非放大时的临时夹紧坐标。实机（解锁态）在工作区右缘 `x=2200,y=8`：展开 `360×470` → 收起 `300×52,x=2260,y=8` → 展开回到 `x=2200,y=8`，`widget.json` 锚点保持不变；重新锁定后 `2200,8` 展开/收起往返同样稳定。`test/lock-toggle-test.ps1` 全过，`host-mock-test.mjs` 全过。
- 输入框多行可见（v1.5.3）：`tbInput` 显式启用 `AcceptsReturn`/`WordWrap`，`TextChanged` 触发 `LayoutAll()`；`LayoutAll` 先用 `EM_GETLINECOUNT` 读取当前宽度下的实际行数（自动折行与 `Shift+Enter` 硬换行都计入），把文本框高度从单行 24px 增至最多 4 行（每行约 20px），`pnlInput` 底边保持在工作区底栏上方、顶边随行数上移，同时压缩 `chatFrame` 高度；清空或发送后回落到单行 42px 输入栏。实机通过 `WM_CHAR` 注入 2 行、3 行、自动折行文本确认第一行到第三行同时可见且输入框随行数增高，清零后恢复单行高度；`host-mock-test.mjs` 通过。
- 设置面板与贴边吸附开关（v1.6.0）：齿轮按钮打开内嵌 `pnlSettings` 覆盖聊天区；「贴边吸附」用自绘 `AkSwitch` 开关，`snapEnabled` 经 Host `/settings` 持久化；关闭吸附时拖动操作不再修改吸附内部状态（不出现 14px 死区），保留原有自由拖动/锚点逻辑。新增 `WidgetSettings.snapEnabled` 与测试，实机确认开/关切换立即生效、重启保留。
- 模型下拉与标签（v1.2.0+）：`cboModel` 与自绘 `AkCombo` 显示模型友好名，重名时才附加提供方后缀；切换只作用于当前会话。
- 输入框增长与换行（v1.5.3）：`tbInput` 随 `EM_GETLINECOUNT` 从单行 24px 增高到最多 4 行并压缩 `chatFrame`，发送/清空后回落。
- 聊天背景（v1.8.0）：`pnlChat` 背景改为自绘 `ChatView`（`DoubleBuffered`，`BackgroundMode=Zoom` 等比铺满 + 居中裁切），自定义图片上叠加 `Color.FromArgb(146, 13, 15, 17)` 深色遮罩保证暖白正文/提示与蓝黄角色文字的对比度；无图时绘制 `BgCanvas`。设置面板卡片内含 `AkThumbnail` 实时缩略图（79×54）、状态文字与「选择图片… / 恢复默认」按钮；`AkSwitch` 继续用于吸附开关。图片由 Host `/background` 校验（PNG/JPG/BMP/GIF，≤10 MB、≤4096px，统一转存 `background.png`）并通过 `/state.settings.backgroundImage` 下发；窗口每次轮询同步，因此上传/恢复默认立即反映且不会在退出时用旧内存值覆盖。实机验证了用户自选二次元人物背景图铺满聊天区（遮罩下仍可读）、设置面板缩略图与自定义状态、恢复默认后删除文件回到默认深色；`host-mock-test`、`snap-drag-test`、`lock-toggle-test` 全过。

- 窗口透明度与滑条（v1.9.0）：自绘 `AkSlider` 实现 0–55% 透明度（窗口 Opacity 45%–100%，默认 10% 即 0.90），支持鼠标点击/拖动、滚轮 ±2 与键盘方向键/PageUp/PageDown/Home/End；设置面板新增「窗口透明度」卡片实时显示百分比，`opacity` 经 Host `/settings` 持久化到 `widget.json` 并由 `/state.settings` 下发同步。为容纳三张卡片重新排布设置面板：贴边吸附卡片高 94（说明两行完整可见）、透明度卡片高 86、聊天背景卡片高 116。实机确认 15% 时桌面可透过窗口隐约可见、百分比与滑条同步、重启恢复；`host-mock-test`、`snap-drag-test`、`lock-toggle-test` 全过。
- 毛玻璃聊天背景：`ChatView` 对当前背景图做真实像素模糊——等比 cover 缩放到控件尺寸、`LockBits` 转 `int[]`，执行 3 轮 `BoxBlurHorizontal` + `BoxBlurVertical` 近似高斯（半径由透明度推导：`5 + (100-opacity)*0.3`，约 5–19px），按宽高/半径/背景版本缓存，只在变化时重算。开启时暗色遮罩由 174 调为 140，再叠 32° 柔光高光与冷调乳白散射层（alpha 15），文本仍用暖白/蓝黄高对比绘制；关闭时直接画原图并释放缓存。设置面板新增「毛玻璃效果」`AkSwitch`（默认开），`glass` 由 Host `saveSettings` 校验并持久化；透明度卡片加高到 106，背景卡片下移到 y=258。未采用系统 SCA/DWM 亚克力路径：经独立探针验证 Win11 22H2 下 `DWMWA_SYSTEMBACKDROP_TYPE` 对无边框 Form 无效，加 `WS_CAPTION + WM_NCCALCSIZE` 会破坏自绘标题栏，SCA state=4 在 `Form.Opacity<1` 的分层窗口上效果不稳定；软件模糊跨环境一致且仍能与透明度滑条叠加。实机确认默认 15% 透明度时背景柔化成暗色磨砂色块、开启/关闭切换即时且写入 `widget.json`、滑条调到 46% 时模糊半径同步增大、重启后 `glass:true` 保持；`host-mock-test`（新增 `glass` 断言）全过。
- 毛玻璃强度滑条：把 早期的「毛玻璃效果」开关替换为独立的「毛玻璃强度」`AkSlider`（0–100，默认 60），不再由透明度滑条推导模糊半径。`ChatView.SetBackgroundFrost(int strength)` 将强度线性映射到 1–20px 模糊半径（`level * 0.20`，0 即关闭并释放缓存），`OnPaint` 的暗色遮罩、32° 柔光高光、冷调乳白散射层随强度渐变（veil 152→134、sheen 12→30、milk 6→18）。`FloatForm` 以 `glassStrength` 替代 `glassEnabled`：`ApplyOpacity()` 调用 `chatView.SetBackgroundFrost(glassStrength)`；`UpdateOpacityUi()` 同步透明度与毛玻璃两条滑条/数值（0 显示「关」）；`LoadSettings` 读 `glassStrength` 并兼容旧 `glass` 布尔；`SaveSettingsInternal` 同时写入 `glassStrength` 与 `glass = glassStrength > 0`；`ApplyState` 优先同步 `glassStrength`，旧 Host 只有 `glass` 时回落映射到 0/默认 60。Host `saveSettings` 对 `glassStrength` 取整并夹紧 0–100、同步 `glass` 布尔；`host-mock-test` 增补 0 关闭、默认 60、取整、夹紧、非法值忽略断言。设置面板透明度卡片调整为 112px 高：标题行 y5、透明度滑条 y25、毛玻璃标题/数值 y48、毛玻璃滑条 y65、说明 y90；背景卡片下移到 y264，Done 仍固定在底部无重叠。实机拖动强度滑条至 22 / 99 / 0 / 58 验证即时生效、数值显示、`0` 恢复原图并写 `glass:false`、`58%` 重启保留；最终保留强度 `58%`、透明度 `15%`、`glass:true`。`node dsh-float-widget/test/host-mock-test.mjs`、`test/snap-drag-test.ps1`、`test/lock-toggle-test.ps1` 全部通过。
- 运行进度条：新增自绘 `RunProgressStrip`（位于聊天区顶部，ak-ui 细线 + 信息蓝主轨 + 流动高光），不再占用第三行下拉框；Host 从 `turn/start`、`step/start`、`tool/call`、`tool/result`、`assistant/message`、`turn/end` 聚合阶段、步骤、当前工具与耗时，经 `/state.progress` 下发。展开态左侧显示阶段与工具、右侧显示 `第 N 步 · 耗时`；折叠态标题精简为 `运行 工具名` / `运行中 · 第 N 步`，标题栏保留常驻 / 展开 / 关闭三个按钮，底部绘制迷你进度线。进度为阶段估算而非精确百分比；等待许可或回答时让位给待处理卡片。
