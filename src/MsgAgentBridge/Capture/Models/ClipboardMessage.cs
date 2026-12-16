namespace MsgAgentBridge.Capture.Models;

/// <summary>
/// 客户端多选态复制出来的单条消息。内容来自客户端自己写进剪贴板的数据，
/// 因此与屏幕可见范围无关，滚出屏幕的消息同样在列。
/// </summary>
/// <param name="Sender">客户端记录的发送者显示名，单聊里通常是对方昵称。</param>
/// <param name="Time">客户端记录的消息时间；字段缺失或数值越界时为空。</param>
/// <param name="Text">消息正文。非文本消息保留占位符，避免静默丢条。</param>
internal sealed record ClipboardMessage(string Sender, DateTimeOffset? Time, string Text)
{
    /// <summary>
    /// 图片消息的原图文件名。剪贴板里没有像素，只有这个名字；
    /// 客户端把原图缓存在本地，按名字可以取回来。
    /// </summary>
    internal string? ImageName { get; init; }

    /// <summary>企业微信媒体字段中的 MP4 纯文件名。普通正文、引用和发送人名称均不作为查找依据。</summary>
    internal string? VideoName { get; init; }

    /// <summary>企业微信普通文件附件中的原始文件名，不接受正文或路径。</summary>
    internal string? FileName { get; init; }

    /// <summary>客户端记录的附件字节数。存在时必须和本机文件长度一致。</summary>
    internal long? AttachmentSize { get; init; }
}
