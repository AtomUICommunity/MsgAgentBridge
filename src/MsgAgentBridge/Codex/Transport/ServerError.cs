namespace MsgAgentBridge.Codex.Transport;

/// <summary>仅暴露方法和错误码，不拼接可能含聊天内容的服务端原文。</summary>
/// <param name="method">失败的协议方法。</param>
/// <param name="code">原始错误编号。</param>
internal sealed class ServerError(string method, int code)
    : Exception($"Codex 拒绝了 {method}（{code}）。请检查版本、登录和项目状态。")
{
    /// <summary>方法不存在时允许退回仅按目录列出未分配对话。</summary>
    internal int Code { get; } = code;
}
