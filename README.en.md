<p align="center">
  <img src="src/MsgAgentBridge/Assets/Bridge.png" width="64" height="64" alt="">
</p>

<h1 align="center">MsgAgentBridge · 中间商</h1>

<p align="center"><a href="README.md">简体中文</a> · <strong>English</strong></p>

<p align="center"><strong>Send selected WeChat and WeCom messages to an AI conversation in your project.</strong></p>

<p align="center">
  <a href="https://github.com/AtomUICommunity/MsgAgentBridge/releases/latest">Download</a> ·
  <a href="#example">Example</a> ·
  <a href="#quick-start">Quick start</a> ·
  <a href="#supported-clients">Supported clients</a> ·
  <a href="https://github.com/AtomUICommunity/MsgAgentBridge/issues">Report an issue</a> ·
  <a href="#acknowledgments">Acknowledgments</a> ·
  <a href="LICENSE">MITNC-1.0</a>
</p>

When your team works out requirements in a group chat, **MsgAgentBridge** brings the discussion into your development project. Select messages and images, review them together, then send them to Codex or an AI client that supports the Agent Client Protocol (ACP). You can pick up an existing conversation or start a new one.

The desktop app currently uses Simplified Chinese. This guide includes the labels you’ll see on screen.

## Example

**1. Select the relevant messages in WeChat or WeCom.** On Windows, enter multi-select mode and click **Forward to AI (转发到 AI)** to the left of the regular forwarding controls. This opens a preview. Nothing is sent to the agent yet.

<p align="center">
  <img width="49%" src=".github/assets/wechat.en.svg" alt="WeChat example with three messages about order IDs selected and Forward to AI highlighted">
  <img width="49%" src=".github/assets/wecom.en.svg" alt="WeCom example with three messages about order exports selected and Forward to AI highlighted">
</p>

**2. Review the messages and give the agent a task.** The team agreed to preserve leading zeros in order IDs. They haven’t decided whether to split exports over 10,000 orders. Choose the project and conversation, then enter a request in **Task (任务要求)**.

> Turn the agreed export rules into an acceptance checklist with one test case per rule. List open questions separately and leave those decisions to the team.

![MsgAgentBridge showing the chat preview and task on the left, with the Orders project and a new Codex conversation selected on the right](.github/assets/preview.png)

*The two toolbar illustrations use translated labels. Button placement can vary by client version and window size. The main window shows the actual Chinese interface with fictional messages and a sample project.*

## Download and install

| Platform | Latest release | Import options |
| --- | --- | --- |
| Windows x64 | [Installer](https://github.com/AtomUICommunity/MsgAgentBridge/releases/latest/download/MsgAgentBridge-win-x64-Setup.exe) · [Portable ZIP](https://github.com/AtomUICommunity/MsgAgentBridge/releases/latest/download/MsgAgentBridge-win-x64-Portable.zip) | Select messages in WeChat or WeCom, paste, or import files |
| macOS Apple Silicon | [Installer](https://github.com/AtomUICommunity/MsgAgentBridge/releases/latest/download/MsgAgentBridge-osx-arm64-Setup.pkg) · [Portable ZIP](https://github.com/AtomUICommunity/MsgAgentBridge/releases/latest/download/MsgAgentBridge-osx-arm64-Portable.zip) | Paste or import files |
| macOS Intel | [Installer](https://github.com/AtomUICommunity/MsgAgentBridge/releases/latest/download/MsgAgentBridge-osx-x64-Setup.pkg) · [Portable ZIP](https://github.com/AtomUICommunity/MsgAgentBridge/releases/latest/download/MsgAgentBridge-osx-x64-Portable.zip) | Paste or import files |
| Linux x64 | [AppImage](https://github.com/AtomUICommunity/MsgAgentBridge/releases/latest/download/MsgAgentBridge-linux-x64.AppImage) | Mark the AppImage as executable, launch it, then paste or import files |

The packages include the .NET runtime. The installers are unsigned. You can compare the SHA-256 hash of your download against [SHA256SUMS.txt](https://github.com/AtomUICommunity/MsgAgentBridge/releases/latest/download/SHA256SUMS.txt).

- **Windows multi-select** requires Windows 10 version 2004 (build 19041) or later. For the portable version, extract the entire ZIP and run the top-level `MsgAgentBridge.exe`. Keep `Update.exe` and the `current` folder alongside it.
- **Launch at sign-in** is off by default on Windows. Enable it in Settings (设置) to start in the system tray. Click the tray icon to open the main window.
- **Automatic updates** check GitHub Releases at startup and every six hours. Downloaded updates take effect on the next launch. On Windows, choose Exit (退出) from the tray menu before reopening the app.

## Quick start

1. **Set up your client.** Install and sign in to the AI client you want to use. To prepare text for manual pasting, select Other clients · Copy text only (其他客户端 · 仅复制文本).
2. **Import the discussion.** Use Forward to AI (转发到 AI) on Windows, click Paste (粘贴), or choose Import files (导入文件) from the menu beside Paste.
3. **Review the preview.** Check the first and last messages, their order, and the images. Remove unrelated or sensitive material. Leave the task blank to ask for a summary and action items.
4. **Choose a destination.** Select the client and project, then choose a conversation or New conversation in this project (在此项目中新建对话). **Send (发送) submits immediately without a second confirmation.** Read the reply in your AI client.

## Supported clients

| Connection | Examples | Capabilities |
| --- | --- | --- |
| Codex | Codex desktop and a CLI with queue support | Queue text and images even while the conversation is busy. MsgAgentBridge then tries to open the conversation. A queue receipt confirms submission. Check Codex for the result. |
| WorkBuddy AI · CLI | WorkBuddy AI and standalone CodeBuddy CLI | Resume a conversation with text and images. Compatible Windows installations can also create and open new conversations. |
| WorkBuddy · ACP | WorkBuddy or WorkBuddy AI desktop | Sign in to the desktop app first. The bundled CLI can start or resume local project conversations and send images if supported. |
| Agent Client Protocol (ACP) | Claude Code, Gemini CLI, Cursor Agent, OpenCode | Install the relevant ACP command or adapter. Listing conversations, resuming sessions, and accepting images depend on the capabilities the client reports. |
| Manual paste | VS Code, Cursor, Windsurf, Trae, or another client | Copy the task and quoted text, optionally opening the selected project. Paste and send in the target conversation yourself. Images are unsupported in this mode. |

At startup, the first detected client in [AgentCatalog.cs](src/MsgAgentBridge/Routing/Services/AgentCatalog.cs) is selected. Codex is optional. If no client is detected, the app defaults to copying text.

Cursor Agent can receive a prompt over ACP. Selecting the Cursor editor copies the text and opens the project.

## Privacy and limits

**Starting with v1.6.14, messages queued in existing Codex conversations run with the permissions of that desktop conversation.** MsgAgentBridge no longer requests a read-only sandbox for each submission. If the conversation allows file writes or commands, forwarded tasks may use those permissions. Check the destination and permissions before sending. MsgAgentBridge still requests a read-only sandbox when creating a new conversation.

- **Import.** With the floating button enabled, the app checks the foreground chat window locally for the multi-select toolbar. Clicking the button can overwrite your clipboard. The app first tries the client’s copy function and the system selection. It can also recognize text in visible, checked messages locally and look up WeCom images by filename in the local cache.
- **Sending.** The app separates your task from the quoted messages. When you click Send, the selected agent receives the previewed text and images. Its configured cloud service may process the content and retain it in the conversation. Only share material you’re authorized to send. Tools the ACP client already has permission to use may still run.
- **WorkBuddy AI standalone CLI**. Select “WorkBuddy AI · CLI” to check installation and sign-in without creating a session or sending a message. If missing, click “一键安装 CodeBuddy CLI” to download Tencent’s native package. The bridge verifies SHA-256 and installs it in its per-user tools directory. No global Node.js installation or PATH change is required. Alternatively, follow the [official guide](https://www.workbuddy.ai/docs/enterprise/222639544162607104) and click “重新检测”.
- **Sign in and resume**. Click “打开登录窗口” and sign in via the official terminal with the same account and region as desktop. Enter `/login` if already at a prompt. Returning to the bridge triggers another check. You can also refresh manually. Choose a project to resume an existing conversation. This uses local `.workbuddy-ai` records and the CLI login. Authorized built-in tools may run. Project settings and external MCP servers are excluded. Avoid concurrent turns in the same conversation.
- **New conversations (experimental)**. On Windows, choose a local folder or project and select “＋ 在此项目中新建对话（实验性）”. This requires a compatible desktop index with a single active local account matching the CLI. Complete a desktop turn first to establish the account. Only sending to this explicit option adds an entry. Opening the conversation too early may cache an empty page.
- **Local index and backup**. This unofficial integration was tested on WorkBuddy AI 5.13.4. After the CLI finishes, the bridge verifies the ID and folder, backs up the database to `%LOCALAPPDATA%\MsgAgentBridge\tools\codebuddy\backups\WorkBuddy\before-registration.db`, checks integrity and inserts one row in a transaction. Keep this rolling backup private. It contains account and conversation metadata. If registration is unconfirmed, keep the ID. To check the turn, set `CODEBUDDY_CONFIG_DIR` to your home directory’s `.workbuddy-ai` folder and run `codebuddy --resume <ID>` in the original project. Avoid sending the same content again.
- **Background execution**. Keep the bridge running, including in the tray. You can import another chat or use another client while one standalone CLI task runs. The panel shows whether the turn is new or resumed, the first eight characters of its ID, elapsed time, the latest stage and a character count when text streams. Stopping ends the CLI process and cannot undo submitted actions. If a failed draft could not be restored because you started editing another one, clear the editor and click “恢复上次 WorkBuddy 草稿”.
- **Desktop refresh**. WorkBuddy AI 5.13.4 does not stream standalone CLI progress into the desktop conversation. Opening it early may show an interrupted task. On Windows, “完成后自动打开对应对话” is enabled by default. After completion and any required registration, the bridge requests the confirmed conversation if the target is unchanged and the editor is still empty. If WorkBuddy AI is running, the bridge briefly opens Home first to avoid stale page data. Uncheck the option to use “打开对话” manually.
- **Missing messages**. Switching pages reloaded the conversation on WorkBuddy AI 5.13.4 for Windows. System links cannot confirm rendering. If the client is busy or a different version still displays cached history, go to Home and reopen the conversation. Restart WorkBuddy AI if needed. Check the original conversation before retrying a stopped or unconfirmed turn. The bridge never resends it automatically.
- **WorkBuddy ACP**. The app reads project paths, titles and IDs from local session file headers under `.workbuddy` or `.workbuddy-ai`. It omits sessions whose project cannot be verified. Some bundled CLI versions start a temporary password-protected service on loopback. Keep MsgAgentBridge open until the turn finishes. Sign-in state and conversation visibility may differ between desktop and CLI versions.
- **WeCom videos and files on Windows.** Multi-select and paste match attachment names and available file sizes against the local WeCom cache. Missing or ambiguous files keep a placeholder. Download the files in WeCom and retry, or use **Import files** to add a local MP4.
- **Local file references are for Codex only.** Review the full paths before sending. They may contain account details and will appear in the conversation. Remove any unwanted references without deleting the files. The bridge sends no file contents, video covers or screenshots for these references. Keep the files available until Codex has processed the request. Access depends on conversation permissions.
- **Limits.** A draft can contain up to 50,000 chat characters and eight images totaling up to 12 MB. Local video references take no image slots. Other supported files include `.txt`, `.md`, `.png`, `.jpg`, `.jpeg`, and `.webp`.

## Troubleshooting

<details>
<summary>Why is the floating button missing, or why did only some messages appear?</summary>

Use the Windows desktop client and enable Show floating button (显示转发悬浮按钮) in Settings (设置). Keep the chat window in the foreground with its multi-select toolbar fully visible. Client versions vary in layout and copy support.

Native copying or system selection can include messages outside the visible area. If only on-screen recognition is available, the app reports how many visible messages it imported and leaves the chat in place. Check the preview and paste or import missing text or original images. Click the floating button again during capture to cancel.

</details>

<details>
<summary>Why can’t I find a client, project, or previous conversation?</summary>

Check that the client runs on its own and that you’re signed in. Click Refresh (刷新). If a project is missing, use Choose directory (选择目录). Conversations are filtered by project or working directory. Some ACP clients only support new sessions.

For custom installations, set the relevant environment variables and fully quit and restart the app.

| Variable | Purpose |
| --- | --- |
| `MSGAGENTBRIDGE_CODEX` | Absolute path to the Codex executable |
| `MSGAGENTBRIDGE_WORKBUDDY` | Absolute path to the WorkBuddy desktop executable, such as `D:\Program Files\WorkBuddyAI\WorkBuddyAI.exe`. Requires the bundled CLI and either bundled or system Node.js. |
| `MSGAGENTBRIDGE_ACP` | Absolute path to a custom ACP client executable |
| `MSGAGENTBRIDGE_ACP_ARGS` | Arguments for the custom ACP client as a JSON array of strings, such as `["--acp"]` |
| `MSGBRIDGE_WXWORK_FILES` | WeCom data root. The default location is `WXWork` under Documents. |

</details>

## Local development

Install the .NET 10 SDK and run these commands from the repository root.

```sh
dotnet restore MsgAgentBridge.slnx
dotnet test MsgAgentBridge.slnx
dotnet run --project src/MsgAgentBridge
```

With Python 3 and the Codex CLI installed, run `python tests/loopback.py` to test new and resumed conversations, image handling, and failed requests against a local mock service with isolated configuration. Selection tests use synthetic images and require no chat screenshots.

- [Capture](src/MsgAgentBridge/Capture) detects toolbars and imports messages and images.
- [Routing](src/MsgAgentBridge/Routing) discovers clients, formats tasks and quoted messages, and handles manual copying.
- [Codex](src/MsgAgentBridge/Codex) and [Acp](src/MsgAgentBridge/Acp) handle projects, conversations, and delivery.
- [Presentation](src/MsgAgentBridge/Presentation) contains Avalonia windows and view models.

When [reporting a compatibility issue](https://github.com/AtomUICommunity/MsgAgentBridge/issues), include your operating system, WeChat or WeCom version, display scaling, and steps to reproduce. Use fictional messages and omit real chats, account details, and access tokens.

## Acknowledgments

Thank you to the authors, maintainers, and contributors of the projects that make MsgAgentBridge possible.

| Project | How MsgAgentBridge uses it |
| --- | --- |
| [.NET](https://github.com/dotnet/runtime) · [Avalonia](https://github.com/AvaloniaUI/Avalonia) | Runtime, cross-platform windows, system tray, and clipboard |
| [AtomUI](https://github.com/AtomUI/AtomUI) · [Ant Design](https://github.com/ant-design/ant-design) | Desktop controls and the Ant Design theme provided by AtomUI |
| [.NET Community Toolkit](https://github.com/CommunityToolkit/dotnet) | MVVM bindings for previews, destination selection, and delivery status |
| [UIAutomation-Interop](https://github.com/FlaUI/UIAutomation-Interop) · [pyatspi2](https://github.com/GNOME/pyatspi2) | Windows and Linux accessibility APIs for locating the multi-select toolbar |
| [SkiaSharp](https://github.com/mono/SkiaSharp) | Clipboard image decoding, cropping selected images, and preparing images for text recognition |
| [Codex](https://github.com/openai/codex) · [Agent Client Protocol](https://github.com/agentclientprotocol/agent-client-protocol) | Connecting to local agents and starting or resuming conversations through Codex app-server and ACP |
| [Velopack](https://github.com/velopack/velopack) | Installers, portable packages, and updates from GitHub Releases |
| [xUnit.net](https://github.com/xunit/xunit) · [VSTest](https://github.com/microsoft/vstest) | Tests for chat imports, image matching, routing, and updates |

## License

The original code of MsgAgentBridge is source-available under the [MIT + NO CLAUDE License (MITNC-1.0)](LICENSE). Section 2 excludes Anthropic and other specified parties. See the license for the full terms of use, modification and redistribution. Third-party dependencies retain their own licenses. Release packages include the license supplied by AtomUI in `AtomUI-LICENSE.txt`.
