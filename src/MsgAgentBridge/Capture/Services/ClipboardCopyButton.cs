using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MsgAgentBridge.Capture.Models;

namespace MsgAgentBridge.Capture.Services;

/// <summary>
/// 按坐标点一下客户端多选工具栏上的「复制」。
/// <para>
/// 微信 4.x 的工具栏是自绘的，UIA 树里只有两个元素，<c>Ctrl+C</c> 也不响应，
/// 唯一能拿到整批勾选的通道就是这枚按钮。位置来自图标轮廓匹配
/// （<see cref="ToolbarIcons"/> 已验证逐条转发、合并转发、复制三枚图标的形状），
/// 不是猜的偏移量。
/// </para>
/// <para>
/// 点错一格就会落到相邻的「收藏」「保存」「删除」上，所以每次点击前都重新测一遍几何：
/// 与用户点击时看到的锚点对不上就放弃，绝不带着旧坐标硬点。
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ClipboardCopyButton
{
    /// <summary>「复制」在按钮组里的序号：逐条转发、合并转发、复制。</summary>
    private const int CopyIndex = 2;

    /// <summary>等待客户端写剪贴板的轮询次数。</summary>
    private const int PollCount = 40;

    /// <summary>每次轮询间隔，总等待上限约一秒。</summary>
    private const int PollDelay = 25;

    private const uint InputMouse = 0;
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint Data;
        public uint Flags;
        public uint Time;
        public nint Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public MouseInput Mouse;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, [In] Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out System.Drawing.Point point);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint pid);

    /// <summary>点一次「复制」并把剪贴板文本读回来。</summary>
    /// <param name="client">已经确认在前台的目标客户端窗口。</param>
    /// <param name="anchor">检测阶段看到的工具栏锚点，用于确认按钮组没有移位。</param>
    /// <param name="token">用户取消后不再等待剪贴板。</param>
    /// <returns>客户端本次复制的原文和可选图片。来源或剪贴板序号发生变化时整体放弃。</returns>
    internal static (string Text, byte[]? Image)? Press(ChatWindow client, Toolbar anchor, CancellationToken token)
    {
        if (client.Handle == 0 || anchor.Handle != client.Handle || anchor.Pitch <= 0)
        {
            CaptureTrace.Step("copy-button", "miss", "no-anchor");
            return null;
        }
        if (GetForegroundWindow() != client.Handle)
        {
            CaptureTrace.Step("copy-button", "miss", "focus-lost");
            return null;
        }
        // 点击前必须重测：锚点是检测阶段算的，中间用户可能滚动、缩放或换了窗口位置。
        var fresh = WindowsToolbarBand.Locate(client);
        if (fresh == null || fresh.Handle != client.Handle || fresh.Pitch <= 0 ||
            Math.Abs(fresh.X - anchor.X) > 20 * client.Scale || Math.Abs(fresh.Y - anchor.Y) > 25 * client.Scale ||
            Math.Abs(fresh.Pitch - anchor.Pitch) > 6 * client.Scale)
        {
            CaptureTrace.Step("copy-button", "miss", fresh == null ? "no-toolbar" : "toolbar-moved");
            return null;
        }
        int x = fresh.X + (int)Math.Round((CopyIndex + 0.5) * fresh.Pitch);
        int y = fresh.Y;
        // 按钮中心必须落在客户区下半部：跑出这个范围说明几何已经不成立，宁可放弃也不乱点。
        if (x < client.Left + fresh.Pitch || x > client.Left + client.Width - fresh.Pitch ||
            y < client.Top + client.Height / 2 || y > client.Top + client.Height)
        {
            CaptureTrace.Step("copy-button", "miss", "outside-client");
            return null;
        }
        GetWindowThreadProcessId(client.Handle, out var pid);
        var before = ClipboardReader.Sequence();
        token.ThrowIfCancellationRequested();
        GetCursorPos(out var origin);
        try
        {
            if (!SetCursorPos(x, y))
            {
                CaptureTrace.Step("copy-button", "miss", "cursor");
                return null;
            }
            // 按下与抬起一起发，避免中途取消把鼠标留在按下状态。
            Input[] events =
            [
                new() { Type = InputMouse, Mouse = new() { Flags = MouseLeftDown } },
                new() { Type = InputMouse, Mouse = new() { Flags = MouseLeftUp } }
            ];
            if (SendInput((uint)events.Length, events, Marshal.SizeOf<Input>()) != events.Length)
            {
                CaptureTrace.Step("copy-button", "miss", "input");
                return null;
            }
        }
        finally
        {
            // 光标位置是用户的东西，点完立刻还原。
            SetCursorPos(origin.X, origin.Y);
        }
        for (var i = 0; i < PollCount; i++)
        {
            Thread.Sleep(PollDelay);
            token.ThrowIfCancellationRequested();
            var stamp = ClipboardReader.Sequence();
            if (stamp == 0 || stamp == before) continue;
            // 剪贴板必须由目标客户端写入，否则可能是别的程序顺手改了内容。
            if (ClipboardReader.OwnerProcessId() != (int)pid)
            {
                CaptureTrace.Step("copy-button", "miss", "clipboard-foreign");
                return null;
            }
            var text = ClipboardReader.ReadText() ?? string.Empty;
            byte[]? picture = null;
            if (string.IsNullOrWhiteSpace(text) || text.Contains("[图片]", StringComparison.Ordinal))
                picture = ClipboardReader.ReadImage(stamp, (int)pid);
            if (GetForegroundWindow() != client.Handle || ClipboardReader.OwnerProcessId() != (int)pid || ClipboardReader.Sequence() != stamp) return null;
            if (string.IsNullOrWhiteSpace(text) && picture == null) return null;
            CaptureTrace.Step("copy-button", "hit", $"chars={text.Length} image={picture != null}");
            return (text, picture);
        }
        CaptureTrace.Step("copy-button", "miss", "clipboard-unchanged");
        return null;
    }
}
