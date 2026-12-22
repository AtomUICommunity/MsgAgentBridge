using MsgAgentBridge.Routing.Services;
using MsgAgentBridge.Presentation.ViewModels;
using Xunit;

namespace MsgAgentBridge.Tests.Presentation;

/// <summary>验证预览和发送的边界，不要求实际图形会话。</summary>
public sealed class ConfirmationTests
{
    /// <summary>系统选区可直接导入。提取失败保留草稿，不触发剪贴板和投递。</summary>
    [Fact]
    public async Task NativeSelectionKeepsDraftAndReportsFailures()
    {
        var desktop = new SimulatedDesktop();
        using var vm = new MainViewModel([desktop], desktop) { Quote = "已存在的草稿" };
        await vm.FromToolbarAsync(0, new("勾选内容", []) { SelectedCount = 1, NativeSelection = true });
        Assert.True(vm.ChoosingImport);
        Assert.Equal("已存在的草稿", vm.Quote);
        vm.AppendImportCommand.Execute(null);
        Assert.Contains("系统选区", vm.Status);
        await vm.FromToolbarAsync(0, null, "测试时窗口失去焦点");
        Assert.Equal("测试时窗口失去焦点", vm.Status);
        Assert.Equal("已存在的草稿" + Environment.NewLine + "勾选内容", vm.Quote);
        Assert.Equal(0, desktop.Reads);
        Assert.Empty(desktop.Pending);
    }

    /// <summary>已有聊天时只读一次新剪贴板，等待期间禁止误发。替换不清空任务要求或已选对话。</summary>
    [Fact]
    public async Task ReplaceUsesCapturedClipboardAndKeepsTarget()
    {
        var desktop = new SimulatedDesktop();
        using var vm = new MainViewModel([desktop], desktop) { Quote = "旧内容", Instruction = "任务" };
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectedProject = vm.Projects[0];
        await Ready(vm);
        vm.SelectedConversation = vm.Conversations[1];
        var project = vm.SelectedProject;
        var conversation = vm.SelectedConversation;
        await vm.FromToolbarAsync(123);
        Assert.True(vm.ChoosingImport);
        Assert.True(vm.Busy);
        Assert.False(vm.CanSend);
        Assert.False(vm.SendCommand.CanExecute(null));
        Assert.Equal("旧内容", vm.Quote);
        await vm.SendCommand.ExecuteAsync(null);
        await vm.PasteCommand.ExecuteAsync(null);
        vm.ClearCommand.Execute(null);
        Assert.Empty(desktop.Pending);
        Assert.Equal("旧内容", vm.Quote);
        vm.ReplaceImportCommand.Execute(null);
        Assert.False(vm.Busy);
        Assert.False(vm.ChoosingImport);
        Assert.Equal(1, desktop.Reads);
        Assert.Equal("已选消息", vm.Quote);
        Assert.Equal("任务", vm.Instruction);
        Assert.Same(project, vm.SelectedProject);
        Assert.Same(conversation, vm.SelectedConversation);
        Assert.True(vm.SendCommand.CanExecute(null));
    }

    /// <summary>合并超限时不能追加，取消不改草稿，再次转发可选择替换。</summary>
    [Fact]
    public async Task OversizeCombinationCanStillReplaceOrCancel()
    {
        var desktop = new SimulatedDesktop();
        var old = new string('x', 50000);
        using var vm = new MainViewModel([desktop], desktop) { Quote = old };
        await vm.FromToolbarAsync(0, new("本次", []));
        Assert.True(vm.ChoosingImport);
        Assert.False(vm.CanAppendImport);
        vm.AppendImportCommand.Execute(null);
        Assert.True(vm.ChoosingImport);
        vm.CancelImportCommand.Execute(null);
        Assert.Equal(old, vm.Quote);
        Assert.False(vm.Busy);
        await vm.FromToolbarAsync(0, new("另一次", []));
        vm.ReplaceImportCommand.Execute(null);
        Assert.Equal("另一次", vm.Quote);
        Assert.Empty(desktop.Pending);
    }

    /// <summary>新批次不可用时不要求移除原草稿，坏图片在替换前被拦截。</summary>
    [Fact]
    public async Task BadBatchNeverClearsOriginal()
    {
        var desktop = new SimulatedDesktop();
        using var vm = new MainViewModel([desktop], desktop) { Quote = "保留" };
        await vm.FromToolbarAsync(0, new(" ", []));
        Assert.False(vm.ChoosingImport);
        await vm.FromToolbarAsync(0, new(new string('a', 50001), []));
        Assert.False(vm.ChoosingImport);
        await vm.FromToolbarAsync(0, new("坏图片", [[1]]));
        vm.ReplaceImportCommand.Execute(null);
        Assert.False(vm.Busy);
        Assert.Equal("保留", vm.Quote);
        Assert.Empty(vm.Pictures);
    }

    /// <summary>客户端若一次提供三十条文本，预览应完整保留顺序，包括内容相同的不同消息。</summary>
    [Fact]
    public async Task NativeBatchKeepsThirtyRows()
    {
        var rows = Enumerable.Range(1, 30).Select(i => i % 3 == 0 ? "重复消息" : $"模拟行 {i}").ToArray();
        var desktop = new SimulatedDesktop { ClipboardText = string.Join(Environment.NewLine, rows) };
        using var vm = new MainViewModel([desktop], desktop);
        await vm.FromToolbarAsync(123);
        Assert.Contains("原生批量复制", vm.Status);
        Assert.Equal(rows, vm.Quote.Split(Environment.NewLine));
        Assert.Equal(1, desktop.Reads);
        Assert.Empty(desktop.Pending);
    }

    /// <summary>本机识别只报告可见的勾选行。用户可在预览中追加缺少的消息。</summary>
    [Fact]
    public async Task VisibleRowsAllowManualAppend()
    {
        var desktop = new SimulatedDesktop { ClipboardText = "第三条" };
        using var vm = new MainViewModel([desktop], desktop);
        var batch = string.Join(Environment.NewLine, "第一条", "第二条");
        await vm.FromToolbarAsync(0, new(batch, []) { SelectedCount = 2 });
        Assert.Contains("当前可见的 2 条", vm.Status);
        Assert.Contains("手动粘贴", vm.Status);
        Assert.Equal(batch, vm.Quote);
        Assert.Equal(0, desktop.Reads);
        await vm.PasteCommand.ExecuteAsync(null);
        Assert.Equal(batch + Environment.NewLine + "第三条", vm.Quote);
        Assert.Equal(1, desktop.Reads);
        Assert.Empty(desktop.Pending);
    }

    /// <summary>一次点击导入整个批次，既不读取旧剪贴板也不发送。下次无法识别时保留原草稿。</summary>
    [Fact]
    public async Task AppendsWholeBatchToPreviewOnly()
    {
        var desktop = new SimulatedDesktop();
        using var vm = new MainViewModel([desktop], desktop) { Quote = "草稿" };
        string batch = string.Join(Environment.NewLine, "第一条", "第二条", "第三条");
        await vm.FromToolbarAsync(0, new(batch, []) { SelectedCount = 3 });
        Assert.True(vm.ChoosingImport);
        vm.AppendImportCommand.Execute(null);
        Assert.Contains("3 条", vm.Status);
        Assert.Equal("草稿" + Environment.NewLine + batch, vm.Quote);
        await vm.FromToolbarAsync(0);
        Assert.Equal("草稿" + Environment.NewLine + batch, vm.Quote);
        Assert.Equal(0, desktop.Reads);
        Assert.Empty(desktop.Pending);
    }

    /// <summary>等待异步目录请求回到视图模型，测试超时后终止而不是无限等待。</summary>
    /// <param name="vm">待观察的模拟窗口状态。</param>
    private static async Task Ready(MainViewModel vm)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (vm.Loading) await Task.Delay(10, timeout.Token);
    }

    /// <summary>按钮与命令同步响应选择、输入和清空。新建须明确选择，切换项目后不能复用旧选项。</summary>
    [Fact]
    public async Task SendRequiresCurrentChoiceAndContent()
    {
        var desktop = new SimulatedDesktop();
        using var vm = new MainViewModel([desktop], desktop) { Quote = "待发送" };
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.False(vm.CanSend);
        Assert.False(vm.SendCommand.CanExecute(null));
        Assert.Contains("项目", vm.SendHint);
        vm.SelectedProject = vm.Projects[0];
        await Ready(vm);
        Assert.False(vm.SendCommand.CanExecute(null));
        Assert.Contains("新建对话", vm.SendHint);
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Equal(vm.SendHint, vm.Status);

        bool? button = null, command = null;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.CanSend)) button = vm.CanSend;
        };
        vm.SendCommand.CanExecuteChanged += (_, _) => command = vm.SendCommand.CanExecute(null);
        var create = vm.Conversations[0];
        vm.SelectedConversation = create;
        Assert.True(button);
        Assert.True(command);
        Assert.Contains("新建对话", vm.SendHint);
        vm.Quote = "  ";
        Assert.False(button);
        Assert.False(command);
        Assert.Contains("聊天内容", vm.SendHint);
        vm.Quote = "待发送";
        Assert.True(command);
        vm.SelectedConversation = null;
        Assert.False(button);
        Assert.False(command);
        vm.SelectedConversation = vm.Conversations[1];
        Assert.True(button);
        Assert.True(command);
        Assert.Null(vm.SendHint);

        vm.SelectedProject = vm.Projects[1];
        await Ready(vm);
        Assert.False(vm.SendCommand.CanExecute(null));
        Assert.Equal(create, vm.Conversations[0]);
        vm.SelectedConversation = create;
        Assert.Null(vm.SelectedConversation);
        Assert.False(vm.CanSend);
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Empty(desktop.Pending);
        Assert.Equal("待发送", vm.Quote);
        vm.Conversations = [vm.Conversations[0]];
        Assert.False(vm.CanSend);
        Assert.Contains("在此项目中新建对话", vm.SendHint);
        vm.SelectedConversation = vm.Conversations[0];
        Assert.True(vm.CanSend);
        vm.Loading = true;
        Assert.False(vm.SendCommand.CanExecute(null));
        await vm.SendCommand.ExecuteAsync(null);
        vm.Loading = false;
        Assert.True(vm.SendCommand.CanExecute(null));
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.False(vm.CanSend);
        Assert.False(vm.SendCommand.CanExecute(null));
        Assert.Null(vm.SelectedConversation);
        Assert.Empty(desktop.Pending);
    }

    /// <summary>未明确触发不得读取剪贴板，选择目标不会自动发送，成功后清空输入。</summary>
    [Fact]
    public async Task NoImplicitReadOrSend()
    {
        var desktop = new SimulatedDesktop();
        using var vm = new MainViewModel([desktop], desktop);
        await vm.RefreshCommand.ExecuteAsync(null);
        await vm.FromToolbarAsync(0);
        Assert.Equal(0, desktop.Reads);
        await vm.PasteCommand.ExecuteAsync(null);
        Assert.Equal(1, desktop.Reads);
        vm.SelectedProject = vm.Projects[0];
        await Ready(vm);
        Assert.Null(vm.SelectedConversation);
        vm.SelectedConversation = vm.Conversations[1];
        Assert.Empty(desktop.Pending);
        var original = vm.SelectedConversation;
        vm.SelectedProject = vm.Projects[1];
        await Ready(vm);
        Assert.Null(vm.SelectedConversation);
        await vm.SendCommand.ExecuteAsync(null);
        vm.SelectedConversation = original;
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Empty(desktop.Pending);
        vm.SelectedConversation = vm.Conversations[0];
        vm.Instruction = "整理时间";
        Assert.Equal("发送", vm.SendLabel);
        await vm.SendCommand.ExecuteAsync(null);
        var sent = Assert.Single(desktop.Pending);
        Assert.Equal("整理时间", sent.Instruction);
        Assert.Equal("b", sent.Project.Id);
        Assert.Null(sent.Target.Id);
        Assert.Equal("已选消息", sent.Quote);
        Assert.Empty(vm.Quote);
        Assert.NotNull(vm.ReceiptLink);
    }

    /// <summary>请求尚未返回时重复点击不会投递第二份。空内容不会投递。</summary>
    [Fact]
    public async Task SingleClickSendsOnce()
    {
        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var desktop = new SimulatedDesktop { Reply = reply.Task };
        using var vm = new MainViewModel([desktop], desktop);
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectedProject = vm.Projects[0];
        await Ready(vm);
        vm.SelectedConversation = vm.Conversations[1];
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Empty(desktop.Pending);
        vm.Quote = "发送一次";
        var sending = vm.SendCommand.ExecuteAsync(null);
        Assert.True(vm.Busy);
        Assert.False(vm.SendCommand.CanExecute(null));
        await vm.SendCommand.ExecuteAsync(null);
        reply.SetResult(Guid.NewGuid().ToString());
        await sending;
        Assert.Equal("a-t", Assert.Single(desktop.Pending).Target.Id);
        Assert.Empty(vm.Quote);
    }

    /// <summary>切换客户端后只向所选目标发出一次请求，手动交接仅复制。</summary>
    [Fact]
    public async Task SendsToSelectedAgentOrCopiesText()
    {
        var desktop = new SimulatedDesktop();
        var other = new SimulatedDesktop { Name = "Other" };
        string? copied = null;
        var manual = new EditorHandoff("编辑器", null, text => { copied = text; return Task.CompletedTask; });
        using var vm = new MainViewModel([desktop, other, manual], desktop) { Quote = "第一条" };
        vm.SelectedAgent = other;
        await Ready(vm);
        vm.SelectedProject = vm.Projects[0];
        await Ready(vm);
        vm.SelectedConversation = vm.Conversations[1];
        Assert.Equal("发送", vm.SendLabel);
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Equal("第一条", Assert.Single(other.Pending).Quote);
        Assert.Null(vm.ReceiptLink);

        vm.SelectedAgent = manual;
        await Ready(vm);
        Assert.False(vm.CanSend);
        vm.Quote = "第二条";
        Assert.Equal("复制文本", vm.SendLabel);
        Assert.True(vm.SendCommand.CanExecute(null));
        Assert.Null(copied);
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Contains("第二条", copied);
        Assert.Equal("第二条", vm.Quote);
        Assert.Single(other.Pending);
        Assert.Empty(desktop.Pending);
    }

    /// <summary>验证新建及已有对话仅打开一次精确目标。即使系统打开失败，也不能重发已入队的图文。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QueueOpensExactlyOneDesktopThread(bool opens)
    {
        var id = Guid.NewGuid().ToString();
        var desktop = new SimulatedDesktop { DesktopQueue = true, Reply = Task.FromResult(id) };
        var links = new List<Uri>();
        using var vm = new MainViewModel([desktop], desktop, uri =>
        {
            links.Add(uri);
            return opens ? Task.FromResult(true) : throw new IOException("未注册链接");
        });
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectedProject = vm.Projects[0];
        await Ready(vm);
        vm.SelectedConversation = vm.Conversations[0];
        vm.Quote = "这是模拟引用，禁止放入链接";
        await vm.SendCommand.ExecuteAsync(null);
        Assert.False(vm.Busy);
        Assert.False(vm.Loading);
        Assert.Contains("已入队", vm.Receipt);
        Assert.DoesNotContain("已完成", vm.Receipt);
        Assert.Contains(opens ? "继续对话" : "勿重复发送", vm.Status);
        Assert.Empty(vm.Quote);
        Assert.Null(vm.SelectedConversation);
        Assert.False(vm.SendCommand.CanExecute(null));
        var expected = new Uri($"codex://threads/{id}");
        Assert.Equal(expected, Assert.Single(links));
        Assert.Equal(expected, vm.ReceiptLink);
        Assert.Null(Assert.Single(desktop.Pending).Target.Id);

        vm.SelectedConversation = vm.Conversations.Single(c => c.Id == id);
        vm.Quote = "追加模拟任务";
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Equal(id, desktop.Pending[1].Target.Id);
        Assert.Equal(2, links.Count);
        Assert.Equal(expected, links[1]);
    }

    /// <summary>断线后保存原有草稿，不能自动重试或显示成功。</summary>
    [Fact]
    public async Task KeepsDraftOnFailure()
    {
        var desktop = new SimulatedDesktop { Fail = true };
        using var vm = new MainViewModel([desktop], desktop);
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectedProject = vm.Projects[0];
        await Ready(vm);
        vm.SelectedConversation = vm.Conversations[1];
        vm.Quote = "模拟消息";
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Equal("a-t", Assert.Single(desktop.Pending).Target.Id);
        Assert.Equal("模拟消息", vm.Quote);
        Assert.False(vm.Busy);
        Assert.True(vm.CanSend);
        Assert.True(vm.SendCommand.CanExecute(null));
        Assert.Empty(vm.Receipt);
    }
}
