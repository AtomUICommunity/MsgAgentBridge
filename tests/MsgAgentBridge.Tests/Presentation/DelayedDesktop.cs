using MsgAgentBridge.Routing.Contracts;
using MsgAgentBridge.Routing.Models;

namespace MsgAgentBridge.Tests.Presentation;

/// <summary>将接收与回答拆开，让测试精确控制多个模拟对话的结束顺序。</summary>
internal sealed class DelayedDesktop : SimulatedDesktop, ISubmissionAgent
{
    /// <summary>按提交顺序保留每个模拟轮次的完成信号。</summary>
    public List<TaskCompletionSource> Turns { get; } = [];

    /// <inheritdoc/>
    public async Task<Submission> SubmitAsync(Forward draft, CancellationToken token, CancellationToken lifetime)
    {
        var id = await SendAsync(draft, token);
        var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Turns.Add(end);
        return new(id, end.Task.WaitAsync(lifetime));
    }
}
