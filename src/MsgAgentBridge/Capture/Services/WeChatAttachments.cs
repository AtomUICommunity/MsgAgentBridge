using System.Runtime.Versioning;
using MsgAgentBridge.Capture.Models;

namespace MsgAgentBridge.Capture.Services;

/// <summary>将微信本次复制的图像或已经验证的勾选预览图与图片消息匹配，不能确定时只保留占位符。</summary>
[SupportedOSPlatform("windows")]
internal static class WeChatAttachments
{
    /// <summary>以复制正文为主，单图优先使用同次剪贴板位图。多图必须数量一致且顺序可核对。</summary>
    /// <param name="text">微信刚刚导出的纯文本。</param>
    /// <param name="clipboardImage">同一序号下已验证的 PNG，可能为空。</param>
    /// <param name="visible">本次点击后、复制前的已勾选气泡，按视觉顺序排列。</param>
    /// <returns>保持消息顺序的预览。没有任何有效内容时返回空。</returns>
    internal static ImportBatch? Build(string text, byte[]? clipboardImage, IReadOnlyList<SelectedBubble> visible)
    {
        if (string.IsNullOrWhiteSpace(text) && clipboardImage != null) text = "[图片]";
        var messages = WeChatCopyReader.Read(text);
        if (messages.Count == 0) return null;
        var slots = messages.Count(message => message.Text == "[图片]");
        var candidates = visible.Where(row => !row.IsText && row.Png.Length > 0).ToArray();
        bool direct = slots == 1 && clipboardImage != null;
        // 所有行都可见时，额外比对图片所在行。部分可见时只接受唯一一张明确的图片。
        bool matched = !direct && slots > 0 && candidates.Length == slots &&
            (visible.Count == messages.Count
                ? visible.Zip(messages).All(pair => !pair.First.IsText == (pair.Second.Text == "[图片]"))
                : visible.Count < messages.Count && slots == 1);
        var images = new List<byte[]>();
        var lines = new List<string>(messages.Count);
        int index = 0, remaining = 12 * 1024 * 1024;
        foreach (var message in messages)
        {
            var body = message.Text;
            if (body == "[图片]")
            {
                var bytes = direct ? clipboardImage : matched ? candidates[index].Png : null;
                index++;
                if (bytes is { Length: > 0 } && bytes.Length <= remaining && images.Count < 8)
                {
                    remaining -= bytes.Length;
                    images.Add(bytes);
                    body = direct ? $"[图片 {images.Count}]" : $"[图片 {images.Count}，微信预览图]";
                }
                else body = "[图片未附]";
            }
            lines.Add(MultiSelectCopy.Format(message, body));
        }
        return new(string.Join(Environment.NewLine, lines), images)
        {
            CompleteSelection = true,
            SelectedCount = messages.Count,
            MissingImages = slots - images.Count,
            PreviewImages = matched ? images.Count : 0
        };
    }
}
