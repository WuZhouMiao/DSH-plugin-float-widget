# DSH 悬浮窗

DeepSeek Harness（DSH）的 Windows 桌面悬浮小窗插件。WinForms 单 exe，无第三方运行时依赖。

## 最新更新 · v1.1.3

适配 DeepSeek Harness 0.4.0-rc.2：悬浮窗现在通过 `sessionController.state` 读取运行/空闲状态、排队消息数和待处理输入类型，旧宿主继续回退到原有状态读取方式。界面与操作不变；升级后在 DSH 中重新加载插件或重启桌面应用即可生效。上一版的请求接管、分别显示评分/价格等功能保持不变。

## 界面预览

![DSH 悬浮窗：把会话装进桌面，让任务随时在场](docs/preview-01-hero.png)

![每一步都有回响：实时进度条、进展汇报面板与可调汇报间隔](docs/preview-02-progress.png)

![顺手才像你的工作台：外观设置、截图提问与更多细节](docs/preview-03-customize.png)

更多实机界面：[总览](docs/ui-overview.png) · [进展汇报面板](docs/report-panel.png) · [设置面板](docs/report-interval-setting.png)

## 功能

- **小窗对话**：选择会话与模型直接发消息；下拉列表显示模型评分与输入/输出价格；会话运行时显示进度条。
- **进展汇报**：运行中点击顶部进度条（或右侧「详情 ›」），查看当前模型状态、运行步骤和最近进展时间线；正常运行时标为「正常推进」，超时未收到心跳会提示可能卡住，任务结束后保留本轮汇报。面板上可「立即汇报」手动刷新，或「返回」聊天。
- **汇报间隔**：设置 →「悬浮窗」→「进展汇报间隔」滑条，可在 1–60 分钟间调整后台记录进展并推送汇报的周期（默认 1 分钟），设置重启后保留。
- **审批与提问（可选）**：开启接管后可直接作答，也可点「在 DSH 中处理」交还原会话。小窗会尝试将桌面版 DSH 置前，无法自动切换浏览器标签或会话。关闭接管会交回所有待处理请求，未提交的草稿不会保留。
- **截图书签**：点击相机书签截取当前屏幕，填写用途后连同图片发给当前会话，也可只复制图片。
- **任务书签**：同时有两个以上任务时出现，点击切换会话。
- **窗口行为**：常驻置顶 / 普通窗口、收起为细条、隐藏到托盘、贴边吸附、锁定位置。
- **外观**：可调透明度与毛玻璃强度、自定义聊天背景。截图页有独立的透明度、毛玻璃和吸附设置。
- **自定义数据来源**：可填写自己的价格链接和评分链接。
- **侧边栏入口**：DSH 左侧栏「悬浮窗」页面可打开、隐藏、退出小窗。

## 环境要求

- Windows 10 / 11（x64），.NET Framework 4.x（系统自带）
- DeepSeek Harness 0.4.0-rc.2 及后续 0.4.x 预发布版本

## 安装

**使用发布包（推荐）**

1. 从 Releases 下载 `dsh-plugin-float-widget-<版本>.zip` 并解压。
2. 在 DSH 的 Plugins 页面选择安装本地插件，填入解压出的 `dsh-float-widget` 文件夹绝对路径。
3. 启用插件，必要时重启 DSH。

**从源码安装**

```powershell
git clone <本仓库地址> dsh-float-widget
cd dsh-float-widget
powershell -ExecutionPolicy Bypass -File build.ps1
```

编译使用系统自带的 `csc.exe`，生成 `bin\DshFloatWidget.exe`。然后按上面第 2 步安装该文件夹。

## 使用

- 顶栏：`常` 切换常驻置顶，`—` 收起，齿轮打开设置，`X` 关闭（常驻开启时为隐藏到托盘）。
- 设置页分「悬浮窗」和「截图页」两个页签。
- 工具 `float_widget`：`show` / `hide` / `status` / `quit`。

### 自定义数据来源

在侧边栏「悬浮窗」页面填写 http/https 链接，留空使用默认来源。链接需返回：

```json
{"models":[{"id":"model-id","score":{"value":60},"price":{"input":1.0,"output":4.0}}]}
```

价格单位为 ¥/百万 tokens，按模型 `id` 匹配。自定义链接中缺失的数据显示「暂无」。

## 数据与隐私

- 数据目录为 `%LOCALAPPDATA%\dsh-float-widget\`，保存设置、背景图和本地桥接信息。
- 桥接服务只监听 `127.0.0.1`，请求需携带随机令牌。
- 默认情况下，插件定时向 `api.lumdatech.com` 的公开模型目录发送 GET 请求获取评分与价格，不携带对话或账号内容；请求失败时使用内置快照 `model-pricing.json`。评分与价格仅供参考，实际以你所用服务商为准。可在设置中改用自己的链接。
- 截图和消息会发送给当前会话所用的模型服务，发送前请确认画面里没有敏感内容。

## 开发

| 路径 | 内容 |
| --- | --- |
| `index.js` / `client.js` | 插件后台与侧边栏页面 |
| `src/DshFloatWidget.cs` | 小窗程序 |
| `build.ps1` / `pack.ps1` | 编译与打包 |
| `test/` | 测试 |
| `docs/ui-ak.md` | 界面设计说明、当前风格与历史记录 |

```powershell
node test/host-mock-test.mjs
powershell -ExecutionPolicy Bypass -File test/snap-drag-test.ps1
powershell -ExecutionPolicy Bypass -File test/lock-toggle-test.ps1
powershell -ExecutionPolicy Bypass -File pack.ps1
```

修改 C# 代码前先退出小窗，否则 exe 被占用无法编译；修改 `index.js` / `client.js` 后需重启 DSH。

## 已知限制

- 仅支持 Windows。
- 小窗不能新建会话，只列出当前工作区未归档的会话。
- 运行进度为按阶段估算，不是精确百分比。
- 毛玻璃磨砂屏幕时使用截图瞬间的画面，不实时刷新。

## 许可证

[MIT](LICENSE)

## 更新记录

见 [CHANGELOG.md](CHANGELOG.md)。当前版本：**1.1.2**。
