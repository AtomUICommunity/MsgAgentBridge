using System.Diagnostics;
using MsgAgentBridge.Acp.Services;
using MsgAgentBridge.Capture.Models;
using MsgAgentBridge.Routing.Models;
using MsgAgentBridge.Routing.Services;
using Xunit;

namespace MsgAgentBridge.Tests.Routing;

/// <summary>检查多客户端能力、目标隔离和仅手动交接场景。</summary>
public sealed class ClientTests
{
    /// <summary>VS Code 保存的 Windows 盘符会编码为 %3A，远程和网络共享不可当成本地项目。</summary>
    [Fact]
    public void DecodesEditorWorkspacePaths()
    {
        if (OperatingSystem.IsWindows())
            Assert.Equal(@"e:\Projects\A B", EditorHandoff.WorkspacePath(new Uri("file:///e%3A/Projects/A%20B")));
        else
            Assert.Equal("/tmp/A B", EditorHandoff.WorkspacePath(new Uri("file:///tmp/A%20B")));
        Assert.Null(EditorHandoff.WorkspacePath(new Uri("file://server/share/folder")));
        Assert.Null(EditorHandoff.WorkspacePath(new Uri("vscode-remote://example/root")));
    }

    /// <summary>创建仅使用本地协议替身的客户端，任何用户内容都不会经命令行传递。</summary>
    /// <param name="root">本次测试的隔离工作目录。</param>
    /// <param name="mode">模拟协议的能力与终态。</param>
    /// <returns>可通过标准输入输出验证的 ACP 客户端。</returns>
    private static AcpAgent Fake(string root, string mode) => new("Mock", () =>
        new ProcessStartInfo(Environment.GetEnvironmentVariable("BRIDGE_PYTHON")!)
        {
            ArgumentList = { "-I", Environment.GetEnvironmentVariable("BRIDGE_ACP_FIXTURE")!, root, mode }
        }, "test");

    /// <summary>覆盖跨目录同名会话、第二页、按 ID 恢复、图片、权限拒绝和取消。</summary>
    [LoopbackFact]
    public async Task AcpChecksOwnershipAndTerminalState()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var root = Environment.GetEnvironmentVariable("BRIDGE_TEST_HOME")!;
        var agent = Fake(root, "normal");
        var project = Assert.Single(await agent.ProjectsAsync(token));
        var thread = Assert.Single(await agent.ConversationsAsync(project, token));
        Assert.Equal("right", thread.Id);
        var draft = new Forward(project, thread, "模拟文本", "归纳", [[1, 2]]);
        Assert.Equal("right", await agent.SendAsync(draft, token));
        Assert.Equal("created", await agent.SendAsync(draft with { Target = new("新建") }, token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => agent.SendAsync(draft with { Target = new("Mock", "wrong") }, token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Fake(root, "cancel").SendAsync(draft, token));
    }

    /// <summary>仅支持新建的客户端不请求会话历史，遇到图片时不降级发送。</summary>
    [LoopbackFact]
    public async Task AcpHonorsDeclaredCapabilities()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var root = Environment.GetEnvironmentVariable("BRIDGE_TEST_HOME")!;
        var agent = Fake(root, "basic");
        var draft = new Forward(new Project("手选", root), new("新建"), "模拟", "", []);
        Assert.Empty(await agent.ProjectsAsync(timeout.Token));
        Assert.Empty(await agent.ConversationsAsync(draft.Project, timeout.Token));
        Assert.Equal("created", await agent.SendAsync(draft, timeout.Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => agent.SendAsync(draft with { Images = [[1]] }, timeout.Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => agent.SendAsync(draft with { Target = new("历史", "right") }, timeout.Token));
    }

    /// <summary>手动模式输出引用文本，但不能返回已投递状态或无声丢弃图片。</summary>
    [Fact]
    public async Task ManualHandoffIsExplicit()
    {
        string? clipboard = null;
        var agent = new EditorHandoff("模拟", null, text => { clipboard = text; return Task.CompletedTask; });
        var draft = new Forward(new("手选", ""), new("手选"), "模拟资料", "摘要", []);
        Assert.True(agent.Manual);
        Assert.Contains("尚未发送", await agent.SendAsync(draft, default));
        Assert.Contains("quotedChat", clipboard);
        await Assert.ThrowsAsync<InvalidOperationException>(() => agent.SendAsync(draft with { Images = [[1]] }, default));
    }

    /// <summary>验证高 DPI、负坐标和小窗口布局，避免覆盖原生多选按钮。</summary>
    [Fact]
    public void OverlayUsesSpaceToTheLeft()
    {
        Assert.Equal((200, 482), new Toolbar(308, 524).Place(1.5, 0));
        Assert.Equal((-408, 482), new Toolbar(-300, 524).Place(1.5, -1920));
        var above = new Toolbar(50, 524).Place(1.5, 0);
        Assert.True(above.X >= 0 && above.Y + 84 < 465);
    }
}
