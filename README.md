<p align="center">
  <img src="src/MsgAgentBridge/Assets/Bridge.png" width="64" height="64" alt="">
</p>

<h1 align="center">中间商 · MsgAgentBridge</h1>

<p align="center"><strong>简体中文</strong> · <a href="README.en.md">English</a></p>

<p align="center"><strong>把微信、企业微信里沟通需求的聊天记录，直接转发给 AI。</strong></p>

<p align="center">
  <a href="https://github.com/AtomUICommunity/MsgAgentBridge/releases/latest">下载最新版</a> ·
  <a href="#使用示例">使用示例</a> ·
  <a href="#快速上手">快速上手</a> ·
  <a href="#支持的客户端">支持的客户端</a> ·
  <a href="https://github.com/AtomUICommunity/MsgAgentBridge/issues">反馈问题</a> ·
  <a href="#开源致谢">开源致谢</a> ·
  <a href="LICENSE">MITNC-1.0</a>
</p>

需求在群里聊，代码在项目里写。**中间商**把两边接起来，省去逐条复制消息、整理截图和重新描述需求的工夫。你可以把选中的图文发给 Codex 或支持 ACP 的 AI 客户端，继续项目里的已有对话，也可以新建对话。

## 使用示例

**第一步，在微信或企业微信里选中需求。** 在 Windows 桌面客户端进入多选，勾选相关消息，点击「逐条转发」左侧的 **「转发到 AI」**。这一步只把消息带入预览。

<p align="center">
  <img width="49%" src=".github/assets/wechat.svg" alt="微信多选示意图，勾选订单号格式相关消息，点击底部红框中的转发到 AI">
  <img width="49%" src=".github/assets/wecom.svg" alt="企业微信多选示意图，勾选订单导出范围相关消息，点击底部红框中的转发到 AI">
</p>

**第二步，在中间商里核对并发送。** 例如，大家已经确定导出订单时要保留订单号开头的 0，但还没决定超过一万条时是否分批。选好项目和对话后，在「任务要求」里写下你希望 AI 做的事。

> 把已确定的导出规则整理成验收清单，每条配一个测试用例。单独列出还没定下来的问题，不要替团队做决定。

![中间商主窗口示例，左侧预览订单导出需求并填写任务，右侧选择订单中心项目和新对话](.github/assets/preview.png)

*微信和企业微信配图为操作示意图，按钮位置可能随客户端版本和窗口大小变化。主窗口截图使用虚构的聊天内容和示例项目。*

## 下载与安装

| 平台 | 下载最新版 | 使用方式 |
| --- | --- | --- |
| Windows x64 | [安装版](https://github.com/AtomUICommunity/MsgAgentBridge/releases/latest/download/MsgAgentBridge-win-x64-Setup.exe) · [便携版](https://github.com/AtomUICommunity/MsgAgentBridge/releases/latest/download/MsgAgentBridge-win-x64-Portable.zip) | 支持微信和企业微信多选导入、粘贴、文件导入 |
| macOS Apple Silicon | [安装包](https://github.com/AtomUICommunity/MsgAgentBridge/releases/latest/download/MsgAgentBridge-osx-arm64-Setup.pkg) · [便携版](https://github.com/AtomUICommunity/MsgAgentBridge/releases/latest/download/MsgAgentBridge-osx-arm64-Portable.zip) | 粘贴或导入文件 |
| macOS Intel | [安装包](https://github.com/AtomUICommunity/MsgAgentBridge/releases/latest/download/MsgAgentBridge-osx-x64-Setup.pkg) · [便携版](https://github.com/AtomUICommunity/MsgAgentBridge/releases/latest/download/MsgAgentBridge-osx-x64-Portable.zip) | 粘贴或导入文件 |
| Linux x64 | [AppImage](https://github.com/AtomUICommunity/MsgAgentBridge/releases/latest/download/MsgAgentBridge-linux-x64.AppImage) | 添加执行权限后运行，粘贴或导入文件 |

发布包自带 .NET 运行时。当前安装包未签名，可对照 [SHA256SUMS.txt](https://github.com/AtomUICommunity/MsgAgentBridge/releases/latest/download/SHA256SUMS.txt) 核对下载文件。

- **Windows 多选导入**需要 Windows 10 版本 2004（内部版本 19041）或更高版本。便携版请完整解压，运行顶层的 `MsgAgentBridge.exe`，保留同目录的 `Update.exe` 和 `current` 文件夹。
- **Windows 开机启动**默认关闭，可在右上角「设置」里开启。登录后程序会在托盘运行，点击托盘图标即可打开主窗口。
- **自动更新**会在启动时和每隔 6 小时检查 GitHub 正式版，下载后下次启动时安装。在 Windows 上，请从托盘菜单选择「退出」后重新打开。

## 快速上手

1. **准备客户端。** 在本机安装并登录想用的 AI 客户端。只想生成一段可粘贴的文本时，选择「其他客户端 · 仅复制文本」即可。
2. **导入聊天。** 在 Windows 微信或企业微信中多选消息，点击多选栏旁的「转发到 AI」。这一步只导入预览。也可以在主窗口点击「粘贴」，或通过旁边的下拉菜单选择「导入文件」。
3. **核对并写任务。** 检查消息顺序、首尾和图片，删去无关或敏感内容。任务留空时，默认请 Agent 整理聊天要点与待办。
4. **选择去向。** 选中客户端和项目，再选已有对话或「在此项目中新建对话」。**点击「发送」会直接提交，没有二次确认。**结果在目标客户端中查看。

## 支持的客户端

启动时默认选中列表中第一个检测到的客户端。没装 Codex 也能直接使用 WorkBuddy 等客户端。如果都没检测到，默认选择「其他客户端 · 仅复制文本」。

| 方式 | 示例 | 能做什么 |
| --- | --- | --- |
| Codex | Codex 桌面版及支持队列的 CLI | 将图文加入目标对话队列，随后尝试打开桌面端。对话忙碌时也可以排队。「已入队」表示提交成功，执行结果请在 Codex 中查看。 |
| WorkBuddy AI · CLI | WorkBuddy AI 和独立 CodeBuddy CLI | 支持图文续发。Windows 上符合条件时可新建对话并自动打开。 |
| WorkBuddy · ACP | WorkBuddy、WorkBuddy AI 桌面版 | 通过内置 CLI 新建或恢复本地项目对话，支持按客户端能力发送图片。请先启动桌面版并登录。 |
| Agent Client Protocol（ACP） | Claude Code、Gemini CLI、Cursor Agent、OpenCode 等 | 需要安装对应的 ACP 命令或适配器。能否列出、恢复对话及接收图片取决于客户端声明的能力。 |
| 手动粘贴 | VS Code、Cursor、Windsurf、Trae 及其他客户端 | 只复制任务和引用文本，可打开选定的项目。需要自行在目标对话中粘贴并发送。 |

完整的客户端与启动命令见 [AgentCatalog.cs](src/MsgAgentBridge/Routing/Services/AgentCatalog.cs)。例如，Cursor Agent 可以通过 ACP 直发，选择 Cursor 编辑器时则会复制文本并打开项目。

## 使用边界与隐私

**从 v1.6.14 起，发往 Codex 已有对话的消息按桌面端该对话的权限执行，桥接器不再为每次发送强制指定只读沙箱。** 如果该对话允许写入文件或运行命令，转发的任务也可能使用这些权限。发送前请核对目标和权限。新建对话时，桥接器仍请求只读沙箱。

- **导入范围。** Windows 悬浮按钮开启时，程序会在本机检测前台聊天窗口的多选工具栏。点击后优先使用客户端复制或系统选区，可能覆盖剪贴板。必要时会对可见的勾选消息做本机文字识别，也会按文件名查找企业微信缓存中的图片。
- **发送范围。** 任务和聊天引用会分开组织。点击「发送」后，预览中的图文会交给所选 Agent，可能由其配置的云端服务处理并保存在对话中。请只发送有权分享的内容。ACP 客户端已获准使用的工具仍可能生效。
- **WorkBuddy AI 独立 CLI**。选择「WorkBuddy AI · CLI」后，桥接器自动检测独立 CodeBuddy CLI 和登录状态。检测不会创建会话或发送消息。缺少 CLI 时，点击「一键安装 CodeBuddy CLI」从腾讯官方下载原生包，校验 SHA-256 后写入当前用户的桥接器工具目录。无需全局 Node.js，不改系统 PATH。也可以自行按[官方指南](https://www.codebuddy.cn/docs/cli/quickstart)安装后点击「重新检测」。
- **登录和续发**。未登录时点击「打开登录窗口」，在官方终端选择与桌面端相同的站点和账号。若已进入输入框，输入 `/login`。回到桥接器会重新检测，也可手动刷新。选择项目后可续发已有对话。此入口使用 `.workbuddy-ai` 的本地记录和 CLI 自己的登录态。已授权的内置工具可能运行，不加载项目设置和外部 MCP 服务。请勿同时在两端操作同一对话。
- **新建对话（实验性）**。在 Windows 上，桌面索引结构兼容且仅有一个有效本地账号、与 CLI 登录一致时，选择项目或本地目录后，可选「＋ 在此项目中新建对话（实验性）」。首次使用需先在桌面端完成一轮对话，供桥接器核实账号。仅选择新建并发送时才会写入索引。请等登记完成再打开会话，提前打开可能缓存空页面。
- **本地索引和备份**。这是在 WorkBuddy AI 5.13.4 上验证的非官方集成。CLI 完成后，桥接器核对 ID 和工作目录，将桌面数据库备份到 `%LOCALAPPDATA%\MsgAgentBridge\tools\codebuddy\backups\WorkBuddy\before-registration.db` 并检查完整性，再通过事务新增一条索引。自动备份保留最近一次登记前的副本，其中包含本地账号和会话资料，请妥善保管。若收到「桌面登记未确认」，请保存回执中的 ID，在原目录用 `codebuddy --resume <ID>` 核对，需将 `CODEBUDDY_CONFIG_DIR` 指向用户目录下的 `.workbuddy-ai`。请勿重新投递。
- **后台执行**。发送后可收至托盘、继续导入或使用其他客户端。独立 CLI 每次运行一个任务，请保持桥接器运行。面板显示新建或续发、会话 ID 前八位、已用时间和最近阶段。有文本增量时还会显示字符数。停止任务会终止本轮 CLI，无法撤回已提交的操作。失败后若编辑区已有新内容，可清空后点「恢复上次 WorkBuddy 草稿」。
- **桌面刷新**。WorkBuddy AI 5.13.4 不实时显示独立 CLI 的流式进度，提前打开还可能显示「任务被中断」。Windows 默认勾选「完成后自动打开对应对话」。CLI 成功且新会话完成登记后，如果仍停留在原目标且未开始编辑下一条，桥接器会请求打开该会话。桌面已运行时会先短暂切到首页，避开原页面缓存。取消勾选后可用「打开对话」手动定位。
- **未看到新消息时**。在 Windows 的 WorkBuddy AI 5.13.4 上已验证切换页面可以重新加载消息。系统链接没有渲染回执，其他版本或繁忙的客户端可能仍显示旧记录。请先切到首页再打开原对话，必要时再重启 WorkBuddy AI。停止等待或未收到完成回执时请先核对原对话，桥接器不会自动重发。
- **WorkBuddy ACP**。从本机 `.workbuddy` 或 `.workbuddy-ai` 的项目会话文件头提取目录、标题和会话 ID，无法核对归属的对话不显示。部分版本的内置 CLI 会临时启动仅监听本机回环地址的密码保护服务。请保持桥接器运行至本轮结束。桌面版和 CLI 的登录状态、对话可见性可能因版本而异。
- **企业微信视频和文件（Windows）。** 多选转发或粘贴时，程序按附件名和可用的文件大小匹配企业微信本机缓存。未下载或匹配不唯一时只保留标记。可先在企业微信中下载再重试，也可通过「粘贴 → 导入文件」补充本机 MP4。
- **本机文件引用仅发往 Codex。** 预览中列出的完整文件路径会随消息进入对话，可能包含账号信息。可逐条移除，原文件不受影响。桥接器不上传引用的文件，不附视频封面或截图。Codex 需要有权限读取该路径，排队期间请保留原文件。
- **容量限制。** 每次最多 50,000 个聊天字符、8 张图片，图片合计不超过 12 MB。视频路径不占图片名额。还可导入 `.txt`、`.md`、`.png`、`.jpg`、`.jpeg` 和 `.webp` 文件。

## 常见问题

<details>
<summary>没有看到悬浮按钮，或者导入内容不完整？</summary>

请先确认使用的是 Windows 桌面客户端，且「设置 → 显示转发悬浮按钮」已开启。让聊天窗口保持在前台，完整露出多选工具栏。不同客户端版本的复制能力和界面布局可能不同。

客户端的批量复制或系统选区可以包含屏幕外的消息。如果只能识别当前画面，中间商会提示可见的勾选条数，并保持聊天窗口的位置。请核对预览，缺少的文字或原图可以粘贴或导入文件补充。提取期间再次点击悬浮按钮可以取消。

</details>

<details>
<summary>找不到客户端、项目或已有对话？</summary>

先确认客户端能独立运行并已登录，再点「刷新」。项目没有列出时可用「选择目录」。对话列表按项目或工作目录筛选，部分 ACP 客户端仅支持新建对话。

有特殊安装路径时可设置以下环境变量，完全退出程序后重新启动。

| 变量 | 用途 |
| --- | --- |
| `MSGAGENTBRIDGE_CODEX` | Codex 可执行文件的绝对路径 |
| `MSGAGENTBRIDGE_WORKBUDDY` | WorkBuddy 桌面主程序的绝对路径，如 `D:\Program Files\WorkBuddyAI\WorkBuddyAI.exe`。需要内置 CLI 和随附或系统安装的 Node.js。 |
| `MSGAGENTBRIDGE_ACP` | 自定义 ACP 客户端可执行文件的绝对路径 |
| `MSGAGENTBRIDGE_ACP_ARGS` | 自定义 ACP 启动参数，使用 JSON 字符串数组，如 `["--acp"]` |
| `MSGBRIDGE_WXWORK_FILES` | 企业微信数据根目录，默认查找「文档」下的 `WXWork` |

</details>

## 本地开发

安装 .NET 10 SDK 后，在仓库根目录运行以下命令。

```sh
dotnet restore MsgAgentBridge.slnx
dotnet test MsgAgentBridge.slnx
dotnet run --project src/MsgAgentBridge
```

安装 Python 3 和 Codex CLI 后，还可运行 `python tests/loopback.py`，使用隔离的配置目录和本地模拟服务测试新建、续发、图片及失败处理。勾选识别测试使用合成图像，无需提供聊天截图。

- [Capture](src/MsgAgentBridge/Capture) 负责工具栏识别、消息和图片导入。
- [Routing](src/MsgAgentBridge/Routing) 负责客户端发现、任务与引用文本的组织，以及手动复制。
- [Codex](src/MsgAgentBridge/Codex) 和 [Acp](src/MsgAgentBridge/Acp) 负责项目、对话和消息投递。
- [Presentation](src/MsgAgentBridge/Presentation) 包含 Avalonia 窗口和视图模型。

欢迎通过 [Issues](https://github.com/AtomUICommunity/MsgAgentBridge/issues) 反馈兼容性问题。请附操作系统、微信或企业微信版本、显示缩放比例和复现步骤。请用虚构消息复现，避免上传真实聊天、账号信息或访问令牌。

## 开源致谢

感谢以下开源项目的作者、维护者和贡献者。中间商从识别多选按钮到把需求送进 AI 对话，都离不开你们的工作。

| 开源项目 | 在中间商里的用途 |
| --- | --- |
| [.NET](https://github.com/dotnet/runtime) · [Avalonia](https://github.com/AvaloniaUI/Avalonia) | 提供运行时、跨平台桌面窗口、托盘和剪贴板支持 |
| [AtomUI](https://github.com/AtomUI/AtomUI) · [Ant Design](https://github.com/ant-design/ant-design) | 通过 AtomUI 的桌面控件和 Ant Design 主题呈现操作界面 |
| [.NET Community Toolkit](https://github.com/CommunityToolkit/dotnet) | 使用 MVVM Toolkit 管理预览、目标选择和发送状态 |
| [UIAutomation-Interop](https://github.com/FlaUI/UIAutomation-Interop) · [pyatspi2](https://github.com/GNOME/pyatspi2) | 分别接入 Windows 和 Linux 的辅助功能接口，定位多选工具栏 |
| [SkiaSharp](https://github.com/mono/SkiaSharp) | 解码剪贴板图片、提取勾选的图片并为文字识别处理图像 |
| [Codex](https://github.com/openai/codex) · [Agent Client Protocol](https://github.com/agentclientprotocol/agent-client-protocol) | 通过 Codex app-server 和 ACP 连接本机 AI 客户端，创建或继续对话 |
| [Velopack](https://github.com/velopack/velopack) | 生成安装包、便携包并从 GitHub Releases 获取更新 |
| [xUnit.net](https://github.com/xunit/xunit) · [VSTest](https://github.com/microsoft/vstest) | 验证消息导入、图片匹配、对话选择和版本更新 |

## 许可证

中间商（MsgAgentBridge）的原创代码采用 [MIT + NO CLAUDE（MITNC-1.0）](LICENSE) 许可公开源码。第 2 条明确排除 Anthropic 等特定主体。使用、修改和再分发须遵守完整许可条款。第三方依赖各自遵循原项目的许可证。发布包中的 `AtomUI-LICENSE.txt` 收录了 AtomUI 随包提供的许可文本。
