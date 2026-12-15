namespace MsgAgentBridge.Capture.Models;

/// <summary>用户单次粘贴或导入的临时快照，图片均为解码并重新编码后的 PNG。</summary>
/// <param name="Text">原始文本，保留换行、发送人及时间。</param>
/// <param name="Images">按用户选择次序存放的图片字节。</param>
public sealed record ImportBatch(string Text, IReadOnlyList<byte[]> Images)
{
    /// <summary>仅本机按勾选行导入时提供实际提取数，不能用文本换行数代替。</summary>
    public int SelectedCount { get; init; }

    /// <summary>系统多选容器返回的结构化选中项，无需按屏幕区域截取。</summary>
    public bool NativeSelection { get; init; }

    /// <summary>客户端通过批量复制返回的消息。不能据此断言与实际勾选总数相等。</summary>
    public bool CompleteSelection { get; init; }

    /// <summary>已明确有图片占位符、但无法可靠取得图像的条数。</summary>
    public int MissingImages { get; init; }

    /// <summary>缺失图片中属于动画表情的条数，已包含在 MissingImages 内。</summary>
    public int MissingStickers { get; init; }

    /// <summary>只保留消息位置、未作为附件导入的视频条数。</summary>
    public int OmittedVideos { get; init; }

    /// <summary>以已勾选气泡截图或动画表情静态帧作为预览的图片数。</summary>
    public int PreviewImages { get; init; }
}
