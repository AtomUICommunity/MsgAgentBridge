using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;
using MsgAgentBridge.Acp.Services;

namespace MsgAgentBridge.WorkBuddy.Services;

/// <summary>定位 WorkBuddy 桌面安装包中的 ACP 入口，复用对应版本的运行时与用户目录。</summary>
internal static class WorkBuddyClient
{
    /// <summary>优先检查用户指定的桌面程序，再检查系统注册和标准安装目录。扫描时不启动客户端。</summary>
    /// <param name="home">当前用户的主目录，供定位桌面数据和运行时使用。</param>
    /// <param name="node">未随应用安装 Node 时可用的系统 Node 绝对路径。</param>
    /// <returns>匹配到的 ACP 入口，缺少组件时保留带安装提示的选项。</returns>
    internal static AcpAgent Discover(string home, string? node)
    {
        var configured = Environment.GetEnvironmentVariable("MSGAGENTBRIDGE_WORKBUDDY")?.Trim().Trim('"');
        IEnumerable<string> paths = string.IsNullOrWhiteSpace(configured) ? Candidates(home) : [configured];
        foreach (var path in paths)
        {
            if (FromDesktop(path, home, node) is { } agent) return agent;
        }
        return new AcpAgent("WorkBuddy", null, "WorkBuddy 桌面版内置 CLI 或 Node.js");
    }

    /// <summary>验证桌面版的启动脚本、产品配置与 Node，避免把 Electron 主程序误当作标准输入输出客户端。</summary>
    /// <param name="path">WorkBuddy 或 WorkBuddy AI 的可执行文件绝对路径。</param>
    /// <param name="home">当前用户主目录，两种发行版使用不同数据目录。</param>
    /// <param name="node">系统 Node 备用路径，未安装时为空。</param>
    /// <returns>组件完整时返回按需启动的适配器，否则为空。</returns>
    internal static AcpAgent? FromDesktop(string path, string home, string? node)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) return null;
        var name = Path.GetFileNameWithoutExtension(path).Replace(" ", "");
        var ai = name.Equals("WorkBuddyAI", StringComparison.OrdinalIgnoreCase);
        if (!ai && !name.Equals("WorkBuddy", StringComparison.OrdinalIgnoreCase)) return null;

        var root = Path.GetDirectoryName(path)!;
        var resources = OperatingSystem.IsMacOS() ? Path.Join(root, "..", "Resources") : Path.Join(root, "resources");
        var cli = Path.Join(resources, "app.asar.unpacked", "cli");
        var script = Path.Join(cli, "bin", "codebuddy");
        var product = Path.Join(cli, "product.json");
        var data = Path.Join(home, ai ? ".workbuddy-ai" : ".workbuddy");
        if (!File.Exists(script) || !File.Exists(product)) return null;
        var runtime = BundledNode(data) ?? node;
        if (runtime == null || !Path.IsPathFullyQualified(runtime) || !File.Exists(runtime)) return null;
        var lite = !File.Exists(Path.Join(cli, "dist", "codebuddy.js")) &&
            !File.Exists(Path.Join(cli, "dist", "codebuddy-headless.js"));
        if (lite && !File.Exists(Path.Join(cli, "dist", "codebuddy-lite-wb.mjs"))) return null;

        return new AcpAgent("WorkBuddy", () => Start(runtime, script, product, data, lite), script)
        {
            LocalSessions = new WorkBuddySessions(Path.Join(data, "projects")).Read,
            HasStartupBanner = lite,
            AllowStringIds = true,
            SetupTimeout = TimeSpan.FromSeconds(30)
        };
    }

    /// <summary>完整版直接在标准流上运行 ACP。只有精简包需要同时启动受密码保护的回环服务。</summary>
    private static ProcessStartInfo Start(string runtime, string script, string product, string data, bool lite)
    {
        var start = new ProcessStartInfo(runtime) { ArgumentList = { script } };
        start.Environment["ACC_PRODUCT_CONFIG_PATH"] = product;
        start.Environment["WORKBUDDY_CONFIG_DIR"] = data;
        if (lite)
        {
            start.Environment["CODEBUDDY_FORCE_LITE_WB_BUNDLE"] = "1";
            foreach (var arg in new[] { "--serve", "--acp", "--host", "127.0.0.1", "--auth", "password" })
                start.ArgumentList.Add(arg);
        }
        else
        {
            start.Environment.Remove("CODEBUDDY_FORCE_LITE_WB_BUNDLE");
            start.ArgumentList.Add("--acp");
        }
        return start;
    }

    /// <summary>仅读取客户端选定的 Node 版本号，不将版本标记解释为相对路径或命令。</summary>
    /// <param name="data">对应桌面发行版的用户数据目录。</param>
    /// <returns>当前运行时的绝对路径，标记损坏或版本已移除时返回空。</returns>
    private static string? BundledNode(string data)
    {
        var versions = Path.Join(data, "binaries", "node", "versions");
        try
        {
            var marker = new FileInfo(Path.Join(versions, "current"));
            if (!marker.Exists || marker.Length > 128) return null;
            var version = File.ReadAllText(marker.FullName).Trim();
            if (version.Length == 0 || !char.IsAsciiDigit(version[0]) ||
                version.Any(c => !char.IsAsciiDigit(c) && c is not ('.' or '-'))) return null;
            var file = Path.Join(versions, version, OperatingSystem.IsWindows() ? "node.exe" : "bin/node");
            return File.Exists(file) ? file : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>按系统枚举桌面安装候选，优先使用用户已注册的协议对应的安装位置。</summary>
    /// <param name="home">用于检查用户级应用目录的绝对路径。</param>
    /// <returns>仅用于核对固定安装布局的可执行文件路径。</returns>
    private static IEnumerable<string> Candidates(string home)
    {
        if (OperatingSystem.IsWindows())
        {
            foreach (var scheme in new[] { "workbuddy-ai", "workbuddy", "buddy-app" })
                if (Registered(scheme) is { } path) yield return path;
            foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                         Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs") })
                foreach (var name in new[] { "WorkBuddyAI", "WorkBuddy" })
                    yield return Path.Join(root, name, name + ".exe");
        }
        else if (OperatingSystem.IsMacOS())
        {
            foreach (var root in new[] { "/Applications", Path.Join(home, "Applications") })
                foreach (var name in new[] { "WorkBuddy AI", "WorkBuddy" })
                    yield return Path.Join(root, name + ".app", "Contents/MacOS", name);
        }
    }

    /// <summary>提取协议注册中带引号的程序路径，丢弃附带的所有参数，不执行注册表命令。</summary>
    /// <param name="scheme">客户端使用的固定协议名。</param>
    /// <returns>桌面程序路径，未注册或无法读取时为空。</returns>
    [SupportedOSPlatform("windows")]
    private static string? Registered(string scheme)
    {
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey($@"{scheme}\shell\open\command");
            return key?.GetValue(null) is string command && command.StartsWith('"') &&
                command.IndexOf('"', 1) is > 1 and var end ? command[1..end] : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }
}
