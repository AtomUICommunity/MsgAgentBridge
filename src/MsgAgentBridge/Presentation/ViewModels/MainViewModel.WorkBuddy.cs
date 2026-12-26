using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MsgAgentBridge.WorkBuddy.Services;

namespace MsgAgentBridge.Presentation.ViewModels;

/// <summary>WorkBuddy AI 选择、安装和登录引导，始终沿用主界面的加载取消与草稿管理。</summary>
public sealed partial class MainViewModel
{
    private CodeBuddyStep step;
    private string codeBuddyMessage = "";

    /// <summary>当前检测、安装或登录结果，仅展示用户可以操作的说明，不显示账号资料。</summary>
    public string CodeBuddyMessage
    {
        get => codeBuddyMessage;
        private set => SetProperty(ref codeBuddyMessage, value);
    }

    /// <summary>独立 CLI 尚未就绪时以准备说明替代项目和会话控件。</summary>
    public bool ShowCodeBuddySetup => step is not (CodeBuddyStep.Hidden or CodeBuddyStep.Ready);

    /// <summary>当前客户端需要本地目录，且登录引导已结束。</summary>
    public bool ShowProjectPicker => !ShowCodeBuddySetup && SelectedAgent?.RequiresProject == true;

    /// <summary>Windows 上独立 CLI 续发成功后允许切换桌面页面。只在本次桥接器运行期间保留选择。</summary>
    [ObservableProperty]
    public partial bool AutoRefreshWorkBuddy { get; set; } = true;

    /// <summary>仅向已经就绪的独立 CLI 入口提供桌面刷新选项，避免影响内置 ACP 通道。</summary>
    public bool ShowWorkBuddyRefresh => OperatingSystem.IsWindows() && !ShowCodeBuddySetup &&
        SelectedAgent is WorkBuddyCliAgent;

    /// <summary>仅缺少 CLI 或上一次安装未完成时显示安装按钮。</summary>
    public bool OfferCodeBuddyInstall => step == CodeBuddyStep.Missing;

    /// <summary>下载期间允许用户取消并清理暂存文件。</summary>
    public bool InstallingCodeBuddy => step == CodeBuddyStep.Installing;

    /// <summary>用户可主动打开登录终端，检测异常时也允许尝试修复登录。</summary>
    public bool OfferCodeBuddyLogin => step is CodeBuddyStep.NeedsLogin or CodeBuddyStep.LoginOpened or CodeBuddyStep.CheckFailed;

    /// <summary>安装或登录入口未就绪时更新页面，重新计算可发送状态，禁止复用旧目标。</summary>
    /// <param name="next">仅当前加载操作或明确的用户操作可更改阶段。</param>
    /// <param name="message">无隐私信息的说明。</param>
    private void SetCodeBuddyStep(CodeBuddyStep next, string message = "")
    {
        step = next;
        CodeBuddyMessage = message;
        OnPropertyChanged(nameof(ShowCodeBuddySetup));
        OnPropertyChanged(nameof(ShowProjectPicker));
        OnPropertyChanged(nameof(ShowWorkBuddyRefresh));
        OnPropertyChanged(nameof(OfferCodeBuddyInstall));
        OnPropertyChanged(nameof(OfferCodeBuddyLogin));
        OnPropertyChanged(nameof(InstallingCodeBuddy));
        OnPropertyChanged(nameof(NeedsThread));
        OnPropertyChanged(nameof(AgentHint));
        NotifySendStateChanged();
    }

    /// <summary>只处理独立 CLI 已确认完成的对话。桌面导航独立于消息投递，失败时保留回执和直达链接。</summary>
    /// <param name="target">由 CLI 完成事件与原目标共同确认的会话链接。</param>
    /// <param name="token">退出桥接器时停止后续导航。</param>
    private async Task OpenWorkBuddyAsync(Uri target, CancellationToken token)
    {
        if (!AutoRefreshWorkBuddy || openThread == null) return;

        // 首页和会话之间有等待时间。期间开始下一份草稿、修改目标或取消自动打开，立即放弃跳转。
        var project = SelectedProject;
        bool StillCurrent() => AutoRefreshWorkBuddy && ReceiptLink == target && ReferenceEquals(project, SelectedProject)
            && SelectedConversation == null && !Loading && EmptyEditor && !token.IsCancellationRequested;
        Status = "CLI 已完成，正在打开 WorkBuddy AI…";
        bool opened = false;
        try
        {
            opened = await WorkBuddyDesktop.OpenAsync(target, uri => StillCurrent() ? openThread(uri) : Task.FromResult(false),
                WorkBuddyDesktop.IsRunning(), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception) { /* 系统可能未注册协议，或启动请求超时。只有手动定位可以重试。 */ }
        if (!StillCurrent()) return;
        Status = opened ? "CLI 已完成，已请求打开对应对话。若仍显示旧记录，请切到首页再打开对话。"
            : "CLI 已完成。请点「打开对话」或在 WorkBuddy AI 中查看，勿重复发送。";
    }

    /// <summary>只在用户点击时安装。切换目标或退出应用会取消本次操作。</summary>
    /// <returns>安装后自动重新检测并在已登录时加载项目，无需重启桥接器。</returns>
    [RelayCommand]
    private Task InstallCodeBuddyAsync() =>
        OfferCodeBuddyInstall && !Busy && !Loading ? LoadAsync(null, install: true) : Task.CompletedTask;

    /// <summary>仅取消当前下载，不打断其他客户端的查询或发送。</summary>
    [RelayCommand]
    private void CancelCodeBuddyInstall()
    {
        if (InstallingCodeBuddy) query?.Cancel();
    }

    /// <summary>打开系统终端，账号和验证码只在官方客户端输入，失败时保留重试入口。</summary>
    [RelayCommand]
    private void LoginCodeBuddy()
    {
        if (!OfferCodeBuddyLogin || Busy || Loading ||
            SelectedAgent is not WorkBuddyCliAgent { Setup: { } setup, Launcher: { } launch }) return;
        try
        {
            setup.OpenLogin(launch);
            SetCodeBuddyStep(CodeBuddyStep.LoginOpened,
                "请在终端选择与 WorkBuddy AI 相同的站点和账号。若出现输入框，输入 /login。完成后回到这里自动检测。");
        }
        catch (Exception)
        {
            SetCodeBuddyStep(CodeBuddyStep.CheckFailed, "无法打开登录窗口。请检查系统终端，或在终端运行 codebuddy 登录后重新检测。");
        }
    }

    /// <summary>仅在明确打开登录窗口后响应焦点恢复。普通切换窗口不刷新项目、不丢失选择。</summary>
    internal void CheckCodeBuddyOnReturn()
    {
        if (step == CodeBuddyStep.LoginOpened && !Busy && !Loading) _ = LoadAsync(null);
    }

    /// <summary>用户切换到独立入口或刷新时重新扫描。仅在明确要求安装且仍未发现入口时下载。</summary>
    /// <param name="agent">当前独立 CLI 适配器。</param>
    /// <param name="setup">对应桌面数据目录的准备服务。</param>
    /// <param name="request">本次请求的身份和取消源。过期结果不得覆盖后选客户端。</param>
    /// <param name="install">是否已由用户点击安装。</param>
    /// <returns>仅当本机存在桌面数据且 CLI 报告已登录时继续加载项目。</returns>
    private async Task<bool> PrepareCodeBuddyAsync(WorkBuddyCliAgent agent, CodeBuddySetup setup,
        CancellationTokenSource request, bool install)
    {
        var token = request.Token;
        try
        {
            agent.Index = null;
            SetCodeBuddyStep(CodeBuddyStep.Checking, "正在检测 CodeBuddy CLI…");
            var launch = await Task.Run(setup.Find, token);
            if (query != request) return false;
            if (install && launch == null)
            {
                SetCodeBuddyStep(CodeBuddyStep.Installing, "正在准备下载…");
                request.CancelAfter(TimeSpan.FromMinutes(8));
                var progress = new Progress<string>(text =>
                {
                    if (query == request && InstallingCodeBuddy) CodeBuddyMessage = text;
                });
                await Task.Run(() => setup.Installer.InstallAsync(progress, token), token);
                if (query != request) return false;
                launch = setup.Find();
                request.CancelAfter(TimeSpan.FromSeconds(45));
            }
            agent.Launcher = launch;
            if (launch == null)
            {
                SetCodeBuddyStep(CodeBuddyStep.Missing,
                    "未检测到独立 CLI。将从腾讯官方下载安装包，校验后安装到当前用户的桥接器目录，不改变系统 PATH。");
                return false;
            }
            if (!setup.HasDesktopData)
            {
                SetCodeBuddyStep(CodeBuddyStep.NeedsDesktop, "已找到 CLI。请先打开 WorkBuddy AI 桌面端，登录并完成首轮对话，再重新检测。");
                return false;
            }
            SetCodeBuddyStep(CodeBuddyStep.Checking, "已找到 CodeBuddy CLI，正在检查登录状态…");
            var user = await Task.Run(() => setup.GetUserAsync(launch, token), token);
            if (query != request) return false;
            if (user == null)
            {
                SetCodeBuddyStep(CodeBuddyStep.NeedsLogin, "CodeBuddy CLI 尚未登录。请使用与 WorkBuddy AI 相同的站点和账号登录。");
                return false;
            }
            var index = await Task.Run(() => setup.FindIndex(user), token);
            if (query != request) return false;
            agent.Index = index;
            SetCodeBuddyStep(CodeBuddyStep.Ready);
            return true;
        }
        catch (Exception error)
        {
            if (query != request) return false;
            // 不转发下载响应、CLI 原始报文或凭据，将安装失败和登录状态未知分开处理。
            if (InstallingCodeBuddy)
                SetCodeBuddyStep(CodeBuddyStep.Missing, error switch
                {
                    OperationCanceledException => "安装已取消或超时，可以重新安装。",
                    InvalidDataException => "官方安装包校验未通过，已停止安装。请稍后重试。",
                    PlatformNotSupportedException => "当前系统暂不支持自动安装，请按官方文档安装后重新检测。",
                    HttpRequestException => "无法下载官方 CLI，请检查网络后重试。",
                    _ => "安装失败，请检查可用空间和当前用户目录的写入权限后重试。"
                });
            else
                SetCodeBuddyStep(CodeBuddyStep.CheckFailed,
                    "暂时无法确认 CLI 登录状态。请检查网络和 CLI 版本，再重新检测。");
            return false;
        }
    }
}
