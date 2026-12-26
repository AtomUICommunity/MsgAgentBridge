using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using MsgAgentBridge.Capture.Services;
using Avalonia.Input.Platform;
using MsgAgentBridge.Routing.Services;
using MsgAgentBridge.Presentation.ViewModels;
using MsgAgentBridge.Presentation.Views;
using MsgAgentBridge.Startup;
using Avalonia.Threading;

namespace MsgAgentBridge;

/// <summary>桌面应用组合入口。设计器加载资源时不连接本地客户端。</summary>
public partial class App : Application
{
    private MainWindow? main;

    /// <summary>运行时持有的单实例服务，设计器加载时为空。</summary>
    internal SingleInstance? Instance { get; init; }

    /// <summary>加载声明式资源与全局主题。</summary>
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <summary>从托盘恢复现有窗口，不创建新草稿或重新查询会话。</summary>
    /// <param name="sender">托盘图标或菜单项。</param>
    /// <param name="e">原生点击事件。</param>
    private void ShowMain(object? sender, EventArgs e)
    {
        main?.RestoreFromTray();
    }

    /// <summary>用户明确选择退出时结束桌面生命周期并释放托盘图标。</summary>
    /// <param name="sender">退出菜单项。</param>
    /// <param name="e">原生点击事件。</param>
    private void ExitApp(object? sender, EventArgs e)
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }

    /// <summary>绑定真实桌面依赖，主窗口退出时一并回收悬浮窗和后台任务。</summary>
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = main = new MainWindow();
            if (OperatingSystem.IsWindows() && WindowsStartup.Current() is { } startup)
                window.ConfigureStartup(startup);
            window.StartUpdates(ReleaseUpdates.Create());
            var agents = AgentCatalog.Create(text => (window.Clipboard ??
                throw new InvalidOperationException("无法访问系统剪贴板。")).SetTextAsync(text));
            var vm = new MainViewModel(agents, new DesktopImporter(window), uri => window.Launcher.LaunchUriAsync(uri));
            window.DataContext = vm;
            window.Activated += (_, _) => vm.CheckCodeBuddyOnReturn();
            // 桌面生命周期会自动显示 MainWindow。登录启动时暂不指定，首次打开再绑定。
            bool tray = OperatingSystem.IsWindows() && desktop.Args?.Contains(WindowsStartup.TrayArgument) == true;
            if (!tray) desktop.MainWindow = window;
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnMainWindowClose;
            var toolbar = new ToolbarWindow();
            // Hide 后再次 Show 会重新触发 Opened。探测器和初始查询只安装一次。
            toolbar.Attach(window, vm);
            window.Opened += FirstOpen;
            void FirstOpen(object? sender, EventArgs args)
            {
                window.Opened -= FirstOpen;
                desktop.MainWindow ??= window;
                vm.RefreshCommand.Execute(null);
            }
            window.Closed += (_, _) => { toolbar.Close(); vm.Dispose(); };
            // 复用托盘恢复路径，保留草稿、已选项目和对话，不重复创建托盘或刷新数据。
            Instance?.Listen(() => Dispatcher.UIThread.Post(window.RestoreFromTray));
        }
        base.OnFrameworkInitializationCompleted();
    }
}
