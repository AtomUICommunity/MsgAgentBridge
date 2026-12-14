namespace MsgAgentBridge.Routing.Models;

/// <summary>点击发送时冻结的投递快照。图片为内存中的 PNG，不在投递时重新读取文件。</summary>
/// <param name="Project">完整目标项目。</param>
/// <param name="Target">新建或精确的已有线程。</param>
/// <param name="Quote">用户核对过的原文。</param>
/// <param name="Instruction">独立任务输入。</param>
/// <param name="Images">按预览顺序排列的图片。</param>
public sealed record Forward(Project Project, Conversation Target, string Quote, string Instruction,
    IReadOnlyList<byte[]> Images);
