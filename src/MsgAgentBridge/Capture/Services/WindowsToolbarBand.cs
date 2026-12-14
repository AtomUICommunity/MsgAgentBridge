using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MsgAgentBridge.Capture.Models;

namespace MsgAgentBridge.Capture.Services;

/// <summary>匹配自绘工具栏，点击后提供勾选列和行的局部读取。原始窗口缓冲在本次检查后清空。</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsToolbarBand
{
    /// <summary>获取指定前台应用客户区的设备上下文。调用方必须提供非零句柄。</summary>
    /// <param name="window">已确认的客户端窗口。</param>
    /// <returns>本次读取所用的设备上下文，零表示不可用。</returns>
    [DllImport("user32.dll")]
    private static extern nint GetDC(nint window);

    /// <summary>结束本次窗口设备访问。</summary>
    /// <param name="window">原始窗口。</param>
    /// <param name="dc">GetDC 返回的设备上下文。</param>
    /// <returns>非零表示释放成功。</returns>
    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint window, nint dc);

    /// <summary>为局部像素分析分配兼容内存设备。</summary>
    /// <param name="dc">窗口设备上下文。</param>
    /// <returns>可由 DeleteDC 释放的句柄。</returns>
    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint dc);

    /// <summary>分配从上到下排列的 32 位临时像素缓冲。</summary>
    /// <param name="dc">目标设备上下文。</param>
    /// <param name="header">BITMAPINFOHEADER 的十个双字。</param>
    /// <param name="usage">零表示直接 RGB 颜色。</param>
    /// <param name="bits">成功后指向局部像素。</param>
    /// <param name="section">零表示使用匿名内存。</param>
    /// <param name="offset">匿名内存偏移为零。</param>
    /// <returns>局部位图的句柄。</returns>
    [DllImport("gdi32.dll")]
    private static extern nint CreateDIBSection(nint dc, int[] header, uint usage, out nint bits, nint section, uint offset);

    /// <summary>将局部缓冲绑定到内存设备或恢复旧绑定。</summary>
    /// <param name="dc">内存设备。</param>
    /// <param name="bitmap">临时或原有位图。</param>
    /// <returns>原先绑定的位图。</returns>
    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint dc, nint bitmap);

    /// <summary>复制已限定的工具栏或用户点击后指定的局部区域。</summary>
    /// <param name="dest">内存设备。</param>
    /// <param name="x">缓冲起始横坐标。</param>
    /// <param name="y">缓冲起始纵坐标。</param>
    /// <param name="width">条带宽度。</param>
    /// <param name="height">条带高度。</param>
    /// <param name="source">目标客户端的设备上下文。</param>
    /// <param name="sx">客户区起始横坐标。</param>
    /// <param name="sy">客户区起始纵坐标。</param>
    /// <param name="operation">仅使用 SRCCOPY，无其他合成操作。</param>
    /// <returns>成功才可处理内存缓冲。</returns>
    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(nint dest, int x, int y, int width, int height, nint source, int sx, int sy, uint operation);

    /// <summary>读取 DIB 前等待当前线程的 GDI 批处理完成。</summary>
    /// <returns>全部操作完成时返回真。</returns>
    [DllImport("gdi32.dll")]
    private static extern bool GdiFlush();

    /// <summary>释放已从内存设备解绑的临时位图。</summary>
    /// <param name="bitmap">本次创建的位图句柄。</param>
    /// <returns>非零表示释放成功。</returns>
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint bitmap);

    /// <summary>释放本次检查的兼容设备上下文。</summary>
    /// <param name="dc">内存设备句柄。</param>
    /// <returns>非零表示释放成功。</returns>
    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(nint dc);

    /// <summary>检测原生工具栏，不操作控件、不缓存任何像素。</summary>
    /// <param name="window">经过进程和前台状态校验的微信窗口。</param>
    /// <returns>图标组确认后的屏幕锚点，其他情况为空。</returns>
    internal static Toolbar? Locate(ChatWindow window)
    {
        if (window.Handle == 0) return null;
        // 副屏 DPI 和窗口实际绘制比例可能不同，给旧比例的工具栏留足识别范围。
        int top = window.Height - Math.Min(window.Height / 3, (int)Math.Ceiling(154 * Math.Max(1.5, window.Scale)));
        int height = window.Height - top - 18;
        int inset = Math.Min(32, window.Width / 20);
        int width = window.Width - 2 * inset;
        if (height < 20 || width < 200 || (long)width * height > 8_000_000) return null;
        var match = Read(window, inset, top, width, height,
            pixels => ToolbarIcons.MatchAcrossScreens(pixels, width, height, window.Scale, window.Work));
        return match == null ? null : match with
        {
            X = window.Left + inset + match.X, Y = window.Top + top + match.Y, Handle = window.Handle
        };
    }

    /// <summary>核实源窗口及工具栏未变化后读取勾选行。空引用表示已失去可信的来源。</summary>
    /// <param name="client">本次点击时的前台窗口。</param>
    /// <param name="bar">固定工具栏。</param>
    /// <returns>本页自上而下的勾选行。</returns>
    internal static IReadOnlyList<SelectedBubble>? ReadCheckedRows(ChatWindow client, Toolbar bar)
    {
        if (WindowsSelection.Foreground() != client || Locate(client) != bar) return null;
        // 窗口上边缘可能属于系统标题栏或独立子窗口，不能把该区域当作勾选列。
        int header = (int)Math.Round(bar.Pitch * (client.Work ? 0.78 : 0.6));
        var rows = SelectedRows.Extract(client, bar, rect => WindowsSelection.Foreground() == client
            ? ReadSelection(client, rect) : null, header);
        return WindowsSelection.Foreground() == client && Locate(client) == bar ? rows : null;
    }

    /// <summary>用户点击转发后按需检查勾选列和已确认的行，不返回整窗像素。</summary>
    /// <param name="window">刚刚复核的前台客户端。</param>
    /// <param name="rect">相对客户区的局部矩形。</param>
    /// <returns>指定区域的临时数据，调用方用完立即清空。</returns>
    private static int[]? ReadSelection(ChatWindow window, System.Drawing.Rectangle rect) =>
        Read(window, rect.X, rect.Y, rect.Width, rect.Height, pixels => pixels.ToArray());

    /// <summary>在指定窗口设备内分析受限矩形，防止越界访问桌面及其他窗口。</summary>
    /// <typeparam name="T">局部处理结果类型。</typeparam>
    /// <param name="window">窗口范围。</param>
    /// <param name="inset">相对窗口左边缘的偏移。</param>
    /// <param name="top">相对上边缘的偏移。</param>
    /// <param name="width">区域宽度。</param>
    /// <param name="height">区域高度。</param>
    /// <param name="inspect">内存释放前调用的处理函数。</param>
    /// <returns>处理结果；不可读取时为空。</returns>
    private static T? Read<T>(ChatWindow window, int inset, int top, int width, int height,
        Func<ReadOnlySpan<int>, T?> inspect) where T : class
    {
        if (window.Handle == 0 || inset < 0 || top < 0 || height <= 0 || width <= 0 ||
            inset + width > window.Width || top + height > window.Height || (long)width * height > 8_000_000) return null;
        var source = GetDC(window.Handle);
        if (source == 0) return null;
        nint dc = 0, bitmap = 0, original = 0;
        try
        {
            dc = CreateCompatibleDC(source);
            if (dc == 0) return null;
            // 负高度指定从上到下；第四个双字低半部为位面数，高半部为位深。
            int[] header = [40, width, -height, (32 << 16) | 1, 0, 0, 0, 0, 0, 0];
            bitmap = CreateDIBSection(dc, header, 0, out var bits, 0, 0);
            if (bitmap == 0 || bits == 0) return null;
            original = SelectObject(dc, bitmap);
            if (original == 0) return null;
            bool secondary = MonitorFromWindow(window.Handle, 2) != MonitorFromPoint(default, 1);

            // 直接分析匿名内存，避免产生任何托管像素副本；释放前覆盖。
            unsafe
            {
                var pixels = new Span<int>((void*)bits, width * height);
                try
                {
                    // 副屏窗口 DC 可能返回部分黑块，直接对同一客户区矩形使用虚拟桌面坐标。
                    if (secondary || !BitBlt(dc, 0, 0, width, height, source, inset, top, 0x00CC0020) || !GdiFlush() ||
                        pixels.IndexOfAnyExcept(0) < 0 || pixels.IndexOfAnyExcept(unchecked((int)0xff000000)) < 0)
                    {
                        if (!ReadVisible(window, dc, inset, top, width, height)) return null;
                    }
                    return inspect(pixels);
                }
                finally { pixels.Clear(); }
            }
        }
        finally
        {
            if (original != 0) SelectObject(dc, original);
            if (bitmap != 0) DeleteObject(bitmap);
            if (dc != 0) DeleteDC(dc);
            ReleaseDC(window.Handle, source);
        }
    }

    [DllImport("user32.dll")] private static extern nint WindowFromPoint(System.Drawing.Point point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flag);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(System.Drawing.Point point, uint flags);

    /// <summary>用虚拟桌面坐标读取相同的窗口局部。只在窗口拥有区域且其位置未改变时使用。</summary>
    private static bool ReadVisible(ChatWindow window, nint target, int left, int top, int width, int height)
    {
        int x = window.Left + left, y = window.Top + top;
        bool Owned(int dx, int dy) => GetAncestor(WindowFromPoint(new(x + dx, y + dy)), 2) == window.Handle;
        if (!Owned(width / 2, height / 2) || !Owned(2, 2) || !Owned(width - 3, 2) ||
            !Owned(2, height - 3) || !Owned(width - 3, height - 3)) return false;
        var desktop = GetDC(0);
        if (desktop == 0) return false;
        try
        {
            return BitBlt(target, 0, 0, width, height, desktop, x, y, 0x00cc0020) &&
                GdiFlush() && Owned(width / 2, height / 2);
        }
        finally { ReleaseDC(0, desktop); }
    }
}
