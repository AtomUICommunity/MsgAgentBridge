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

    /// <summary>用协议替身验证无 session/list 的桌面服务、启动横幅、图文投递和发送前重新核对目录。</summary>
    /// <returns>完成新建、恢复和目录变更后的拒发检查。</returns>
    [LoopbackFact]
    public async Task UsesLocalOwnershipBeforeAcpLoad()
    {
        var root = Environment.GetEnvironmentVariable("BRIDGE_TEST_HOME")!;
        var project = new Project("测试", root);
        var owner = project;
        var thread = new Conversation("本地会话", "right");
        var agent = new AcpAgent("WorkBuddy", () => new ProcessStartInfo(Environment.GetEnvironmentVariable("BRIDGE_PYTHON")!)
        {
            ArgumentList = { "-I", Environment.GetEnvironmentVariable("BRIDGE_ACP_FIXTURE")!, root, "workbuddy" }
        }, "fixture") { LocalSessions = _ => [(owner, thread)], HasStartupBanner = true };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var draft = new Forward(project, thread, "模拟资料", "摘要", [[1]]);
        Assert.Equal("right", await agent.SendAsync(draft, timeout.Token));
        Assert.Equal("created", await agent.SendAsync(draft with { Target = new("新建") }, timeout.Token));
        owner = new Project("其他", Path.Join(root, "other"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => agent.SendAsync(draft, timeout.Token));
    }
}
