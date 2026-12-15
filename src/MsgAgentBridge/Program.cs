using AtomUI;
using AtomUI.DesignLanguages.AntDesign;
using AtomUI.Desktop.Controls;
using AtomUI.Desktop.Controls.Themes.AntDesign;
using Avalonia;
using MsgAgentBridge.Startup;
using Velopack;

namespace MsgAgentBridge;

/// <summary>跨平台桌面入口，注册 AtomUI 控件和 Ant Design 主题。</summary>
internal static class Program
{
    /// <summary>在桌面 UI 线程启动应用，命令行不接受聊天数据。</summary>
    /// <param name="args">桌面框架参数。</param>
    [STAThread]
    public static void Main(string[] args)
    {
        // 安装器回调及已下载的更新必须在初始化 UI 和本地 Agent 之前处理。
        var updates = VelopackApp.Build().SetAutoApplyOnStartup(true);
        if (OperatingSystem.IsWindows())
            updates.OnBeforeUninstallFastCallback(_ => WindowsStartup.OnUninstall());
        updates.Run();
        // 在创建托盘、悬浮窗和 Agent 连接前拦截重复启动，不影响安装器的生命周期回调。
        using var instance = SingleInstance.Start(args.Contains(WindowsStartup.TrayArgument));
        if (instance == null) return;
        ConfigureApp(() => new App { Instance = instance }).StartWithClassicDesktopLifetime(args);
    }

    internal static string Version => typeof(Program).Assembly.GetName().Version!.ToString(3);

    /// <summary>供运行时与设计器加载相同控件和主题资源。</summary>
    /// <returns>尚未创建窗口的应用配置。</returns>
    public static AppBuilder BuildAvaloniaApp() => ConfigureApp(() => new App());

    /// <summary>运行时注入单实例服务，设计器仅加载相同的资源与主题。</summary>
    /// <param name="create">构造当前应用的工厂。</param>
    /// <returns>已配置桌面平台和主题的应用构建器。</returns>
    private static AppBuilder ConfigureApp(Func<App> create) => AppBuilder.Configure(create)
        .UsePlatformDetect()
        .UseAtomUI(builder => builder.UseDesktopControls().UseAntDesign(language => language.AddDesktopControls()));
}
