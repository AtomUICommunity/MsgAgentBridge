using MsgAgentBridge.Capture.Contracts;
using MsgAgentBridge.Capture.Models;
using MsgAgentBridge.Routing.Contracts;
using MsgAgentBridge.Routing.Models;

namespace MsgAgentBridge.Tests.Presentation;

/// <summary>测试桌面仅返回内存数据，无系统剪贴板访问或网络请求。</summary>
internal sealed class SimulatedDesktop : IAgent, IImporter
{
    /// <inheritdoc/>
    public string Name { get; init; } = "Codex";

    /// <inheritdoc/>
    public bool DesktopQueue { get; init; }

    /// <summary>实际发起过的粘贴次数，用于核对未触发时没有采集。</summary>
    public int Reads { get; private set; }

    /// <summary>原生多选复制一次返回的模拟文本，不访问真实系统剪贴板。</summary>
    public string ClipboardText { get; init; } = "已选消息";

    /// <summary>本测试实际提交的快照，供核对是否重复发送或错误路由。</summary>
    public List<Forward> Pending { get; } = [];

    /// <summary>为真时模拟服务端断开，草稿留待用户重试。</summary>
    public bool Fail { get; set; }

    /// <inheritdoc/>
    public Task<IReadOnlyList<Project>> ProjectsAsync(CancellationToken token) =>
        Task.FromResult<IReadOnlyList<Project>>([new("A", Path.GetTempPath(), "a"), new("B", Path.GetTempPath(), "b")]);

    /// <inheritdoc/>
    public Task<IReadOnlyList<Conversation>> ConversationsAsync(Project project, CancellationToken token) =>
        Task.FromResult<IReadOnlyList<Conversation>>([new("同名", project.Id + "-t")]);

    public Task<string>? Reply { get; init; }

    /// <inheritdoc/>
    public Task<string> SendAsync(Forward draft, CancellationToken token)
    {
        Pending.Add(draft);
        if (Fail) throw new IOException("模拟断线");
        return Reply ?? Task.FromResult(Guid.NewGuid().ToString());
    }

    /// <inheritdoc/>
    public Task<ImportBatch> PasteAsync(uint? stamp)
    {
        Reads++;
        return Task.FromResult(new ImportBatch(ClipboardText, []));
    }

    /// <inheritdoc/>
    public Task<ImportBatch?> FilesAsync() => Task.FromResult<ImportBatch?>(null);

    /// <inheritdoc/>
    public Task<string?> FolderAsync() => Task.FromResult<string?>(null);
}
