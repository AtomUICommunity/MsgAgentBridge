using System.Diagnostics;
using MsgAgentBridge.Capture.Models;

namespace MsgAgentBridge.Capture.Services;

/// <summary>按桌面平台查询转发按钮位置；平台不可访问时不猜测消息范围。</summary>
internal static class ToolbarProbe
{
    private static Task<Toolbar?>? detection;
    /// <summary>每次都重新确认工具栏。UIA 无响应时允许检查底部三个图标，过期匹配不能沿用。</summary>
    /// <returns>仅当窗口保持前台且本次发现转发工具栏时返回锚点。</returns>
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.19041")]
    private static async Task<Toolbar?> WindowsAnchorAsync()
    {
        var window = WindowsSelection.Foreground();
        if (window == null) return null;
        Toolbar? match = null;
        if (detection == null || detection.IsCompleted)
        {
            detection = Task.Run(() =>
            {
                try { return WindowsSelection.Locate(null, out _); }
                catch (Exception) { return null; } // 客户端自绘或没有提供无障碍接口。
            });
            // 同一时刻最多一次 UIA 调用；超时返回的旧结果直接丢弃。
            if (await Task.WhenAny(detection, Task.Delay(100)) == detection) match = await detection;
        }
        if (WindowsSelection.Foreground() != window) return null;
        match ??= WindowsToolbarBand.Locate(window);
        return match?.Handle == window.Handle && WindowsSelection.Foreground() == window ? match : null;
    }

    /// <summary>后台检测前台应用的多选工具栏。辅助程序只返回两个坐标，非 Windows 不访问剪贴板。</summary>
    /// <returns>可定位按钮组时返回屏幕坐标，否则为空。</returns>
    internal static async Task<Toolbar?> DetectAsync()
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) return await WindowsAnchorAsync();
        if (OperatingSystem.IsWindows()) return null;
        bool mac = OperatingSystem.IsMacOS();
        var script = Path.Combine(AppContext.BaseDirectory, "Capture", "Native", mac ? "toolbar.js" : "toolbar.py");
        var start = new ProcessStartInfo(mac ? "/usr/bin/osascript" : "/usr/bin/python3")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (mac)
        {
            start.ArgumentList.Add("-l");
            start.ArgumentList.Add("JavaScript");
        }
        start.ArgumentList.Add(script);
        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            var parts = (await process.StandardOutput.ReadToEndAsync(timeout.Token)).Trim().Split(',');
            return parts.Length == 2 && int.TryParse(parts[0], out var x) && int.TryParse(parts[1], out var y)
                ? new Toolbar(x, y) : null;
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            return null;
        }
    }
}
