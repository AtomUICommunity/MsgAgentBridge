namespace MsgAgentBridge.Routing.Models;

/// <summary>同一项目下的发送选项；只有显式选中空 ID 选项才新建。</summary>
/// <param name="Title">对话标题或新建提示。</param>
/// <param name="Id">原始线程标识，不通过标题搜索或替换。</param>
public sealed record Conversation(string Title, string? Id = null)
{
    /// <summary>标明所选已有会话没有项目 ID，投递时必须再次核对空归属及完整根目录。</summary>
    public bool DirectoryOnly { get; init; }

    /// <summary>标题相同时仍可通过线程标识核对目标。</summary>
    public override string ToString() => Id == null ? Title : $"{Title}  ·  {Id}";
}
