using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;
using static Windows.Win32.UI.Accessibility.UIA_CONTROLTYPE_ID;
using MsgAgentBridge.Capture.Models;

namespace MsgAgentBridge.Capture.Services;

/// <summary>只查询前台微信或企业微信的多选按钮组合。没有同组复制按钮时不模拟按键，不读剪贴板。</summary>
[SupportedOSPlatform("windows")]
internal static unsafe class WindowsSelection
{
    /// <summary>获取客户区大小，不包含系统边框。</summary>
    /// <param name="handle">已确认属于目标进程的窗口。</param>
    /// <param name="rect">屏幕像素坐标。</param>
    /// <returns>是否获得有效坐标。</returns>
    [DllImport("user32.dll")]
    private static extern bool GetClientRect(nint handle, out RECT rect);

    /// <summary>把客户区左上角转换为物理屏幕坐标，支持负坐标副屏。</summary>
    /// <param name="handle">已确认的窗口。</param>
    /// <param name="point">客户区原点，成功时更新为屏幕坐标。</param>
    /// <returns>窗口仍有效时为真。</returns>
    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint handle, ref System.Drawing.Point point);

    /// <summary>取得窗口当前 DPI，跨屏移动时用于重新计算按钮间距。</summary>
    /// <param name="handle">目标窗口句柄。</param>
    /// <returns>窗口每英寸像素数。</returns>
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint handle);

    /// <summary>筛选微信和企业微信前台窗口，仅作为多选状态检测的前提。</summary>
    /// <returns>客户区范围，切出客户端或窗口过小时为空。</returns>
    internal static ChatWindow? Foreground()
    {
        var handle = GetForegroundWindow();
        var origin = new System.Drawing.Point();
        if (handle == 0 || !GetClientRect(handle, out var rect) || !ClientToScreen(handle, ref origin)) return null;
        GetWindowThreadProcessId(handle, out var pid);
        using var source = Process.GetProcessById((int)pid);
        var name = source.ProcessName.ToLowerInvariant();
        if (name is not ("wechat" or "weixin" or "wxwork" or "wecom")) return null;
        var scale = Math.Max(96, GetDpiForWindow(handle)) / 96d;
        if (rect.right < 340 * scale || rect.bottom < 280 * scale) return null;
        return new(handle, origin.X, origin.Y, rect.right, rect.bottom, scale, name is "wxwork" or "wecom");
    }

    /// <summary>获取当前前台窗口句柄，切换应用时立即放弃识别。</summary>
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    /// <summary>取得窗口所属进程，用于检查复制来源是否仍是目标微信客户端。</summary>
    /// <param name="window">原生窗口句柄。</param>
    /// <param name="pid">接收进程号。</param>
    /// <returns>窗口线程号。</returns>
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint pid);

    /// <summary>读取系统剪贴板序号，只用于主动复制后的新鲜度检查。</summary>
    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    /// <summary>返回拥有当前剪贴板数据的窗口，未知来源时为零。</summary>
    [DllImport("user32.dll")]
    private static extern nint GetClipboardOwner();

    /// <summary>仅按按钮类型和确切的工具栏名称匹配，避免读取消息控件或枚举文本。</summary>
    /// <param name="session">当前工作线程创建的 UIA 客户端。</param>
    /// <param name="parent">搜索的窗口或已确认的按钮父容器。</param>
    /// <param name="scope">同组按钮必须是直接子级。</param>
    /// <param name="label">精确的无障碍名称。</param>
    /// <returns>可见且可用的按钮；不明确则为空。</returns>
    [SupportedOSPlatform("windows10.0.19041")]
    private static IUIAutomationElement* Button(AutomationSession session, IUIAutomationElement* parent, TreeScope scope, string label)
    {
        var condition = session.Own(session.Client->CreateAndCondition(session.Type(UIA_ButtonControlTypeId), session.Named(label)));
        var found = session.Own(parent->FindAll(scope, condition));
        if (found->Length != 1) return null;
        var button = session.Own(found->GetElement(0));
        return !button->CurrentIsOffscreen && button->CurrentIsEnabled ? button : null;
    }

    /// <summary>识别前台多选工具栏。主动复制时在同一次调用内重新定位并核对来源窗口。</summary>
    /// <param name="expected">用户点击之前看到的锚点；空值时只探测。</param>
    /// <param name="stamp">只有原生复制明确成功才返回非零的新剪贴板序号。</param>
    /// <param name="token">取消后禁止调用原生复制或继续等待剪贴板。</param>
    /// <returns>匹配的按钮坐标；不支持的客户端返回空。</returns>
    [SupportedOSPlatform("windows10.0.19041")]
    internal static Toolbar? Locate(Toolbar? expected, out uint stamp, CancellationToken token = default)
    {
        stamp = 0;
        var client = Foreground();
        if (client == null || expected != null && expected.Handle != client.Handle)
        {
            CaptureTrace.Step("copy", "miss", "no-client");
            return null;
        }
        var handle = client.Handle;
        GetWindowThreadProcessId(handle, out var pid);
        using var session = new AutomationSession();
        var window = session.Own(session.Client->ElementFromHandle((HWND)handle));
        // 定位允许标题由 Text/Custom 子控件承载。只有同组标准按钮能进入复制路径。
        var first = Button(session, window, TreeScope.TreeScope_Descendants, "逐条转发");
        var one = first != null ? first : session.Own(window->FindFirst(TreeScope.TreeScope_Descendants,
            session.Named("逐条转发")), true);
        if (one == null || one->CurrentIsOffscreen)
        {
            CaptureTrace.Step("copy", "miss", "no-forward-button");
            return null;
        }
        var group = first == null ? null : session.Parent(first);
        var merged = group == null ? null : Button(session, group, TreeScope.TreeScope_Children, "合并转发");
        var two = merged != null ? merged : session.Own(window->FindFirst(TreeScope.TreeScope_Descendants,
            session.Named("合并转发")), true);
        if (two == null || two->CurrentIsOffscreen)
        {
            CaptureTrace.Step("copy", "miss", "no-merge-button");
            return null;
        }
        var a = one->CurrentBoundingRectangle;
        var b = two->CurrentBoundingRectangle;
        double step = (b.left + b.right - a.left - a.right) / 2d;
        // 排除隐藏的控件、历史消息中恰好出现的同名文字以及其他菜单。
        // 拆成几段判断只为让诊断能指出是哪一类几何条件不成立，判定结果与原合并条件一致。
        if (a.right <= a.left || b.right <= b.left || a.bottom <= a.top || b.bottom <= b.top)
        {
            CaptureTrace.Step("copy", "miss", "geometry-empty");
            return null;
        }
        if (Math.Abs(a.top - b.top) > 12 * client.Scale || step < 40 * client.Scale || step > 125 * client.Scale)
        {
            CaptureTrace.Step("copy", "miss", "geometry-buttons");
            return null;
        }
        if (a.top < client.Top + client.Height / 2 || a.bottom > client.Top + client.Height ||
            a.left < client.Left || b.right > client.Left + client.Width)
        {
            CaptureTrace.Step("copy", "miss", "geometry-outside");
            return null;
        }
        if (GetForegroundWindow() != handle)
        {
            CaptureTrace.Step("copy", "miss", "focus-lost");
            return null;
        }
        int edge = (int)Math.Round((a.left + a.right) / 2d - step * (client.Work ? 0.75 : 0.5));
        int center = (a.top + a.bottom) / 2;
        if (a.bottom - a.top < 22 * client.Scale) center -= (int)(12 * client.Scale);
        var target = new Toolbar(edge, center, handle, merged == null) { Pitch = (int)Math.Round(step) };
        if (expected == null)
        {
            CaptureTrace.Step("copy", "probe", "hit");
            return target;
        }
        if (group == null || merged == null)
        {
            CaptureTrace.Step("copy", "miss", "no-button-group");
            return null;
        }
        var copy = Button(session, group, TreeScope.TreeScope_Children, "复制");
        // 定位阶段 UIA 超时也允许点击后重试。图标和标准控件须指向同一排按钮。
        if (copy == null)
        {
            CaptureTrace.Step("copy", "miss", "no-copy-button");
            return null;
        }
        if (Math.Abs(target.X - expected.X) > 20 * client.Scale ||
            Math.Abs(target.Y - expected.Y) > 25 * client.Scale || Math.Abs(target.Pitch - expected.Pitch) > 6 * client.Scale ||
            GetForegroundWindow() != handle || Math.Abs(copy->CurrentBoundingRectangle.top - a.top) > 40)
        {
            CaptureTrace.Step("copy", "miss", "toolbar-moved");
            return null;
        }
        var invoke = session.Pattern<IUIAutomationInvokePattern>(copy, UIA_PATTERN_ID.UIA_InvokePatternId);
        if (invoke == null)
        {
            CaptureTrace.Step("copy", "miss", "no-invoke-pattern");
            return null;
        }

        // 仅点击原生多选工具栏的复制。没有新数据、来源异常或剪贴板被覆盖均退回显式粘贴。
        var before = GetClipboardSequenceNumber();
        token.ThrowIfCancellationRequested();
        if (GetForegroundWindow() != handle)
        {
            CaptureTrace.Step("copy", "miss", "focus-lost");
            return null;
        }
        invoke->Invoke();
        bool changed = false;
        bool owned = false;
        for (var i = 0; i < 30; i++)
        {
            Thread.Sleep(40);
            token.ThrowIfCancellationRequested();
            var next = GetClipboardSequenceNumber();
            if (next == 0 || next == before) continue;
            changed = true;
            GetWindowThreadProcessId(GetClipboardOwner(), out var owner);
            owned = owner == pid && GetForegroundWindow() == handle;
            if (owned) stamp = next;
            break;
        }
        // 剪贴板没有新内容、或新内容不是客户端写的，都要在日志里区分开。
        CaptureTrace.Step("copy", stamp != 0 ? "hit" : "miss",
            stamp != 0 ? null : changed ? "clipboard-foreign" : "clipboard-unchanged");
        return target;
    }

    /// <summary>在实际读取前后检查剪贴板版本，拒绝并发覆盖。</summary>
    /// <param name="stamp">本次调用原生复制获得的序号。</param>
    /// <returns>序号仍与原生复制一致才可采用。</returns>
    internal static bool Unchanged(uint stamp) => stamp != 0 && GetClipboardSequenceNumber() == stamp;
}
