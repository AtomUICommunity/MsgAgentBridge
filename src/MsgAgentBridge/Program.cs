using AtomUI;
using AtomUI.DesignLanguages.AntDesign;
using AtomUI.Desktop.Controls;
using AtomUI.Desktop.Controls.Themes.AntDesign;
using Avalonia;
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
        VelopackApp.Build().SetAutoApplyOnStartup(true)
            .OnBeforeUninstallFastCallback(_ => WindowsStartup.OnUninstall())
            .Run();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    internal static string Version => typeof(Program).Assembly.GetName().Version!.ToString(3);

    /// <summary>供运行时与设计器加载相同控件和主题资源。</summary>
    /// <returns>尚未创建窗口的应用配置。</returns>
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .UseAtomUI(builder => builder.UseDesktopControls().UseAntDesign(language => language.AddDesktopControls()));
}
