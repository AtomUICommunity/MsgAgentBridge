using System.Diagnostics;

namespace MsgAgentBridge.WorkBuddy.Services;

/// <summary>使用 WorkBuddy AI 在 Windows 注册的页面链接重新进入会话，不读写桌面数据库或调用私有 IPC。</summary>
internal static class WorkBuddyDesktop
{
    /// <summary>按桌面主程序名区分已启动和首次启动。只查询本机进程，不检查命令行或窗口内容。</summary>
    /// <returns>已启动时需要先离开可能缓存旧消息的页面。</returns>
    internal static bool IsRunning()
    {
        var processes = Process.GetProcessesByName("WorkBuddyAI-app");
        foreach (var process in processes) process.Dispose();
        return processes.Length > 0;
    }

    /// <summary>已运行时先切到首页让旧会话页面卸载。首次启动直接交给目标路由，避免两个启动请求竞争。</summary>
    /// <param name="target">本次已完成会话的直达链接。</param>
    /// <param name="launch">主窗口的系统协议启动器。</param>
    /// <param name="running">启动导航前桌面程序是否已经运行。</param>
    /// <param name="token">取消后不再发起新的页面跳转。</param>
    /// <returns>系统是否接受打开请求。系统协议不提供页面渲染结果。</returns>
    internal static async Task<bool> OpenAsync(Uri target, Func<Uri, Task<bool>> launch, bool running,
        CancellationToken token)
    {
        var timeout = TimeSpan.FromSeconds(5);
        token.ThrowIfCancellationRequested();
        if (running)
        {
            if (!await launch(new Uri("workbuddy-ai://home")).WaitAsync(timeout, token)) return false;

            // 5.13.4 对当前路由直接复用消息列表。协议没有卸载回调，给首页留出一次切换的时间。
            await Task.Delay(TimeSpan.FromMilliseconds(1500), token);
        }
        token.ThrowIfCancellationRequested();
        return await launch(target).WaitAsync(timeout, token);
    }
}
