using Microsoft.Win32;
using System.Runtime.Versioning;

namespace MsgAgentBridge;

/// <summary>只为当前用户注册这份程序。启动项记录即为开关状态，无需另存配置。</summary>
internal sealed class WindowsStartup(string executable, Func<string?> read, Action<string?> write)
{
    internal const string TrayArgument = "--start-in-tray";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "MsgAgentBridge";
    private readonly string command = $"\"{executable}\" {TrayArgument}";

    internal bool Enabled => string.Equals(read(), command, StringComparison.OrdinalIgnoreCase);

    internal void SetEnabled(bool enabled)
    {
        // 便携版和安装版可能并存，退出或卸载其中一份不能删除另一份的启动项。
        if (enabled == Enabled) return;
        if (enabled && command.Length > 260)
            throw new IOException("启动路径过长。");
        write(enabled ? command : null);
    }

    [SupportedOSPlatform("windows")]
    internal static WindowsStartup? Current()
    {
        // Velopack 更新会替换 current 目录中的文件，启动路径保持不变。
        var exe = Environment.ProcessPath;
        if (exe == null || !Path.GetFileName(exe).Equals("MsgAgentBridge.exe", StringComparison.OrdinalIgnoreCase))
            return null;
        return new(exe, () =>
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) as string;
        }, value =>
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value == null) key.DeleteValue(ValueName, throwOnMissingValue: false);
            else key.SetValue(ValueName, value, RegistryValueKind.String);
        });
    }

    internal static void OnUninstall()
    {
        if (!OperatingSystem.IsWindows()) return;
        try { Current()?.SetEnabled(false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // 受管理设备可能禁止更改启动项，不阻塞卸载。
        }
    }
}
