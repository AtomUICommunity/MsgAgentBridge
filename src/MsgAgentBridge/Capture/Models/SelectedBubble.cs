namespace MsgAgentBridge.Capture.Models;

/// <summary>单个可确认勾选的消息气泡，始终排除两侧头像和其他行。</summary>
/// <param name="Png">仅气泡及其上方发送人区域的本地 PNG。</param>
/// <param name="IsText">检测到文本气泡底色时才交给本机 OCR。</param>
internal sealed record SelectedBubble(byte[] Png, bool IsText)
{
    /// <summary>勾选中心相对客户区的位置。用于核对可见行的顺序。</summary>
    internal int Y { get; init; }
}
