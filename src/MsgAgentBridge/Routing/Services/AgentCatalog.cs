using System.Diagnostics;
using System.Text.Json;
using MsgAgentBridge.Acp.Services;
using MsgAgentBridge.Codex.Services;
using MsgAgentBridge.Routing.Contracts;
using MsgAgentBridge.WorkBuddy.Services;

namespace MsgAgentBridge.Routing.Services;

/// <summary>从明确的命令及常用安装目录发现本地客户端。不自动安装包，不执行项目里的脚本。</summary>
internal static class AgentCatalog
{
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>按界面顺序组合原生、ACP 与手动交接入口，仅在选择后启动对应客户端。</summary>
    /// <param name="copy">仅由用户明确确认交接时调用的复制操作。</param>
    /// <returns>已发现的入口在前，未安装的适配器在后。</returns>
    internal static IReadOnlyList<IAgent> Create(Func<string, Task> copy)
    {
        var agents = new List<IAgent> { new CodexAgent() };
        // 独立 CLI 与桌面内置 ACP 各自登录、各自投递，任何失败均不切换通道重发。
        var data = Path.Join(Home, ".workbuddy-ai");
        var setup = new CodeBuddySetup(data, Path.Join(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "MsgAgentBridge", "tools", "codebuddy"), FindCodeBuddy);
        agents.Add(new WorkBuddyCliAgent(data, setup.Find(), setup));
        var bundled = WorkBuddyClient.Discover(Home, Binary("node"));
        if (bundled.IsAvailable) agents.Add(bundled);
        (string Name, string Command, string Arguments, string? Package)[] profiles =
        [
            ("Claude Code", "claude-agent-acp", "", "@agentclientprotocol/claude-agent-acp"),
            ("Cursor Agent", "cursor-agent", "acp", null),
            ("Gemini CLI", "gemini", "--acp", "@google/gemini-cli"),
            ("GitHub Copilot CLI", "copilot", "--acp --stdio", "@github/copilot"),
            ("OpenCode", "opencode", "acp", "opencode-ai"),
            ("Qwen Code", "qwen", "--acp", "@qwen-code/qwen-code"),
            ("Kimi CLI", "kimi", "acp", null),
            ("Cline", "cline", "--acp", "cline"),
            ("Kiro CLI", "kiro-cli", "acp", null),
            ("Goose", "goose", "acp", null),
            ("OpenClaw", "openclaw", "acp", "openclaw"),
            ("Augment Code", "auggie", "--acp", "@augmentcode/auggie"),
            ("JetBrains Junie", "junie", "--acp true", null),
            ("Qoder", "qoder", "--acp", null),
            ("Mistral Vibe", "vibe-acp", "", null),
            ("OpenHands", "openhands", "acp", null),
            ("Hermes Agent", "hermes", "acp", null),
            ("Grok", "grok", "agent stdio", null)
        ];
        foreach (var profile in profiles)
        {
            var launch = Resolve(profile.Command, profile.Package, profile.Arguments);
            if (profile.Command == "claude-agent-acp" && launch == null)
                launch = Resolve("claude-agent-acp", "@zed-industries/claude-agent-acp", "");
            if (profile.Command == "qoder" && launch == null) launch = Resolve("qodercli", null, "--acp");
            if (profile.Command == "cursor-agent" && launch == null) launch = Resolve("agent", null, "acp");
            agents.Add(new AcpAgent(profile.Name, launch, profile.Command));
        }
        // 自定义入口只接受用户环境变量指定的绝对路径。参数用 JSON 数组，禁止经 shell 展开。
        var custom = Environment.GetEnvironmentVariable("MSGAGENTBRIDGE_ACP");
        if (!string.IsNullOrWhiteSpace(custom) && Path.IsPathFullyQualified(custom) && File.Exists(custom))
        {
            agents.Add(new AcpAgent("自定义 ACP", () =>
            {
                var start = new ProcessStartInfo(custom);
                var options = Environment.GetEnvironmentVariable("MSGAGENTBRIDGE_ACP_ARGS") ?? "[]";
                foreach (var argument in JsonElement.Parse(options).EnumerateArray())
                    start.ArgumentList.Add(argument.GetString() ?? throw new JsonException("启动参数必须是字符串。"));
                return start;
            }, custom));
        }
        foreach (var (label, file) in new[] { ("Cursor","cursor"), ("VS Code","code"), ("Windsurf","windsurf"), ("Trae","trae") })
        {
            if (Editor(label, file) is { } path) agents.Add(new EditorHandoff(label, path, copy));
        }
        agents.Add(new EditorHandoff("其他客户端", null, copy));
        // 稳定排序保留已安装客户端的优先级。仅复制入口始终可用，排在所有未检测到的客户端之前。
        return agents.OrderByDescending(agent => agent.IsAvailable).ToArray();
    }

    /// <summary>仅搜索绝对安装路径，不把工作目录下的同名文件当作全局客户端。</summary>
    /// <returns>按 PATH 优先级排列的目录。</returns>
    private static IEnumerable<string> Directories()
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var item in path.Split(Path.PathSeparator))
        {
            var folder = item.Trim().Trim('"');
            if (Path.IsPathFullyQualified(folder)) yield return folder;
        }
        yield return Path.Combine(Home, ".local", "bin");
        yield return Path.Combine(Home, ".opencode", "bin");
        if (OperatingSystem.IsWindows())
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
        else
        {
            yield return "/opt/homebrew/bin";
            yield return "/usr/local/bin";
        }
    }

    /// <summary>重新扫描已有独立 CLI。桌面应用启动后 PATH 可能未更新，另查官方 Windows 原生安装目录。</summary>
    /// <returns>可重复启动的原生命令或官方 npm 包入口，未找到时为空。</returns>
    private static Func<ProcessStartInfo>? FindCodeBuddy()
    {
        var launch = Resolve("codebuddy", "@tencent-ai/codebuddy-code", "");
        if (launch != null || !OperatingSystem.IsWindows()) return launch;
        var exe = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "codebuddy", "bin", "codebuddy.exe");
        return File.Exists(exe) ? () => new ProcessStartInfo(exe) : null;
    }

    /// <summary>检查本地原生可执行文件，不运行探测命令。</summary>
    /// <param name="command">固定的不带扩展名的命令名。</param>
    /// <returns>存在的绝对路径，未发现时为空。</returns>
    private static string? Binary(string command) => Directories()
        .Select(path => Path.Combine(path, OperatingSystem.IsWindows() ? command + ".exe" : command))
        .FirstOrDefault(File.Exists);

    /// <summary>Windows 的 npm 包可能只有 cmd 包装器，直接读取已安装的 bin 映射并用 Node 启动。</summary>
    /// <param name="command">固定入口名。</param>
    /// <param name="package">允许解析的官方包名；非 npm 程序为空。</param>
    /// <param name="arguments">配置表内的固定参数，不包含任何用户输入。</param>
    /// <returns>可重复创建独立进程配置的函数，缺失时为空。</returns>
    private static Func<ProcessStartInfo>? Resolve(string command, string? package, string arguments)
    {
        if (Binary(command) is { } exe) return () => new ProcessStartInfo(exe, arguments);
        if (!OperatingSystem.IsWindows() || package == null || Binary("node") is not { } node) return null;
        foreach (var path in Directories())
        {
            if (!File.Exists(Path.Combine(path, command + ".cmd"))) continue;
            var dir = Path.GetFullPath(Path.Combine(path, "node_modules", package));
            var manifest = Path.Combine(dir, "package.json");
            if (!File.Exists(manifest)) continue;
            try
            {
                using var info = JsonDocument.Parse(File.ReadAllBytes(manifest));
                if (!info.RootElement.TryGetProperty("bin", out var bin)) continue;
                if (bin.ValueKind == JsonValueKind.Object && !bin.TryGetProperty(command, out bin)) continue;
                if (bin.ValueKind != JsonValueKind.String || bin.GetString() is not { } entry) continue;
                var script = Path.GetFullPath(entry, dir);
                if (!script.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(script)) continue;
                return () =>
                {
                    var start = new ProcessStartInfo(node);
                    start.ArgumentList.Add(script);
                    foreach (var arg in arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries)) start.ArgumentList.Add(arg);
                    return start;
                };
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                // 跳过已损坏的单个适配器，保留其他客户端入口。
            }
        }
        return null;
    }

    /// <summary>识别编辑器本体，支持 Windows 常见 bin 目录布局及 Unix 命令入口。</summary>
    /// <param name="label">应用显示名称。</param>
    /// <param name="file">编辑器命令名称。</param>
    /// <returns>用于显式打开项目的二进制路径，未安装时为空。</returns>
    private static string? Editor(string label, string file)
    {
        if (!OperatingSystem.IsWindows()) return Binary(file);
        foreach (var folder in Directories())
        {
            if (!File.Exists(Path.Combine(folder, file + ".cmd"))) continue;
            foreach (var relative in new[] { "..", "../../.." })
            {
                var path = Path.GetFullPath(Path.Combine(folder, relative, file + ".exe"));
                if (File.Exists(path)) return path;
            }
        }
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", label == "VS Code" ? "Microsoft VS Code" : label, file + ".exe");
        return File.Exists(local) ? local : null;
    }
}
