using System.Diagnostics;
using System.Text;
using System.Text.Json;
using MsgAgentBridge.Presentation.ViewModels;
using MsgAgentBridge.Routing.Models;
using MsgAgentBridge.Tests.Presentation;
using MsgAgentBridge.WorkBuddy.Services;
using Xunit;

namespace MsgAgentBridge.Tests.Routing;

/// <summary>使用合成目录和独立子进程覆盖 CLI 会话核对、消息边界、失败回执和停止等待。</summary>
public sealed class WorkBuddyCliTests
{
    /// <summary>选择时只查安装。校验失败不可执行，成功后重复安装也不得覆盖原文件。</summary>
    [Fact]
    public async Task DetectsWithoutDownloadingAndVerifiesBeforeInstalling()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var bad = new CodeBuddyDownload(true);
            using var client = new HttpClient(bad);
            var setup = new CodeBuddySetup(dir.FullName, dir.FullName, () => null, client);
            var agent = new WorkBuddyCliAgent(dir.FullName, null, setup);
            var other = new SimulatedDesktop();
            using var vm = new MainViewModel([other, agent], other) { Quote = "草稿", SelectedAgent = agent };
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            while (vm.Loading) await Task.Delay(10, limit.Token);
            Assert.True(vm.OfferCodeBuddyInstall);
            Assert.False(vm.ShowProjectPicker);
            Assert.False(vm.CanSend);
            Assert.Equal(0, bad.Count);
            await vm.InstallCodeBuddyCommand.ExecuteAsync(null);
            Assert.Equal(3, bad.Count);
            Assert.Contains("校验未通过", vm.CodeBuddyMessage);
            Assert.True(vm.OfferCodeBuddyInstall);
            Assert.Equal("草稿", vm.Quote);
            Assert.Empty(dir.GetFiles());
            var good = new CodeBuddyDownload(false);
            using var verified = new HttpClient(good);
            var installer = new CodeBuddyInstaller(dir.FullName, verified);
            await installer.InstallAsync(new Progress<string>(), limit.Token);
            await installer.InstallAsync(new Progress<string>(), limit.Token);
            Assert.Equal(3, good.Count);
            Assert.Equal("fixture", File.ReadAllText(installer.Executable));
            Assert.Equal(installer.Executable, setup.Find()!().FileName);
            vm.SelectedAgent = other;
            Assert.False(vm.ShowCodeBuddySetup);
            Assert.True(vm.ShowProjectPicker);
        }
        finally { dir.Delete(true); }
    }

    /// <summary>复用握手成功的替身，分别验证未登录、检测异常、已登录及发送时认证过期，确认保留草稿。</summary>
    [LoopbackFact]
    public async Task ChecksLoginWithoutSendingAndHandlesExpiry()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var id = Seed(dir.FullName);
            var mode = "signed-out";
            var script = Path.Join(Path.GetDirectoryName(Environment.GetEnvironmentVariable("BRIDGE_ACP_FIXTURE")),
                "workbuddy_cli_fixture.py");
            var setup = new CodeBuddySetup(dir.FullName, Path.Join(dir.FullName, "tool"), () => () =>
                new ProcessStartInfo(Environment.GetEnvironmentVariable("BRIDGE_PYTHON")!)
                {
                    ArgumentList = { "-I", script, mode, dir.FullName, id }
                });
            var agent = new WorkBuddyCliAgent(dir.FullName, setup.Find(), setup);
            using var vm = new MainViewModel([agent], new SimulatedDesktop()) { Quote = "样例", Instruction = "整理" };
            await vm.RefreshCommand.ExecuteAsync(null);
            Assert.True(vm.OfferCodeBuddyLogin);
            Assert.Contains("尚未登录", vm.CodeBuddyMessage);
            Assert.False(vm.CanSend);
            mode = "broken";
            await vm.RefreshCommand.ExecuteAsync(null);
            Assert.Contains("无法确认", vm.CodeBuddyMessage);
            mode = "auth";
            await vm.RefreshCommand.ExecuteAsync(null);
            Assert.False(vm.ShowCodeBuddySetup);
            Assert.DoesNotContain("PRIVATE", vm.Status);
            Assert.False(File.Exists(Path.Join(dir.FullName, "started")));
            vm.SelectedProject = Assert.Single(vm.Projects);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (vm.Loading) await Task.Delay(10, limit.Token);
            vm.SelectedConversation = Assert.Single(vm.Conversations);
            Assert.True(vm.CanSend);
            await vm.SendCommand.ExecuteAsync(null);
            Assert.True(vm.OfferCodeBuddyLogin);
            Assert.False(vm.CanSend);
            Assert.Equal("样例", vm.Quote);
            Assert.Equal("整理", vm.Instruction);
            Assert.Single(File.ReadAllLines(Path.Join(dir.FullName, "started")));
        }
        finally { dir.Delete(true); }
    }

    /// <summary>构造单个有标题的对话，另放一条未命名记录模拟桌面列表不可见的 CLI 任务。</summary>
    /// <param name="root">隔离的临时工作目录。</param>
    /// <returns>可与临时项目匹配的唯一目标标识。</returns>
    private static string Seed(string root)
    {
        var dir = Directory.CreateDirectory(Path.Join(root, "projects", "demo"));
        var id = Guid.NewGuid().ToString();
        var hidden = Guid.NewGuid().ToString();
        File.WriteAllText(Path.Join(dir.FullName, id + ".jsonl"),
            JsonSerializer.Serialize(new { sessionId = id, cwd = root, aiTitle = "桌面任务" }));
        File.WriteAllText(Path.Join(dir.FullName, hidden + ".jsonl"),
            JsonSerializer.Serialize(new { sessionId = hidden, cwd = root }));
        return id;
    }

    /// <summary>已有对话须手动选择。发送前移走记录后拒绝启动，即使界面保留旧选择也不重建。</summary>
    [Fact]
    public async Task OnlyOffersExistingThreadsAndRevalidatesBeforeStarting()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var id = Seed(dir.FullName);
            var agent = new WorkBuddyCliAgent(dir.FullName, () => throw new Exception("不应启动"));
            using var vm = new MainViewModel([agent], new SimulatedDesktop()) { Quote = "样例" };
            await vm.RefreshCommand.ExecuteAsync(null);
            var project = Assert.Single(vm.Projects);
            vm.SelectedProject = project;
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (vm.Loading) await Task.Delay(10, limit.Token);
            var thread = Assert.Single(vm.Conversations);
            Assert.Equal(id, thread.Id);
            Assert.False(vm.CanSend);
            Assert.Equal("请选择已有对话。", vm.SendHint);
            vm.SelectedConversation = thread;
            Assert.True(vm.CanSend);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                agent.SendAsync(new Forward(project, new("新建"), "样例", "", []), default));
            File.Delete(Path.Join(dir.FullName, "projects", "demo", id + ".jsonl"));
            await vm.SendCommand.ExecuteAsync(null);
            Assert.Contains("请刷新", vm.Status);
            Assert.Equal("样例", vm.Quote);
            Assert.Empty(vm.Receipt);
        }
        finally { dir.Delete(true); }
    }

    /// <summary>已运行时先离开旧页面，再定位同一标识。首次启动只打开目标，退出时不再发起第二次跳转。</summary>
    [Fact]
    public async Task DesktopNavigationRespectsLifecycle()
    {
        var target = new Uri($"workbuddy-ai://chat/{Guid.NewGuid():D}");
        var links = new List<Uri>();
        Task<bool> Open(Uri uri)
        {
            links.Add(uri);
            return Task.FromResult(true);
        }

        Assert.True(await WorkBuddyDesktop.OpenAsync(target, Open, false, default));
        Assert.Equal(target, Assert.Single(links));
        links.Clear();
        Assert.True(await WorkBuddyDesktop.OpenAsync(target, Open, true, default));
        Assert.Equal([new Uri("workbuddy-ai://home"), target], links);
        links.Clear();
        using var exit = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            WorkBuddyDesktop.OpenAsync(target, uri =>
            {
                exit.Cancel();
                return Open(uri);
            }, true, exit.Token));
        Assert.Equal("home", Assert.Single(links).Host);
    }

    /// <summary>验证 CLI 回执先于导航，关闭自动刷新保留手动入口，打开异常不重发，错误回执不跳转。</summary>
    [LoopbackFact]
    public async Task OnlyOpensTheConfirmedDesktopThread()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var id = Seed(root.FullName);
            var script = Path.Join(Path.GetDirectoryName(Environment.GetEnvironmentVariable("BRIDGE_ACP_FIXTURE")),
                "workbuddy_cli_fixture.py");
            var mode = "success";
            var agent = new WorkBuddyCliAgent(root.FullName, () => new ProcessStartInfo(
                Environment.GetEnvironmentVariable("BRIDGE_PYTHON")!)
            {
                ArgumentList = { "-I", script, mode, root.FullName, id }
            });
            var links = new List<Uri>();
            using var vm = new MainViewModel([agent], new SimulatedDesktop(), uri =>
            {
                links.Add(uri);
                if (mode == "unregistered") throw new IOException("PRIVATE");
                return Task.FromResult(true);
            });
            await vm.RefreshCommand.ExecuteAsync(null);
            vm.SelectedProject = Assert.Single(vm.Projects);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (vm.Loading) await Task.Delay(10, limit.Token);
            Assert.True(vm.ShowWorkBuddyRefresh);
            Assert.True(vm.AutoRefreshWorkBuddy);
            var target = new Uri($"workbuddy-ai://chat/{id}");
            foreach (var scenario in new[] { "success", "unregistered", "disabled", "mismatch" })
            {
                mode = scenario;
                links.Clear();
                vm.AutoRefreshWorkBuddy = mode != "disabled";
                vm.SelectedConversation = Assert.Single(vm.Conversations);
                vm.Quote = "样例";
                vm.Instruction = "整理";
                await vm.SendCommand.ExecuteAsync(null);
                if (mode == "mismatch")
                {
                    Assert.Empty(links);
                    Assert.Null(vm.ReceiptLink);
                    Assert.Empty(vm.Receipt);
                    Assert.Equal("样例", vm.Quote);
                    continue;
                }
                Assert.Equal(target, vm.ReceiptLink);
                Assert.Contains(id, vm.Receipt);
                Assert.Empty(vm.Quote);
                if (mode == "disabled") Assert.Empty(links);
                if (mode == "success") Assert.Equal(target, links.Last());
                if (mode == "unregistered")
                {
                    Assert.Single(links);
                    Assert.Contains("勿重复发送", vm.Status);
                    Assert.DoesNotContain("PRIVATE", vm.Status);
                }
            }
            Assert.Equal(4, File.ReadAllLines(Path.Join(root.FullName, "started")).Length);
        }
        finally { root.Delete(true); }
    }

    /// <summary>同一目标一次只投递一个图文包，只有真实成功事件与正常退出同时出现才接受回执。</summary>
    [LoopbackFact]
    public async Task ChecksSingleDeliveryAndTerminalResult()
    {
        foreach (var mode in new[] { "image", "auth", "partial", "mismatch", "exit", "blocked", "pending" })
        {
            var root = Directory.CreateTempSubdirectory();
            try
            {
                var id = Seed(root.FullName);
                var script = Path.Join(Path.GetDirectoryName(Environment.GetEnvironmentVariable("BRIDGE_ACP_FIXTURE")),
                    "workbuddy_cli_fixture.py");
                var agent = new WorkBuddyCliAgent(root.FullName, () => new ProcessStartInfo(
                    Environment.GetEnvironmentVariable("BRIDGE_PYTHON")!)
                {
                    ArgumentList = { "-I", script, mode, root.FullName, id }
                }) { SetupTimeout = TimeSpan.FromSeconds(mode == "blocked" ? 2 : 10) };
                var project = Assert.Single(await agent.ProjectsAsync(default));
                var target = Assert.Single(await agent.ConversationsAsync(project, default));
                var draft = new Forward(project, target, "样例", "整理", mode == "blocked"
                    ? [new byte[1024 * 1024]] : [Encoding.ASCII.GetBytes("first"), Encoding.ASCII.GetBytes("second")]);
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                if (mode == "image")
                    Assert.Equal(id, await agent.SendAsync(draft, limit.Token));
                else
                {
                    var sending = Task.Run(() => agent.SendAsync(draft, limit.Token));
                    if (mode == "pending")
                    {
                        while (!File.Exists(Path.Join(root.FullName, "started"))) await Task.Delay(10, limit.Token);
                        await limit.CancelAsync();
                    }
                    var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sending);
                    Assert.Contains("避免重复发送", error.Message);
                    Assert.DoesNotContain("PRIVATE", error.Message);
                    if (mode == "auth") Assert.Contains("/login", error.Message);
                    if (mode == "blocked") Assert.Contains("写入超时", error.Message);
                }
                Assert.Single(File.ReadAllLines(Path.Join(root.FullName, "started")));
            }
            finally { root.Delete(true); }
        }
    }
}
