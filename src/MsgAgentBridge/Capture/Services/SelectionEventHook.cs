using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace MsgAgentBridge.Capture.Services;

/// <summary>仅在已识别的多选工具栏存续期间接收目标进程的选中项变化。不注入客户端，不查询事件正文。</summary>
[SupportedOSPlatform("windows")]
internal sealed class SelectionEventHook : IDisposable
{
    private delegate void Notification(nint hook, uint kind, nint hwnd, int objectId, int childId, uint thread, uint time);

    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(uint first, uint last, nint module, Notification callback,
        uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(nint hook);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    private readonly Notification callback;
    private nint registration;
    private int revision;

    /// <summary>当前可见多选工具栏所绑定的聊天窗口。</summary>
    internal nint Window { get; }

    /// <summary>最近一次选中变化的控件标识，只供用户点击后定位选区。不会保存消息内容。</summary>
    internal (nint Handle, int Object, int Child) Last { get; private set; }

    /// <summary>用于发现提取期间的改选和取消。</summary>
    internal int Revision => Volatile.Read(ref revision);

    /// <summary>在桌面线程安装进程外钩子，覆盖列表选区和复选框状态变化。</summary>
    /// <param name="window">已经确认的前台微信客户端。</param>
    internal SelectionEventHook(nint window)
    {
        Window = window;
        callback = OnChange;
        GetWindowThreadProcessId(window, out uint process);
        if (window != 0 && process != 0)
            registration = SetWinEventHook(0x8006, 0x800a, 0, callback, process, 0, 0);
    }

    /// <summary>仅记录选中事件的对象标识。无选区事件的自绘窗口不会凭空提供勾选内容。</summary>
    private void OnChange(nint hook, uint kind, nint hwnd, int objectId, int childId, uint thread, uint time)
    {
        if (registration != hook || hwnd == 0 || GetAncestor(hwnd, 2) != Window) return;
        // 状态事件也包括悬停、焦点等变化，只作为命中提示，不能据此认定改选。
        if (kind == 0x800a)
        {
            if (Last.Handle == 0 && childId > 0) Last = (hwnd, objectId, childId);
            return;
        }
        Last = (hwnd, objectId, childId);
        Interlocked.Increment(ref revision);
    }

    /// <summary>退出多选或切换窗口时在原线程解除订阅。</summary>
    public void Dispose()
    {
        if (registration != 0) UnhookWinEvent(registration);
        registration = 0;
        Last = default;
        GC.KeepAlive(callback);
    }
}
