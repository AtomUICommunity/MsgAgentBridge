namespace MsgAgentBridge.Routing.Models;

/// <summary>服务端已确认接收的轮次，任务结果与接收回执分别处理。</summary>
/// <param name="ThreadId">已核验项目归属的目标对话。</param>
/// <param name="Completion">由连接持有方持续观察到终态，失败时包含核对提示。</param>
public sealed record Submission(string ThreadId, Task Completion);
