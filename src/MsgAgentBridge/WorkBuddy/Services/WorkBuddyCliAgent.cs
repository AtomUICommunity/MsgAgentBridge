using System.Diagnostics;
using System.Text.Json.Nodes;
using MsgAgentBridge.Routing.Contracts;
using MsgAgentBridge.Routing.Models;
using MsgAgentBridge.Routing.Services;
using MsgAgentBridge.WorkBuddy.Transport;

namespace MsgAgentBridge.WorkBuddy.Services;

/// <summary>使用单独登录的 CodeBuddy CLI 新建或续发 WorkBuddy AI 对话。</summary>
/// <param name="data">WorkBuddy AI 的本机数据根目录。</param>
/// <param name="launch">由已安装的官方入口生成的启动配置。为空时仅显示安装说明。</param>
/// <param name="setup">桌面端的检测、安装和登录服务。协议测试可以直接提供固定入口。</param>
internal sealed class WorkBuddyCliAgent(string data, Func<ProcessStartInfo>? launch, CodeBuddySetup? setup = null) : ICancelableAgent
{
    private readonly WorkBuddySessions sessions = new(Path.Join(data, "projects"), requireTitle: true);

    /// <summary>仅在用户选择独立 CLI 时使用的配置服务。</summary>
    internal CodeBuddySetup? Setup => setup;

    /// <summary>最近一次检测确认的启动入口。重检时由界面线程替换，不切换正在发送的进程。</summary>
    internal Func<ProcessStartInfo>? Launcher { get; set; } = launch;

    /// <inheritdoc/>
    public string Name => "WorkBuddy AI";

    /// <inheritdoc/>
    public string Label => "WorkBuddy AI · CLI";

    /// <inheritdoc/>
    public bool IsAvailable => Launcher != null && (setup == null || Directory.Exists(data));

    /// <inheritdoc/>
    public bool CanCreateConversation => Index != null && setup != null;

    /// <summary>仅在登录检测及桌面归属核对均通过时提供。新建成功前不修改桌面记录。</summary>
    internal WorkBuddyIndex? Index { get; set; }

    /// <inheritdoc/>
    public string Notice => !IsAvailable ? "请先完成 WorkBuddy AI 和 CodeBuddy CLI 的准备工作。"
        : CanCreateConversation ? "执行进度在此显示。提前打开 WorkBuddy 对话可能误显示「任务被中断」。"
        : "当前仅可续发。新建需要 Windows、兼容的桌面索引和与 CLI 匹配的单一桌面账号。";

    /// <summary>限制输入管道写入时间，后续初始化与执行分别计时。</summary>
    internal TimeSpan SetupTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <inheritdoc/>
    public Task<IReadOnlyList<Project>> ProjectsAsync(CancellationToken token) =>
        Task.FromResult<IReadOnlyList<Project>>(sessions.Read(token, Index).Select(s => s.Project)
            .DistinctBy(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p.Root)),
                OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray());

    /// <inheritdoc/>
    public Task<IReadOnlyList<Conversation>> ConversationsAsync(Project project, CancellationToken token) =>
        Task.FromResult<IReadOnlyList<Conversation>>(sessions.Read(token, Index)
            .Where(s => project.Matches(s.Project.Root)).Select(s => s.Thread).ToArray());

    /// <inheritdoc/>
    public Task<string> SendAsync(Forward draft, CancellationToken token) => SendAsync(draft, token, null);

    /// <inheritdoc/>
    public Task<string> SendAsync(Forward draft, CancellationToken token, IProgress<string>? progress) =>
        SendTurnAsync(draft, Guid.NewGuid(), token, progress);

    /// <summary>新建使用本轮预分配的标识，续发只取用户明确选中的会话。绝不沿用桌面当前页。</summary>
    /// <param name="draft">点击发送时冻结的目标与图文。</param>
    /// <param name="newId">仅新建时使用的随机标识，供界面在收到回执前展示。</param>
    /// <param name="token">本轮停止信号。</param>
    /// <param name="progress">仅报告阶段与字数。</param>
    internal async Task<string> SendTurnAsync(Forward draft, Guid newId, CancellationToken token, IProgress<string>? progress)
    {
        token.ThrowIfCancellationRequested();
        var create = Launcher ?? throw new InvalidOperationException(Notice);
        if (draft.LocalFiles.Count != 0) throw new InvalidOperationException("本机文件引用仅支持 Codex。");
        progress?.Report("正在核对 WorkBuddy AI 对话归属…");
        var index = Index;
        bool creating = draft.Target.Id == null;
        var id = draft.Target.Id ?? newId.ToString("D");
        if (creating)
        {
            using var verify = CancellationTokenSource.CreateLinkedTokenSource(token);
            verify.CancelAfter(SetupTimeout);
            if (index == null || setup == null || !Path.IsPathFullyQualified(draft.Project.Root) ||
                draft.Project.Root.StartsWith(@"\\") || draft.Project.Root.StartsWith("//") ||
                !Directory.Exists(draft.Project.Root) || !index.Available(await setup.GetUserAsync(create, verify.Token)))
                throw new InvalidOperationException("无法核对新建目录或桌面账号，请刷新并检查 WorkBuddy AI 与 CLI 的登录状态。");
        }
        // 拒绝已移动、重复或不属于当前目录的会话，不允许续发失败后改为新建。
        else if (sessions.Read(token, index).Count(s => s.Thread.Id == id && draft.Project.Matches(s.Project.Root)) != 1)
            throw new InvalidOperationException("请刷新并选择当前项目中已有标题的 WorkBuddy AI 对话。");

        var content = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = QuotedPrompt.Build(draft) });
        foreach (var image in draft.Images)
        {
            token.ThrowIfCancellationRequested();
            content.Add((JsonNode)new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject
                {
                    ["type"] = "base64", ["media_type"] = "image/png", ["data"] = Convert.ToBase64String(image)
                }
            });
        }
        var input = new JsonObject
        {
            ["type"] = "user", ["message"] = new JsonObject { ["role"] = "user", ["content"] = content }
        };

        // 仅覆盖本次子进程的数据目录，不读取凭据，不从项目加载授权配置，也不授予无人值守的工具权限。
        var start = create();
        start.WorkingDirectory = draft.Project.Root;
        start.Environment["CODEBUDDY_CONFIG_DIR"] = data;
        foreach (var arg in new[] { "-p", creating ? "--session-id" : "--resume", id, "--input-format", "stream-json", "--output-format",
                     "stream-json", "--verbose", "--include-partial-messages", "--setting-sources", "user", "--strict-mcp-config",
                     "--mcp-config", "{\"mcpServers\":{}}" })
            start.ArgumentList.Add(arg);
        await WorkBuddyCliTurn.RunAsync(start, id, creating, input.ToJsonString(), SetupTimeout, token, progress);
        if (creating)
        {
            // 已确认模型执行成功。文件、账号、备份或事务出错都禁止重发，也不预先打开空页面。
            try
            {
                progress?.Report("CLI 已完成，正在核对新会话并备份桌面索引…");
                var saved = sessions.Read(token, null, verifyNew: id).Single();
                if (saved.Thread.Id != id || !draft.Project.Matches(saved.Project.Root)) throw new InvalidDataException();
                using var check = CancellationTokenSource.CreateLinkedTokenSource(token);
                check.CancelAfter(SetupTimeout);
                var user = await setup!.GetUserAsync(create, check.Token);
                check.Token.ThrowIfCancellationRequested();
                index!.Register(id, saved.Project, user);
            }
            catch (Exception) { throw new WorkBuddyRegistrationException(id); }
        }
        return id;
    }
}
