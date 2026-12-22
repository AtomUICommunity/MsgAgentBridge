using System.Diagnostics;
using System.Text.Json;
using MsgAgentBridge.Acp.Services;
using MsgAgentBridge.Codex.Services;
using MsgAgentBridge.Presentation.ViewModels;
using MsgAgentBridge.Routing.Models;
using MsgAgentBridge.Routing.Services;
using MsgAgentBridge.Tests.Presentation;
using MsgAgentBridge.WorkBuddy.Services;
using Xunit;

namespace MsgAgentBridge.Tests.Routing;

/// <summary>使用临时安装布局与合成元数据验证 WorkBuddy 发现、默认选择和会话归属。</summary>
public sealed class WorkBuddyTests
{
    /// <summary>默认跳过未安装的 Codex 和 ACP，保留可用客户端的原有优先级，无安装时仅复制。</summary>
    [Fact]
    public void SelectsFirstAvailableClient()
    {
        var importer = new SimulatedDesktop();
        var codex = new CodexAgent { IsAvailable = false };
        var absent = new AcpAgent("WorkBuddy", null, "missing");
        var installed = new AcpAgent("WorkBuddy", () => throw new InvalidOperationException(), "fixture");
        var copy = new EditorHandoff("其他客户端", null, _ => Task.CompletedTask);
        using var workBuddy = new MainViewModel([codex, installed, copy], importer);
        using var manual = new MainViewModel([codex, absent, copy], importer);
        using var both = new MainViewModel([importer, installed, copy], importer);
        Assert.Same(installed, workBuddy.SelectedAgent);
        Assert.Same(copy, manual.SelectedAgent);
        Assert.Same(importer, both.SelectedAgent);
        Assert.Contains("未检测到", codex.Label);
        Assert.True(AgentCatalog.Create(_ => Task.CompletedTask).First().IsAvailable);
    }

    /// <summary>验证含空格的安装目录、随包 Node 标记、真实项目分组及损坏或重复会话的隔离。</summary>
    /// <returns>完成本地列表与取消检查，不运行占位程序。</returns>
    [Fact]
    public async Task DiscoversDesktopAndReadsVerifiedSessions()
    {
        var temp = Directory.CreateTempSubdirectory("WorkBuddy Test ");
        try
        {
            var home = temp.FullName;
            var app = Path.Join(home, "WorkBuddyAI.exe");
            var resources = OperatingSystem.IsMacOS() ? Path.Join(home, "Resources") : Path.Join(home, "resources");
            if (OperatingSystem.IsMacOS()) app = Path.Join(home, "MacOS", "WorkBuddy AI");
            var cli = Path.Join(resources, "app.asar.unpacked", "cli");
            var data = Path.Join(home, ".workbuddy-ai");
            var versions = Path.Join(data, "binaries", "node", "versions");
            var runtime = Path.Join(versions, "22.22.2-6", OperatingSystem.IsWindows() ? "node.exe" : "bin/node");
            foreach (var file in new[] { app, Path.Join(cli, "bin", "codebuddy"), Path.Join(cli, "product.json"),
                         Path.Join(cli, "dist", "codebuddy-lite-wb.mjs"), runtime })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, "");
            }
            var current = Path.Join(versions, "current");
            File.WriteAllText(current, "../22.22.2-6");
            Assert.Null(WorkBuddyClient.FromDesktop(app, home, null));
            File.WriteAllText(current, "22.22.2-6");
            var agent = Assert.IsType<AcpAgent>(WorkBuddyClient.FromDesktop(app, home, null));
            Assert.True(agent.IsAvailable);
            var start = agent.CreateStartInfo(new Project("项目", home));
            Assert.Equal(runtime, start.FileName);
            Assert.Equal(home, start.WorkingDirectory);
            Assert.Equal(Path.Join(cli, "bin", "codebuddy"), Path.GetFullPath(start.ArgumentList[0]));
            Assert.Equal(new[] { "--serve", "--acp", "--host", "127.0.0.1", "--auth", "password" },
                start.ArgumentList.Skip(1));
            Assert.Equal("1", start.Environment["CODEBUDDY_FORCE_LITE_WB_BUNDLE"]);
            Assert.Equal(data, start.Environment["WORKBUDDY_CONFIG_DIR"]);
            Assert.True(agent.HasStartupBanner);
            Assert.True(agent.AllowStringIds);
            Assert.Equal(TimeSpan.FromSeconds(30), agent.SetupTimeout);
            foreach (var entry in new[] { "codebuddy-headless.js", "codebuddy.js" })
            {
                var bundle = Path.Join(cli, "dist", entry);
                File.WriteAllText(bundle, "");
                var full = Assert.IsType<AcpAgent>(WorkBuddyClient.FromDesktop(app, home, null));
                var direct = full.CreateStartInfo(new Project("项目", home));
                Assert.Equal(new[] { start.ArgumentList[0], "--acp" }, direct.ArgumentList);
                Assert.False(direct.Environment.ContainsKey("CODEBUDDY_FORCE_LITE_WB_BUNDLE"));
                Assert.Equal(data, direct.Environment["WORKBUDDY_CONFIG_DIR"]);
                Assert.Equal(Path.Join(cli, "product.json"), Path.GetFullPath(direct.Environment["ACC_PRODUCT_CONFIG_PATH"]!));
                Assert.False(full.HasStartupBanner);
                Assert.Equal(agent.SetupTimeout, full.SetupTimeout);
                File.Delete(bundle);
            }
            var first = Directory.CreateDirectory(Path.Join(data, "projects", "one"));
            var second = Directory.CreateDirectory(Path.Join(data, "projects", "two"));
            var id = Guid.NewGuid().ToString();
            var record = JsonSerializer.Serialize(new { sessionId = id, cwd = home, aiTitle = "任务\n一" });
            File.WriteAllText(Path.Join(first.FullName, id + ".jsonl"), "{\"type\":\"session-meta\"}\n" + record);
            File.WriteAllText(Path.Join(first.FullName, Guid.NewGuid() + ".jsonl"), record);
            File.WriteAllText(Path.Join(first.FullName, Guid.NewGuid() + ".jsonl"), "{");
            var project = Assert.Single(await agent.ProjectsAsync(default));
            Assert.True(project.Matches(home));
            var thread = Assert.Single(await agent.ConversationsAsync(project, default));
            Assert.Equal(id, thread.Id);
            Assert.Equal("任务 一", thread.Title);
            Assert.Empty(await agent.ConversationsAsync(new Project("子目录", data), default));
            File.WriteAllText(Path.Join(second.FullName, id + ".jsonl"), record);
            Assert.Empty(await agent.ProjectsAsync(default));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => agent.ProjectsAsync(new CancellationToken(true)));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private static AcpAgent Fixture(string root, string mode, Func<Project> owner, TimeSpan? setupTimeout = null) =>
        new("WorkBuddy", () => new ProcessStartInfo(Environment.GetEnvironmentVariable("BRIDGE_PYTHON")!)
        {
            ArgumentList = { "-I", Environment.GetEnvironmentVariable("BRIDGE_ACP_FIXTURE")!, root, mode }
        }, "fixture")
        {
            LocalSessions = _ => [(owner(), new Conversation("本地会话", "right"))],
            HasStartupBanner = mode != "workbuddy-text",
            AllowStringIds = true,
            SetupTimeout = setupTimeout ?? TimeSpan.FromSeconds(10)
        };

    /// <summary>用协议替身验证无 session/list 的桌面服务、启动横幅、图文投递和发送前重新核对目录。</summary>
    /// <returns>完成新建、恢复和目录变更后的拒发检查。</returns>
    [LoopbackFact]
    public async Task UsesLocalOwnershipBeforeAcpLoad()
    {
        var root = Environment.GetEnvironmentVariable("BRIDGE_TEST_HOME")!;
        var project = new Project("测试", root);
        var owner = project;
        var thread = new Conversation("本地会话", "right");
        var agent = Fixture(root, "workbuddy", () => owner);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var draft = new Forward(project, thread, "模拟资料", "摘要", [[1]]);
        Assert.Equal("right", await agent.SendAsync(draft, timeout.Token));
        Assert.Equal("created", await agent.SendAsync(draft with { Target = new("新建") }, timeout.Token));
        Assert.Equal("right", await Fixture(root, "workbuddy-quiet", () => owner).SendAsync(draft, timeout.Token));
        owner = new Project("其他", Path.Join(root, "other"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => agent.SendAsync(draft, timeout.Token));
    }

    /// <summary>通过发送命令走完整的文字投递流程，区分新建、恢复及完成后的未选择状态。</summary>
    [LoopbackFact]
    public async Task SendsTextToExplicitNewAndExistingSessions()
    {
        var root = Environment.GetEnvironmentVariable("BRIDGE_TEST_HOME")!;
        var agent = Fixture(root, "workbuddy-text", () => new Project("测试", root));
        using var vm = new MainViewModel([agent], new SimulatedDesktop());
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await vm.RefreshCommand.ExecuteAsync(null).WaitAsync(limit.Token);
        vm.SelectedProject = Assert.Single(vm.Projects);
        while (vm.Loading) await Task.Delay(10, limit.Token);
        foreach (var (index, expected) in new[] { (0, "created"), (1, "right") })
        {
            vm.Quote = "text-" + expected;
            Assert.Null(vm.SelectedConversation);
            Assert.False(vm.CanSend);
            Assert.False(vm.SendCommand.CanExecute(null));
            vm.SelectedConversation = vm.Conversations[index];
            Assert.True(vm.CanSend);
            Assert.True(vm.SendCommand.CanExecute(null));
            await vm.SendCommand.ExecuteAsync(null).WaitAsync(limit.Token);
            Assert.EndsWith(expected, vm.Receipt);
            Assert.Empty(vm.Quote);
            Assert.Null(vm.SelectedConversation);
            Assert.False(vm.Busy);
            Assert.False(vm.CanStopSending);
            Assert.False(vm.SendCommand.CanExecute(null));
        }
    }

    /// <summary>初始化、建会、恢复分别超时，进程不关闭输出管道时也必须退出等待，且不能提交任务。</summary>
    [LoopbackFact]
    public async Task StopsUnresponsiveSetupAtEachStage()
    {
        var root = Environment.GetEnvironmentVariable("BRIDGE_TEST_HOME")!;
        var project = new Project("测试", root);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        foreach (var (method, stage) in new[] { ("initialize", "握手"), ("session/new", "新建"), ("session/load", "恢复") })
        {
            var agent = Fixture(root, "workbuddy-stall-" + method, () => project, TimeSpan.FromSeconds(2));
            var target = new Conversation("测试", method == "session/load" ? "right" : null);
            var draft = new Forward(project, target, "样例", "", []);
            var error = await Assert.ThrowsAsync<TimeoutException>(() => agent.SendAsync(draft, limit.Token).WaitAsync(limit.Token));
            Assert.Contains(stage, error.Message);
            Assert.Contains("未发送任务", error.Message);
        }
    }

    /// <summary>图文写入被管道阻塞时应回收子进程，不能宣称未发送或自动重试。</summary>
    [LoopbackFact]
    public async Task StopsBlockedImageWrite()
    {
        var root = Environment.GetEnvironmentVariable("BRIDGE_TEST_HOME")!;
        var project = new Project("测试", root);
        var agent = Fixture(root, "workbuddy-block-write", () => project, TimeSpan.FromSeconds(2));
        var draft = new Forward(project, new("新建"), "样例", "", [new byte[4 * 1024 * 1024]]);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => agent.SendAsync(draft, limit.Token).WaitAsync(limit.Token));
        Assert.IsType<TimeoutException>(error.InnerException);
        Assert.Contains("写入超时", error.Message);
        Assert.Contains("避免重复发送", error.Message);
    }

    /// <summary>从界面命令发起发送，只有完成回包可以清空预览。写入后停止等待须保留草稿并提示核对。</summary>
    [LoopbackFact]
    public async Task StopsPendingPromptWithoutClaimingSuccess()
    {
        var root = Environment.GetEnvironmentVariable("BRIDGE_TEST_HOME")!;
        var agent = Fixture(root, "workbuddy-pending", () => new Project("测试", root));
        using var vm = new MainViewModel([agent], new SimulatedDesktop()) { Quote = "样例", Instruction = "整理" };
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectedProject = Assert.Single(vm.Projects);
        while (vm.Loading) await Task.Delay(10, limit.Token);
        vm.SelectedConversation = vm.Conversations[0];
        var updated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(vm.Status) && vm.Status.Contains("已返回会话更新")) updated.TrySetResult();
        };
        var sending = vm.SendCommand.ExecuteAsync(null);
        await updated.Task.WaitAsync(limit.Token);
        Assert.True(vm.Busy);
        Assert.True(vm.CanStopSending);
        Assert.False(vm.SendCommand.CanExecute(null));
        await vm.StopSendingCommand.ExecuteAsync(null).WaitAsync(limit.Token);
        await sending.WaitAsync(limit.Token);
        Assert.False(vm.Busy);
        Assert.False(vm.CanStopSending);
        Assert.Empty(vm.Receipt);
        Assert.Equal("样例", vm.Quote);
        Assert.Equal("整理", vm.Instruction);
        Assert.True(vm.CanSend);
        Assert.True(vm.SendCommand.CanExecute(null));
        Assert.Contains("未确认完成", vm.Status);
        Assert.Contains("created", vm.Status);
        Assert.Contains("避免重复发送", vm.Status);
    }
}
