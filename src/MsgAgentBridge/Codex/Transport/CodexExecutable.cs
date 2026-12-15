using System.Runtime.Versioning;
using Microsoft.Win32;

namespace MsgAgentBridge.Codex.Transport;

/// <summary>从桌面客户端安装记录和用户明确配置的路径发现 CLI，不依赖启动终端追加的 PATH。</summary>
internal static class CodexExecutable
{
    /// <summary>复用实际启动时的路径规则做安装检测，缺失或配置无效时仍允许选择其他客户端。</summary>
    /// <returns>找到 CLI 文件时为真，不启动进程或检查账号。</returns>
    internal static bool IsInstalled()
    {
        try
        {
            _ = Resolve();
            return true;
        }
        catch (InvalidOperationException)
        {
            // 保留手动选择入口，实际使用时由 Resolve 提供具体的路径错误。
            return false;
        }
    }

    /// <summary>优先使用明确指定的二进制，其次使用桌面版附带的 CLI，最后查找常规安装。</summary>
    /// <returns>当前用户可执行的 Codex 绝对路径。</returns>
    /// <exception cref="InvalidOperationException">指定文件不存在，或无法定位 CLI。</exception>
    internal static string Resolve()
    {
        var configured = Environment.GetEnvironmentVariable("MSGAGENTBRIDGE_CODEX")?.Trim().Trim('"');
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (Path.IsPathFullyQualified(configured) && File.Exists(configured)) return configured;
            throw new InvalidOperationException("MSGAGENTBRIDGE_CODEX 指定的可执行文件不存在，请核对绝对路径。");
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows() && InstalledPackage() is { } package) return package;
        string[] defaults = OperatingSystem.IsWindows()
            ? [Path.Combine(home, ".codex", "bin")]
            : ["/Applications/Codex.app/Contents/Resources", Path.Combine(home, "Applications/Codex.app/Contents/Resources"),
                "/opt/homebrew/bin", "/usr/local/bin", Path.Combine(home, ".local/bin")];
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in defaults.Concat(path.Split(Path.PathSeparator)).Select(s => s.Trim().Trim('"')))
        {
            // 不解析相对路径和当前工作目录下的同名脚本。
            if (!Path.IsPathFullyQualified(dir)) continue;
            var file = Path.Combine(dir, OperatingSystem.IsWindows() ? "codex.exe" : "codex");
            if (File.Exists(file)) return file;
        }
        throw new InvalidOperationException("未找到 Codex。请安装桌面版或将 MSGAGENTBRIDGE_CODEX 设为 CLI 的绝对路径。");
    }

    /// <summary>读取当前用户的 MSIX 包安装目录，按版本降序选择 OpenAI.Codex 正式包，排除其他运行时包。</summary>
    /// <returns>安装包内的 CLI；注册表不可用时返回空并继续常规查找。</returns>
    [SupportedOSPlatform("windows")]
    private static string? InstalledPackage()
    {
        try
        {
            const string key = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
            using var packages = Registry.CurrentUser.OpenSubKey(key);
            if (packages == null) return null;
            var candidates = packages.GetSubKeyNames()
                .Where(n => n.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase)
                         && n.EndsWith("__2p2nqsd0c76g0", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(n => Version.TryParse(n.Split('_')[1], out var version) ? version : null);
            foreach (var name in candidates)
            {
                using var package = packages.OpenSubKey(name);
                if (package?.GetValue("PackageRootFolder") is not string root || !Path.IsPathFullyQualified(root)
                    || !Path.GetFileName(root).Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                var exe = Path.Combine(root, "app", "resources", "codex.exe");
                if (File.Exists(exe)) return exe;
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // 受限桌面环境可能拒绝查询 MSIX，仍可使用已配置的系统 PATH。
        }
        return null;
    }
}
