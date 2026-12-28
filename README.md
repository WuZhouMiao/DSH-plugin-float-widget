# DSH 悬浮窗

DeepSeek Harness（DSH）的 Windows 桌面悬浮小窗插件。WinForms 单 exe，无第三方运行时依赖。

| 小窗对话 | 审批弹窗 | 提问弹窗 |
| :---: | :---: | :---: |
| ![小窗对话与运行进度](docs/images/chat.png) | ![权限审批](docs/images/approval.png) | ![模型提问](docs/images/question.png) |

<sub>图中为演示数据。</sub>

## 功能

- **小窗对话**：选择会话与模型直接发消息；下拉列表显示模型评分与输入/输出价格；会话运行时显示进度条。
- **审批与提问自动弹出**：权限审批、模型提问到达时弹出小窗，可直接处理，也可交回 DSH 主界面。
- **截图书签**：点击相机书签截取当前屏幕，填写用途后连同图片发给当前会话，也可只复制图片。
- **任务书签**：同时有两个以上任务时出现，点击切换会话。
- **窗口行为**：常驻置顶 / 普通窗口、收起为细条、隐藏到托盘、贴边吸附、锁定位置。
- **外观**：可调透明度与毛玻璃强度、自定义聊天背景。截图页有独立的透明度、毛玻璃和吸附设置。
- **自定义数据来源**：可填写自己的价格链接和评分链接。
- **侧边栏入口**：DSH 左侧栏「悬浮窗」页面可打开、隐藏、退出小窗。

## 环境要求

- Windows 10 / 11（x64），.NET Framework 4.x（系统自带）
- DeepSeek Harness 0.3.x / 0.4.x

## 安装

**从 npm 安装（推荐）**

在 DSH 的 Plugins 页面选择安装插件，填入包名 `dsh-plugin-float-widget`，安装后启用，必要时重启 DSH。

**使用发布包**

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

在侧边栏「悬浮窗」页面填写 http/https 链接，留空使用默认来源。价格链接和评分链接可以分别填写，支持：

- `tokendealhub.com`（仅首页列出的模型）、`apiprice.app`（只有价格）、`price.ailatest.org`、`aihot.news/leaderboard/prices`
- 网页源码中直接带表格的页面：表头有「模型」列，以及「输入 / 输出 / 评分」中至少一列
- JSON 接口，格式如下

```json
{"models":[{"id":"model-id","score":{"value":60},"price":{"input":1.0,"output":4.0}}]}
```

按模型名匹配（忽略大小写、空格与标点差异）。价格按每百万 tokens 显示，币种跟随来源（`¥` 或 `$`，不做汇率换算）；JSON 中用 `"currency":"USD"` 标明美元。评分沿用来源自身的量纲，不同网站之间不可比较。缺失的数据显示「暂无」。

靠浏览器脚本加载数据、用卡片或图片展示价格、需要登录或人机验证的网站无法读取。第三方网站改版后解析可能失效。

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
| `docs/ui-ak.md` | 界面设计说明与参考 |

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
