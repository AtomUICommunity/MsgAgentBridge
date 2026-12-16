namespace MsgAgentBridge.Routing.Models;

/// <summary>点击发送时冻结的投递快照。图片为内存中的 PNG，原文件只传递经复核的本机路径。</summary>
/// <param name="Project">完整目标项目。</param>
/// <param name="Target">新建或精确的已有线程。</param>
/// <param name="Quote">用户核对过的原文。</param>
/// <param name="Instruction">独立任务输入。</param>
/// <param name="Images">按预览顺序排列的图片。</param>
public sealed record Forward(Project Project, Conversation Target, string Quote, string Instruction,
    IReadOnlyList<byte[]> Images)
{
    /// <summary>用户在附件列表中保留的本机文件引用，不占图片名额。</summary>
    public IReadOnlyList<LocalAttachment> LocalFiles { get; init; } = [];
}
