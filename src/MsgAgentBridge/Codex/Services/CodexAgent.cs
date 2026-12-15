using System.Text.Json;
using System.Text.Json.Nodes;
using MsgAgentBridge.Codex.Transport;
using MsgAgentBridge.Routing.Services;
using MsgAgentBridge.Routing.Contracts;
using MsgAgentBridge.Routing.Models;

namespace MsgAgentBridge.Codex.Services;

/// <summary>通过本机 Codex 的同一账号及存储投递，永远不通过窗口标题、焦点或模拟回车选目标。</summary>
public sealed class CodexAgent : ISubmissionAgent
{
    // 不同 app-server 进程可能看不到彼此的活动轮次，额外保护本实例正在处理的对话。
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> active = new();

    /// <inheritdoc/>
    public string Name => "Codex";

    /// <inheritdoc/>
    public string Notice => "图文会保存到目标对话。本次请求使用只读沙箱。";

    /// <summary>读取可选字符串。空值表示协议明确允许的未分配状态。</summary>
    /// <param name="item">服务端元数据。</param>
    /// <param name="key">协议字段。</param>
    /// <returns>字符串内容或空引用。</returns>
    private static string? Field(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) ? value.GetString() : null;

    /// <summary>遍历不透明游标，重复游标代表协议异常，禁止用不完整列表推断归属。</summary>
    /// <param name="server">当前独享的服务端连接。</param>
    /// <param name="method">列表方法。</param>
    /// <param name="args">生成包含一致筛选条件的翻页参数。</param>
    /// <param name="token">取消后不再翻页。</param>
    /// <returns>逐项枚举服务端元数据。</returns>
    private static async IAsyncEnumerable<JsonElement> Pages(AppServer server, string method, Func<string?, JsonObject> args,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        string? cursor = null;
        var seen = new HashSet<string>();
        do
        {
            var page = await server.CallAsync(method, args(cursor), token);
            foreach (var row in page.GetProperty("data").EnumerateArray()) yield return row;
            cursor = Field(page, "nextCursor");
            if (cursor != null && !seen.Add(cursor)) throw new IOException("Codex 返回了重复的分页游标。");
        } while (cursor != null);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<Project>> ProjectsAsync(CancellationToken token)
    {
        using var server = new AppServer();
        await server.ConnectAsync(token);
        var projects = new List<Project>();
        try
        {
            await foreach (var project in Pages(server, "project/list", cursor => new JsonObject { ["cursor"] = cursor, ["limit"] = 100 }, token))
            {
                var id = project.GetProperty("id").GetString();
                if (string.IsNullOrWhiteSpace(id)) continue;
                foreach (var root in project.GetProperty("roots").EnumerateArray())
                {
                    var path = root.GetProperty("path").GetString()!;
                    if (Path.IsPathFullyQualified(path) && Directory.Exists(path))
                        projects.Add(new(Field(project, "name") ?? path, path, id));
                }
            }
        }
        catch (ServerError error) when (error.Code == -32601)
        {
            // 旧版 CLI 没有项目接口，仍可按准确工作目录路由。
        }

        // 桌面端历史线程常只有 cwd。唯一项目根可在同一列表展示两类会话，重名根仍隔离。
        for (int index = 0; index < projects.Count; index++)
        {
            var project = projects[index];
            if (projects.Count(p => p.Matches(project.Root)) == 1)
                projects[index] = project with { IncludeDirectoryThreads = true };
        }
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        await foreach (var item in Pages(server, "thread/list", cursor => Query(cursor, null, null), token))
        {
            var path = Field(item, "cwd");
            if (Field(item, "projectId") == null && path != null && Path.IsPathFullyQualified(path)
                && seen.Add(path) && !projects.Any(p => p.IncludeDirectoryThreads && p.Matches(path)) && Directory.Exists(path))
                projects.Add(new(new DirectoryInfo(path).Name, path));
        }
        return projects;
    }

    /// <summary>只请求当前账号未归档的交互会话。空项目 ID 明确限定为未分配会话。</summary>
    /// <param name="cursor">服务端原样游标。</param>
    /// <param name="project">选定项目，发现目录时为空。</param>
    /// <param name="id">投递前重新检查的会话 ID，普通列表为空。</param>
    /// <returns>精确匹配的列表查询。</returns>
    private static JsonObject Query(string? cursor, Project? project, string? id)
    {
        var args = new JsonObject
        {
            ["cursor"] = cursor, ["limit"] = 100, ["currentAccountOnly"] = true, ["archived"] = false,
            ["useStateDbOnly"] = true, ["sortKey"] = "updated_at", ["cwd"] = project?.Root
        };
        // 缺省 projectId 才会同时返回已分配及未分配的线程；显式 null 仅返回未分配。
        if (id != null || project?.IncludeDirectoryThreads != true) args["projectId"] = project?.Id;
        if (id != null) args["includedThreadIds"] = new JsonArray(id);
        return args;
    }

    /// <summary>即便服务端忽略筛选，也要复核项目 ID、根路径和可选的线程 ID。</summary>
    /// <param name="item">来自列表、读取、新建或恢复响应的线程元数据。</param>
    /// <param name="project">用户确认的项目根。</param>
    /// <param name="id">已有线程必填，创建后由服务端分配。</param>
    /// <returns>全部归属条件满足且不是临时线程时为真。</returns>
    internal static bool Belongs(JsonElement item, Project project, string? id) =>
        !string.IsNullOrWhiteSpace(Field(item, "id")) && (id == null || Field(item, "id") == id)
        && Field(item, "projectId") == project.Id && project.Matches(Field(item, "cwd") ?? "")
        && !(item.TryGetProperty("ephemeral", out var ephemeral) && ephemeral.GetBoolean());

    /// <inheritdoc/>
    public async Task<IReadOnlyList<Conversation>> ConversationsAsync(Project project, CancellationToken token)
    {
        using var server = new AppServer();
        await server.ConnectAsync(token);
        var result = new List<Conversation>();
        await foreach (var row in Pages(server, "thread/list", cursor => Query(cursor, project, null), token))
        {
            bool byDirectory = project.Id != null && project.IncludeDirectoryThreads && Field(row, "projectId") == null;
            if (!Belongs(row, byDirectory ? project with { Id = null } : project, null)) continue;
            var title = (Field(row, "name") ?? Field(row, "preview") ?? "").ReplaceLineEndings(" ").Trim();
            title = title.Length == 0 ? "未命名对话" : title[..Math.Min(60, title.Length)];
            result.Add(new((byDirectory ? "按目录匹配 · " : "") + title, Field(row, "id")) { DirectoryOnly = byDirectory });
        }
        return result;
    }

    /// <summary>在发送前验证远端当前归属，拒绝活跃、异常或重定向的会话，绝不自动改发新对话。</summary>
    /// <param name="row">最新服务端线程。</param>
    /// <param name="draft">已确认的去向。</param>
    /// <returns>经核对的线程 ID。</returns>
    private static string Check(JsonElement row, Forward draft)
    {
        if (!Belongs(row, draft.Project, draft.Target.Id))
            throw new InvalidOperationException("对话或项目归属已改变，请重新选择。");
        if (row.GetProperty("status").GetProperty("type").GetString() is not ("idle" or "notLoaded"))
            throw new InvalidOperationException("此对话正在处理任务或状态异常，未发送。可新建对话或稍后再试。");
        return Field(row, "id")!;
    }

    /// <summary>将原文封装为独立 JSON 数据，图片通过内联数据传递，避免换文件和引用逃逸。</summary>
    /// <param name="draft">内存快照，文本与图片至少一项非空。</param>
    /// <returns>按预览顺序排列的输入项。</returns>
    internal static JsonArray Input(Forward draft)
    {
        string text = QuotedPrompt.Build(draft);
        var inputs = new JsonArray(new JsonObject
        {
            ["type"] = "text", ["text"] = text, ["text_elements"] = new JsonArray()
        });
        foreach (var image in draft.Images)
            inputs.Add((JsonNode)new JsonObject { ["type"] = "image", ["url"] = "data:image/png;base64," + Convert.ToBase64String(image) });
        return inputs;
    }

    /// <inheritdoc/>
    public async Task<string> SendAsync(Forward draft, CancellationToken token)
    {
        var submission = await SubmitAsync(draft, token, token);
        await submission.Completion;
        return submission.ThreadId;
    }

    /// <summary>恢复或创建目标对话，确认归属和空闲状态后才允许发送图文。</summary>
    private static async Task<string> PrepareAsync(AppServer server, Forward draft, CancellationToken token)
    {
        var project = draft.Project;
        if (!Path.IsPathFullyQualified(project.Root) || !Directory.Exists(project.Root))
            throw new InvalidOperationException("项目目录不可用。");
        await server.ConnectAsync(token);
        if (project.Id is { } projectId)
        {
            var result = await server.CallAsync("project/read", new JsonObject { ["projectId"] = projectId }, token);
            var current = result.GetProperty("project");
            if (Field(current, "id") != projectId || Field(current, "name") != project.Name ||
                !current.GetProperty("roots").EnumerateArray().Any(root => project.Matches(Field(root, "path") ?? "")))
                throw new InvalidOperationException("项目已变更，请刷新项目列表。");
        }

        JsonElement response;
        if (draft.Target.Id is { } threadId)
        {
            if (draft.Target.DirectoryOnly)
            {
                if (project.Id == null || !project.IncludeDirectoryThreads)
                    throw new InvalidOperationException("此项目不允许匹配目录对话。");
                // 只调整元数据校验条件，绝不将旧对话迁移或绑定到新项目。
                project = project with { Id = null, IncludeDirectoryThreads = false };
                draft = draft with { Project = project };
            }
            // 先在当前账号未归档列表核对，再读线程本身。恢复时不覆盖 cwd，避免掩盖错误归属。
            var page = await server.CallAsync("thread/list", Query(null, project, threadId), token);
            var match = page.GetProperty("data").EnumerateArray().FirstOrDefault(t => Belongs(t, project, threadId));
            if (match.ValueKind == JsonValueKind.Undefined)
                throw new InvalidOperationException("原对话已归档、移动或不可用。");
            Check(match, draft);
            var read = await server.CallAsync("thread/read", new JsonObject { ["threadId"] = threadId, ["includeTurns"] = false }, token);
            Check(read.GetProperty("thread"), draft);
            response = await server.CallAsync("thread/resume", new JsonObject { ["threadId"] = threadId, ["excludeTurns"] = true }, token);
        }
        else
        {
            response = await server.CallAsync("thread/start", new JsonObject
            {
                ["cwd"] = project.Root, ["projectId"] = project.Id, ["ephemeral"] = false,
                ["sandbox"] = "read-only", ["approvalPolicy"] = "never"
            }, token);
        }
        var id = Check(response.GetProperty("thread"), draft);
        if (Field(response, "cwd") is { } cwd && !project.Matches(cwd))
            throw new InvalidOperationException("服务端工作目录与目标不符。");
        return id;
    }

    /// <inheritdoc/>
    public async Task<Submission> SubmitAsync(Forward draft, CancellationToken token, CancellationToken lifetime)
    {
        var input = Input(draft);
        if (draft.Target.Id is { } selected && active.ContainsKey(selected))
            throw new InvalidOperationException("此对话仍在处理上一条消息，未发送。可新建对话或稍后再试。");

        var server = new AppServer();
        string? reserved = null;
        bool transferred = false;
        try
        {
            var id = await PrepareAsync(server, draft, token);
            if (!active.TryAdd(id, 0))
                throw new InvalidOperationException("此对话仍在处理上一条消息，未发送。可新建对话或稍后再试。");
            reserved = id;
            token.ThrowIfCancellationRequested();
            lifetime.ThrowIfCancellationRequested();

            // 写出后断线可能已经送达。只有匹配本次请求的有效回执才允许清空草稿。
            try
            {
                var started = await server.CallAsync("turn/start", new JsonObject
                {
                    ["threadId"] = id, ["input"] = input, ["approvalPolicy"] = "never",
                    ["sandboxPolicy"] = new JsonObject { ["type"] = "readOnly", ["networkAccess"] = false }
                }, token);
                var turn = started.GetProperty("turn");
                var turnId = Field(turn, "id");
                if (string.IsNullOrWhiteSpace(turnId)) throw new IOException("缺少轮次标识。");
                var status = Field(turn, "status");
                if (status == "completed") return new(id, Task.CompletedTask);
                if (status != "inProgress") throw new IOException($"轮次未完成（{status}）。");

                // 连接属于本次轮次。提前释放会关闭 stdio 并终止仍在生成的任务。
                var completion = Task.Run(() => FinishAsync(server, id, turnId, lifetime));
                transferred = true;
                return new(id, completion);
            }
            catch (Exception e)
            {
                throw new InvalidOperationException($"请先核对对话 {id}，避免重复发送。{(e is IOException or ServerError ? e.Message : "未确认接收。")}", e);
            }
        }
        finally
        {
            if (!transferred)
            {
                if (reserved != null) active.TryRemove(reserved, out _);
                server.Dispose();
            }
        }
    }

    /// <summary>保持接收回执对应的连接，消费通知并拒绝交互请求。只释放本次轮次占用的资源。</summary>
    private async Task FinishAsync(AppServer server, string id, string turnId, CancellationToken lifetime)
    {
        try
        {
            using (server)
            {
                var status = await server.WaitAsync(id, turnId, lifetime);
                if (status != "completed") throw new IOException($"轮次未完成（{status}）。");
            }
        }
        catch (Exception e)
        {
            throw new InvalidOperationException($"Codex 已接收，请核对对话 {id}。{(e is IOException ? e.Message : "未确认完成。")}", e);
        }
        finally { active.TryRemove(id, out _); }
    }
}
