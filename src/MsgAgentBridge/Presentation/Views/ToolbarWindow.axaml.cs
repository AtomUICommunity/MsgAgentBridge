using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MsgAgentBridge.Capture.Models;
using MsgAgentBridge.Capture.Services;
using MsgAgentBridge.Presentation.ViewModels;

namespace MsgAgentBridge.Presentation.Views;

/// <summary>独立悬浮窗口，只做定位和激活。默认在无法定位多选按钮时隐藏。</summary>
public partial class ToolbarWindow : Window
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(OperatingSystem.IsWindows() ? 350 : 900) };
    private Toolbar? anchor;
    private MainWindow main = null!;
    private MainViewModel vm = null!;
    private bool probing;
    private bool invoking;
    private CancellationTokenSource? capture;
#if WINDOWS
    private SelectionEventHook? selection;
#endif
    private readonly bool diagnostic = Environment.GetEnvironmentVariable("MSGAGENTBRIDGE_DIAGNOSTICS") == "1";

    /// <summary>初始化纯视图及探测定时器，不注册剪贴板监听。</summary>
    public ToolbarWindow()
    {
        InitializeComponent();
        timer.Tick += UpdatePosition;
        Closed += (_, _) => { timer.Stop(); capture?.Cancel(); ObserveSelection(null); };
    }

    /// <summary>在 UI 消息线程上绑定或解绑进程外事件。只有多选工具栏显示时才保留订阅。</summary>
    private void ObserveSelection(Toolbar? toolbar)
    {
#if WINDOWS
        if (selection?.Window == toolbar?.Handle) return;
        selection?.Dispose();
        selection = toolbar == null ? null : new SelectionEventHook(toolbar.Handle);
#endif
    }

    /// <summary>读取原有 Win32 扩展窗口样式，保留桌面框架设置。</summary>
    /// <param name="window">悬浮窗原生句柄。</param>
    /// <param name="index">扩展窗口样式索引。</param>
    /// <returns>当前样式位。</returns>
    [DllImport("user32.dll")]
    private static extern int GetWindowLongW(nint window, int index);

    /// <summary>点击时保持微信前台，防止焦点切换清空勾选范围。</summary>
    /// <param name="window">本应用悬浮窗句柄。</param>
    /// <param name="index">扩展样式索引。</param>
    /// <param name="style">追加禁止激活标记后的样式。</param>
    /// <returns>原窗口样式。</returns>
    [DllImport("user32.dll")]
    private static extern int SetWindowLongW(nint window, int index, int style);

    /// <summary>在原生窗口已创建后按虚拟桌面物理坐标定位，保留负坐标且不抢焦点。</summary>
    /// <param name="window">浮窗句柄。</param>
    /// <param name="order">置顶层级。</param>
    /// <param name="x">目标屏幕横坐标。</param>
    /// <param name="y">目标屏幕纵坐标。</param>
    /// <param name="width">保留原宽。</param>
    /// <param name="height">保留原高。</param>
    /// <param name="flags">保留大小且不激活。</param>
    /// <returns>系统是否接受定位请求。</returns>
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint order, int x, int y, int width, int height, uint flags);

    /// <summary>主窗口显示后开始位置探测，未授权时不尝试提取消息。</summary>
    /// <param name="owner">用户确认目标的主窗口。</param>
    /// <param name="model">控制启停和导入的视图模型。</param>
    internal void Attach(MainWindow owner, MainViewModel model)
    {
        main = owner;
        vm = model;
        DataContext = model;
        timer.Start();
    }

    /// <summary>在后台请求辅助功能坐标，跳过重叠探测，避免阻塞桌面线程。</summary>
    /// <param name="sender">UI 定时器。</param>
    /// <param name="e">本次定时事件。</param>
    private async void UpdatePosition(object? sender, EventArgs e)
    {
        if (probing || invoking) return;
        probing = true;
        try
        {
            var next = vm.Floating && !vm.Busy ? await Task.Run(ToolbarProbe.DetectAsync) : null;
            if (invoking || !timer.IsEnabled) return;
            if (diagnostic && anchor != next)
                Console.Error.WriteLine(next == null ? "overlay:hidden" : next.VisualOnly ? "overlay:visual" : "overlay:toolbar");
            anchor = next;
            if (next == null || !vm.Floating || vm.Busy) { ObserveSelection(null); Hide(); return; }
            ForwardButton.Classes.Set("dark", next.DarkBackground);
            var point = new PixelPoint(next.X, next.Y);
            var screen = Screens.ScreenFromPoint(point);
            var scale = screen?.Scaling ?? 1;
            var boundary = screen?.WorkingArea.X ?? int.MinValue;
            if (OperatingSystem.IsWindows())
            {
                var client = WindowsSelection.Foreground();
                if (client?.Handle != next.Handle) { ObserveSelection(null); Hide(); return; }
                ObserveSelection(next);
                boundary = Math.Max(boundary, client.Left);
            }
            var (x, y) = next.Place(scale, boundary);
            if (screen != null)
            {
                x = Math.Clamp(x, screen.WorkingArea.X, Math.Max(screen.WorkingArea.X, screen.WorkingArea.Right - (int)(Width * scale)));
                y = Math.Clamp(y, screen.WorkingArea.Y, Math.Max(screen.WorkingArea.Y, screen.WorkingArea.Bottom - (int)(Height * scale)));
            }
            var position = new PixelPoint(x, y);
            if (IsVisible && Position == position) return;
            Position = position;
            if (!IsVisible) Show();
            if (diagnostic) Console.Error.WriteLine($"overlay:shown={IsVisible},size={Width}x{Height}");
            if (OperatingSystem.IsWindows() && TryGetPlatformHandle() is { } native)
            {
                SetWindowLongW(native.Handle, -20, GetWindowLongW(native.Handle, -20) | 0x08000000);
                SetWindowPos(native.Handle, -1, x, y, 0, 0, 0x0011);
            }
        }
        catch (Exception error)
        {
            // 仅诊断模式报告异常类型，不记录窗口标题、坐标或剪贴板内容。
            if (diagnostic) Console.Error.WriteLine($"overlay:error={error.GetType().Name}");
            ObserveSelection(null);
            if (timer.IsEnabled) Hide();
        }
        finally { probing = false; }
    }

    /// <summary>主动点击才请求原生复制。来源不明确时只打开主窗口。</summary>
    /// <param name="sender">悬浮转发按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void OnForward(object? sender, RoutedEventArgs e)
    {
        if (invoking) { capture?.Cancel(); return; }
        if (vm.Busy || anchor == null) return;
        invoking = true;
        using var pending = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        capture = pending;
        uint stamp = 0;
        ImportBatch? batch = null;
        string? failure = null;
        try
        {
            var expected = anchor;
            CaptureTrace.Step("overlay", "click", expected.VisualOnly ? "visual" : "native");
            ForwardButton.Classes.Set("capturing", true);
            vm.CaptureCaption = "提取中";
            try
            {
#if WINDOWS
                if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                {
                    var observed = selection;
                    var revision = observed?.Revision;
                    var last = observed?.Last ?? default;
                    (stamp, batch) = await Task.Run(() => WindowsBatch.CaptureAsync(expected, last,
                        count => Dispatcher.UIThread.Post(() =>
                        {
                            if (capture == pending) vm.CaptureCaption = $"取消 {count}";
                        }), pending.Token, () => observed?.Revision == revision)).WaitAsync(pending.Token);
                    if (stamp == 0 && selection?.Revision != revision)
                    {
                        CaptureTrace.Step("overlay", "miss", "selection-changed");
                        batch = null;
                        failure = "提取时勾选范围发生了变化，本次未导入。请保持多选后重试。";
                    }
                    if (stamp == 0 && WindowsSelection.Foreground()?.Handle != expected.Handle)
                    {
                        CaptureTrace.Step("overlay", "miss", "focus-lost");
                        batch = null;
                        failure = "提取时聊天窗口失去焦点，本次未导入。请在多选工具栏再次点击。";
                    }
                }
#endif
            }
            catch (OperationCanceledException)
            {
                CaptureTrace.Step("overlay", "cancelled");
                failure = "提取已取消或超时。原有草稿未变。";
            }
            catch (Exception error)
            {
                CaptureTrace.Fail("overlay", error);
                failure = "无法提取本次勾选内容。请确认聊天区域没有被其他窗口遮挡。";
            }
            if (!timer.IsEnabled) return;
            if (failure != null || pending.IsCancellationRequested) { stamp = 0; batch = null; }
            ObserveSelection(null);
            Hide();
            main.RestoreFromTray();
            await vm.FromToolbarAsync(stamp, batch, failure);
            CaptureTrace.Step("preview", "done", $"text={!string.IsNullOrEmpty(vm.Quote)} images={vm.Pictures.Count}");
        }
        finally
        {
            capture = null;
            ForwardButton.Classes.Set("capturing", false);
            vm.CaptureCaption = "转发到 AI";
            invoking = false;
        }
    }
}
