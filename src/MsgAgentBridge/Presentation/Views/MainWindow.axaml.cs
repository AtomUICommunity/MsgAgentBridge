using MsgAgentBridge.Presentation.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using System.Reflection;

namespace MsgAgentBridge.Presentation.Views;

/// <summary>主窗口布局和交互绑定均在 AXAML 中声明。</summary>
public partial class MainWindow : Window
{
    private readonly CancellationTokenSource updateLifetime = new();
    private readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(6) };
    private ReleaseUpdates? updates;

    /// <summary>初始化设计器可加载的可视树，不读取聊天或项目。</summary>
    public MainWindow()
    {
        InitializeComponent();
        // 提示出现时让键盘焦点落在取消，防止误按回车替换原草稿。
        ImportPrompt.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty && ImportPrompt.IsVisible)
                Dispatcher.UIThread.Post(() => { if (ImportPrompt.IsVisible) CancelImportButton.Focus(); });
        };
        // 追加后将视口移到新消息处，长草稿也能立即看到末尾变化。
        AppendImportButton.Click += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (ImportPrompt.IsVisible || !IsVisible) return;
            QuoteEditor.Focus();
            QuoteEditor.CaretIndex = QuoteEditor.Text?.Length ?? 0;
        });
        KeyDown += (_, key) =>
        {
            if (key.Key != Avalonia.Input.Key.Escape || DataContext is not MainViewModel { ChoosingImport: true } vm) return;
            vm.CancelImportCommand.Execute(null);
            key.Handled = true;
        };
        // 预览版保留发布后缀，便于区分使用相同三段版本号的多次修复。
        var version = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];
        VersionLabel.Text = $"v{version ?? Program.Version}";
        if (OperatingSystem.IsWindows())
        {
            // 系统关机和托盘退出需正常释放资源，只拦截用户对主窗口的关闭。
            Closing += (_, e) =>
            {
                if (e.CloseReason != WindowCloseReason.WindowClosing || e.IsProgrammatic) return;
                e.Cancel = true;
                Hide();
            };
            PropertyChanged += OnWindowChanged;
        }
    }

    /// <summary>仅在用户切换开关时写入。每次打开设置都重新读取，兼容外部修改。</summary>
    internal void ConfigureStartup(WindowsStartup startup)
    {
        StartupSection.IsVisible = true;
        var hint = StartupHint.Text;
        SettingsButton.Flyout!.Opened += (_, _) => RefreshStartup();
        StartupSwitch.Click += (_, _) =>
        {
            bool requested = StartupSwitch.IsChecked == true;
            try { startup.SetEnabled(requested); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                RefreshStartup();
                StartupHint.Text = "无法更改启动项，请检查程序路径或系统权限。";
                return;
            }
            RefreshStartup();
        };

        void RefreshStartup()
        {
            try
            {
                StartupSwitch.IsChecked = startup.Enabled;
                StartupSwitch.IsEnabled = true;
                StartupHint.Text = hint;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                StartupSwitch.IsEnabled = false;
                StartupHint.Text = "无法读取当前用户的启动项。";
            }
        }
    }

    internal void StartUpdates(ReleaseUpdates? service)
    {
        if (service == null) return;
        updates = service;
        UpdateButton.IsVisible = true;
        UpdateButton.Click += CheckUpdates;
        updateTimer.Tick += CheckUpdates;
        Closed += (_, _) =>
        {
            updateTimer.Stop();
            updateLifetime.Cancel();
            updateLifetime.Dispose();
        };
        updateTimer.Start();
        Dispatcher.UIThread.Post(() => CheckUpdates(null, EventArgs.Empty), DispatcherPriority.Background);
    }

    private async void CheckUpdates(object? sender, EventArgs e)
    {
        if (updates == null || !UpdateButton.IsEnabled || updateLifetime.IsCancellationRequested) return;
        UpdateButton.IsEnabled = false;
        UpdateButton.Content = "检查更新中…";
        ToolTip.SetTip(UpdateButton, "从 GitHub 自动下载正式版，下次启动时安装。");
        var token = updateLifetime.Token;
        var progress = new Progress<int>(percent =>
        {
            if (!token.IsCancellationRequested && !UpdateButton.IsEnabled && updateTimer.IsEnabled)
                UpdateButton.Content = $"下载更新 {percent}%";
        });
        try
        {
            var version = await updates.DownloadAsync(token, progress);
            if (token.IsCancellationRequested) return;
            if (version != null)
            {
                updateTimer.Stop();
                UpdateButton.Content = $"下次启动安装 {version}";
                VersionLabel.Text = $"下次启动更新至 v{version}";
                return;
            }
            UpdateButton.Content = "已是最新版";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception)
        {
            // 不展示网络异常原文，以免泄露下载地址或认证信息。更新失败不影响转发。
            UpdateButton.Content = "更新失败，重试";
            ToolTip.SetTip(UpdateButton, "暂时无法检查更新，请确认网络连接后重试，或前往 GitHub Releases 下载。");
        }
        UpdateButton.IsEnabled = true;
    }

    /// <summary>Windows 系统最小化完成后隐藏任务栏窗口，避免在原生状态回调中重入。</summary>
    /// <param name="sender">主窗口。</param>
    /// <param name="e">本次窗口属性变化。</param>
    private void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        // 未决提示不能藏在托盘中一直占用转发按钮。
        if (e.Property == IsVisibleProperty && !IsVisible && DataContext is MainViewModel { ChoosingImport: true } vm)
            vm.CancelImportCommand.Execute(null);
        if (e.Property != WindowStateProperty || WindowState != WindowState.Minimized) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible && WindowState == WindowState.Minimized) Hide();
        });
    }

    /// <summary>托盘和悬浮按钮共用的恢复逻辑，已显示窗口也能重新取得焦点。</summary>
    internal void RestoreFromTray()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (!IsVisible) Show();
        Activate();
    }
}
