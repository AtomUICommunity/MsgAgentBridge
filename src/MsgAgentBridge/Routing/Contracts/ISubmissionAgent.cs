using MsgAgentBridge.Routing.Models;

namespace MsgAgentBridge.Routing.Contracts;

/// <summary>可独立确认消息接收的客户端，接收后允许界面立即开始下一次操作。</summary>
public interface ISubmissionAgent : IAgent
{
    /// <summary>校验目标并提交一次。服务端接收之前出错时不得返回回执或自动重发。</summary>
    /// <param name="draft">用户确认的消息快照。</param>
    /// <param name="token">仅约束项目校验和提交阶段。</param>
    /// <param name="lifetime">控制接收后的后台连接，切换项目或提交超时不会取消已受理的任务。</param>
    Task<Submission> SubmitAsync(Forward draft, CancellationToken token, CancellationToken lifetime);
}
