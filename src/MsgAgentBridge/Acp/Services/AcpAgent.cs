using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using MsgAgentBridge.Acp.Transport;
using MsgAgentBridge.Routing.Contracts;
using MsgAgentBridge.Routing.Models;
using MsgAgentBridge.Routing.Services;

namespace MsgAgentBridge.Acp.Services;

/// <summary>通用 ACP v1 适配器，按客户端声明的能力启用历史会话和图片。</summary>
/// <param name="name">显示名称。</param>
/// <param name="launch">每次调用均产生独立启动配置，未安装时为空。</param>
/// <param name="command">用于向用户说明缺少的启动命令。</param>
internal sealed class AcpAgent(string name, Func<ProcessStartInfo>? launch, string command) : IAgent
{
    /// <inheritdoc/>
    public string Name => name;

    /// <inheritdoc/>
    public bool IsAvailable => launch != null;

    /// <summary>客户端没有 session/list 时使用的本地会话索引。每次发送前重新读取，禁止复用界面快照。</summary>
    internal Func<CancellationToken, IReadOnlyList<(Project Project, Conversation Thread)>>? LocalSessions { get; init; }

    /// <summary>仅对会在握手前打印服务信息的启动方式允许跳过有限行数的非协议文本。</summary>
    internal bool HasStartupBanner { get; init; }

    /// <inheritdoc/>
    public string Label => launch == null ? $"{Name} · 未检测到" : $"{Name} · ACP";

    /// <inheritdoc/>
    public string Notice => launch == null ? $"未找到 {command}，请安装并登录后重启应用。" :
        HasStartupBanner ? "通过桌面版内置 CLI 发送，临时启动本机服务。请先登录，已授权的工具仍可运行。" :
        "使用该 Agent 的本地权限配置。桥接器拒绝新增授权，不会禁用客户端已经允许的工具。";

    /// <summary>启动固定客户端，若用户已选定目录，则将其作为工作目录。</summary>
    /// <param name="project">精确工作目录，项目发现时为空。</param>
    /// <returns>需要由调用者释放的本地连接。</returns>
    private AcpConnection Connect(Project? project)
    {
        if (launch == null) throw new InvalidOperationException(Notice);
        var start = launch();
        if (project != null)
        {
            if (project.Id != null || !Path.IsPathFullyQualified(project.Root) || !Directory.Exists(project.Root))
                throw new InvalidOperationException("目标目录不可用，请重新选择。");
            start.WorkingDirectory = project.Root;
        }
        return new AcpConnection(start) { HasStartupBanner = HasStartupBanner };
    }

    /// <summary>分页枚举元数据，不能相信服务端自动按路径筛选，必须再次核对工作目录。</summary>
    /// <param name="connection">完成握手的连接。</param>
    /// <param name="project">目标目录，枚举所有项目时为空。</param>
    /// <param name="token">取消后不再发送翻页请求。</param>
    /// <returns>只产生有稳定 ID 和绝对工作目录的条目。</returns>
    private static async IAsyncEnumerable<JsonElement> Sessions(AcpConnection connection, Project? project,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        if (!connection.CanList) yield break;
        var args = new JsonObject();
        if (project != null) args["cwd"] = project.Root;
        var seen = new HashSet<string>();
        while (true)
        {
            var result = await connection.RequestAsync("session/list", args.DeepClone().AsObject(), token);
            foreach (var item in result.GetProperty("sessions").EnumerateArray())
            {
                if (!item.TryGetProperty("cwd", out var cwd) || cwd.GetString() is not { } path ||
                    !Path.IsPathFullyQualified(path) || project != null && !project.Matches(path) ||
                    !item.TryGetProperty("sessionId", out var id) || string.IsNullOrWhiteSpace(id.GetString())) continue;
                yield return item;
            }
            if (!result.TryGetProperty("nextCursor", out var next) || next.GetString() is not { Length: > 0 } cursor) yield break;
            if (!seen.Add(cursor)) throw new IOException("客户端分页重复，请刷新。");
            args["cursor"] = cursor;
        }
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<Project>> ProjectsAsync(CancellationToken token)
    {
        // 客户端已有本地索引时，浏览项目无需启动临时服务或访问网络。
        if (LocalSessions != null)
            return LocalSessions(token).Select(s => s.Project).DistinctBy(p => Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(p.Root)), OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
        using var connection = Connect(null);
        await connection.InitializeAsync(token);
        var projects = new List<Project>();
        await foreach (var session in Sessions(connection, null, token))
        {
            var root = session.GetProperty("cwd").GetString()!;
            if (!projects.Any(p => p.Matches(root)) && Directory.Exists(root))
                projects.Add(new(new DirectoryInfo(root).Name, root));
        }
        return projects;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<Conversation>> ConversationsAsync(Project project, CancellationToken token)
    {
        if (LocalSessions != null)
            return LocalSessions(token).Where(s => project.Matches(s.Project.Root)).Select(s => s.Thread).ToArray();
        using var connection = Connect(project);
        await connection.InitializeAsync(token);
        var threads = new List<Conversation>();
        if (!connection.CanLoad) return threads;
        await foreach (var session in Sessions(connection, project, token))
        {
            var title = session.TryGetProperty("title", out var name) ? name.GetString() : null;
            threads.Add(new(title?.ReplaceLineEndings(" ") ?? "未命名对话", session.GetProperty("sessionId").GetString()));
        }
        return threads;
    }

    /// <inheritdoc/>
    public async Task<string> SendAsync(Forward draft, CancellationToken token)
    {
        var text = QuotedPrompt.Build(draft);
        using var connection = Connect(draft.Project);
        await connection.InitializeAsync(token);
        if (!connection.CanSendImages && draft.Images.Count != 0)
            throw new InvalidOperationException("当前客户端未声明图片能力，未发送任何内容。");
        var cwd = draft.Project.Root;
        var mcpServers = new JsonArray();
        string sessionId;
        if (draft.Target.Id is { } selected)
        {
            if (!connection.CanLoad || (!connection.CanList && LocalSessions == null))
                throw new InvalidOperationException("该客户端不支持核对并恢复已有会话。");
            var matches = 0;
            if (LocalSessions != null)
                matches = LocalSessions(token).Count(s => s.Thread.Id == selected && draft.Project.Matches(s.Project.Root));
            else
                await foreach (var row in Sessions(connection, draft.Project, token))
                    if (row.GetProperty("sessionId").GetString() == selected) matches++;
            if (matches != 1) throw new InvalidOperationException("无法唯一核对该对话的目录归属，已停止发送。");
            var loaded = await connection.RequestAsync("session/load", new JsonObject { ["sessionId"] = selected, ["cwd"] = cwd, ["mcpServers"] = mcpServers }, token);
            if (loaded.TryGetProperty("sessionId", out var resumed) && resumed.GetString() != selected ||
                loaded.TryGetProperty("cwd", out var actual) && !draft.Project.Matches(actual.GetString() ?? ""))
                throw new InvalidOperationException("客户端恢复了不同的会话或目录，已停止发送。");
            sessionId = selected;
        }
        else
        {
            var created = await connection.RequestAsync("session/new", new JsonObject { ["cwd"] = cwd, ["mcpServers"] = mcpServers }, token);
            sessionId = created.GetProperty("sessionId").GetString()!;
            if (string.IsNullOrWhiteSpace(sessionId) ||
                created.TryGetProperty("cwd", out var actual) && !draft.Project.Matches(actual.GetString() ?? ""))
                throw new InvalidOperationException("客户端未确认新对话或返回了不同目录。");
        }
        var prompt = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text });
        foreach (var image in draft.Images)
            prompt.Add((JsonNode)new JsonObject { ["type"] = "image", ["mimeType"] = "image/png", ["data"] = Convert.ToBase64String(image) });
        try
        {
            var result = await connection.RequestAsync("session/prompt", new JsonObject { ["sessionId"] = sessionId, ["prompt"] = prompt }, token);
            if (result.GetProperty("stopReason").GetString() != "end_turn") throw new IOException("轮次未正常结束。");
            return sessionId;
        }
        catch (Exception error)
        {
            throw new InvalidOperationException($"未确认完成，请先核对 {Name} 对话 {sessionId}，避免重复发送。", error);
        }
    }
}
