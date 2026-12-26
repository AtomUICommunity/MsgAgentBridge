using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MsgAgentBridge.Capture.Models;
using MsgAgentBridge.Routing.Models;
using MsgAgentBridge.WorkBuddy.Services;

namespace MsgAgentBridge.Presentation.ViewModels;

/// <summary>独立 CLI 的后台任务与编辑区分离。只有发起这一轮的项目和会话可以接收自动导航。</summary>
public sealed partial class MainViewModel
{
    private CancellationTokenSource? workBuddyRun;
    private Forward? failedWorkBuddyDraft;

    /// <summary>同一时间仅运行一个独立 CLI 投递，不限制粘贴、编辑或其他客户端。</summary>
    [ObservableProperty]
    public partial bool WorkBuddyRunning { get; private set; }

    /// <summary>新建或续发、会话短标识及已用时间。</summary>
    [ObservableProperty]
    public partial string WorkBuddyTask { get; private set; } = "";

    /// <summary>最近一次 CLI 事件的阶段提示，不含聊天或工具内容。</summary>
    [ObservableProperty]
    public partial string WorkBuddyProgress { get; private set; } = "";

    /// <summary>用户已切走时独立保留后台结果，避免覆盖其他客户端的状态栏。</summary>
    [ObservableProperty]
    public partial string? WorkBuddyNotice { get; private set; }

    /// <summary>失败时若编辑区已有新内容，允许稍后手动取回上一次投递。</summary>
    [ObservableProperty]
    public partial bool HasWorkBuddyDraft { get; private set; }

    /// <summary>只终止此轮 CLI，不影响同时发生的剪贴板导入、检索或其他客户端。</summary>
    [RelayCommand]
    private async Task StopWorkBuddyAsync()
    {
        if (workBuddyRun is not { } run) return;
        WorkBuddyProgress = "正在停止本次 CLI…";
        await run.CancelAsync();
    }

    /// <summary>编辑区为空时才能取回旧草稿，不替换用户新输入的任何部分。</summary>
    [RelayCommand]
    private void RestoreWorkBuddy()
    {
        if (failedWorkBuddyDraft is not { } draft) return;
        if (!EmptyEditor || SelectedAgent is not WorkBuddyCliAgent)
        {
            Status = "请切回 WorkBuddy AI，并在编辑区为空时恢复。";
            return;
        }
        try
        {
            ApplyImport(new ImportBatch(draft.Quote, draft.Images), "已恢复草稿。请核对目标和执行结果，避免重复发送。", false);
            Instruction = draft.Instruction;
            failedWorkBuddyDraft = null;
            HasWorkBuddyDraft = false;
        }
        catch (Exception error) { Status = Describe(error); }
    }

    /// <summary>导入选择框打开或正在读取剪贴板时也视为编辑中。</summary>
    private bool EmptyEditor => !Busy && Quote.Length == 0 && Instruction.Length == 0 && Pictures.Count == 0 && !HasLocalFiles;

    /// <summary>即使长时间没有增量也仅更新已用时间，不推测完成百分比。</summary>
    /// <param name="label">发起时的固定目标，切换项目不改变。</param>
    /// <param name="token">本轮结束时停止计时。</param>
    private async Task TrackWorkBuddyAsync(string label, CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            do
            {
                WorkBuddyTask = $"{label} · {(int)watch.Elapsed.TotalMinutes:D2}:{watch.Elapsed.Seconds:D2}";
            } while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    /// <summary>冻结本轮的图文和目标后释放编辑区。确认最终结果之前不登记、不跳转、不重发。</summary>
    /// <param name="cli">点击发送时的独立 CLI。</param>
    /// <param name="draft">用户确认的投递快照，新建时目标 ID 始终为空。</param>
    private async Task RunWorkBuddyAsync(WorkBuddyCliAgent cli, Forward draft)
    {
        using var run = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var newId = Guid.NewGuid();
        var id = draft.Target.Id ?? newId.ToString("D");
        var label = $"WorkBuddy · {(draft.Target.Id == null ? "新建" : "续发")} {id[..8]}";
        bool SameTarget() => SelectedAgent == cli && ReferenceEquals(SelectedProject, draft.Project) &&
                             ReferenceEquals(SelectedConversation, draft.Target) && !Loading;
        workBuddyRun = run;
        WorkBuddyRunning = true;
        NotifySendStateChanged();
        Receipt = "";
        ReceiptLink = null;
        WorkBuddyNotice = null;
        WorkBuddyProgress = "正在准备投递…";
        Clear();
        Status = "WorkBuddy 在后台执行，可收至托盘。完成前请保持桥接器运行。";
        var clock = TrackWorkBuddyAsync(label, run.Token);
        var progress = new Progress<string>(message =>
        {
            if (workBuddyRun == run && !run.IsCancellationRequested) WorkBuddyProgress = message;
        });
        try
        {
            try
            {
                await Task.Run(() => cli.SendTurnAsync(draft, newId, run.Token, progress), run.Token);
            }
            catch (WorkBuddyRegistrationException error)
            {
                if (SameTarget())
                {
                    Receipt = $"CLI 已完成   {error.SessionId}";
                    Status = error.Message;
                }
                else WorkBuddyNotice = $"{label} · {error.Message} {id}";
                return;
            }
            catch (Exception error)
            {
                if (lifetime.IsCancellationRequested) return;
                failedWorkBuddyDraft = draft;
                HasWorkBuddyDraft = true;
                if (SameTarget() && EmptyEditor)
                {
                    RestoreWorkBuddy();
                    Status = Describe(error);
                }
                else WorkBuddyNotice = $"{label} · {Describe(error)}";
                if (cli.Setup != null && SelectedAgent == cli && !Loading && error.InnerException is UnauthorizedAccessException)
                    SetCodeBuddyStep(CodeBuddyStep.NeedsLogin, "CLI 登录已失效。请重新登录并核对原对话，草稿不会自动重发。");
                return;
            }

            // 最终回执已核实。此后即使刷新失败也不能还原已投递的草稿。
            if (lifetime.IsCancellationRequested) return;
            if (SelectedAgent != cli)
            {
                WorkBuddyNotice = $"{label} 已完成，请在 WorkBuddy 中查看。";
                return;
            }
            Receipt = $"最近完成的对话   {id}";
            if (OperatingSystem.IsWindows() && Guid.TryParseExact(id, "D", out var session))
                ReceiptLink = new Uri($"workbuddy-ai://chat/{session:D}");
            if (!SameTarget() || !EmptyEditor)
            {
                WorkBuddyNotice = $"{label} 已完成，当前编辑内容已保留。";
                return;
            }
            await LoadAsync(draft.Project, false);
            if (SelectedAgent != cli || SelectedProject != draft.Project || SelectedConversation != null ||
                Loading || !EmptyEditor || lifetime.IsCancellationRequested) return;
            Status = "CLI 已完成，可在 WorkBuddy AI 查看。";
            if (ReceiptLink != null && !run.IsCancellationRequested)
                await OpenWorkBuddyAsync(ReceiptLink, run.Token);
        }
        finally
        {
            workBuddyRun = null;
            await run.CancelAsync();
            await clock;
            WorkBuddyRunning = false;
            NotifySendStateChanged();
        }
    }
}
