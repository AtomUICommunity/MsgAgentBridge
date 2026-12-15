using System.Runtime.Versioning;
using MsgAgentBridge.Capture.Models;

namespace MsgAgentBridge.Capture.Services;

/// <summary>将微信本次复制的图像或已经验证的勾选预览图与图片消息匹配，不能确定时只保留占位符。</summary>
[SupportedOSPlatform("windows")]
internal static class WeChatAttachments
{
    /// <summary>以复制正文为主，优先使用同次复制的有序图片列表。多图必须数量一致且顺序可核对。</summary>
    /// <param name="text">微信刚刚导出的纯文本。</param>
    /// <param name="clipboardImages">同一序号下按消息顺序排列的 PNG，解码失败的图片保留空位。</param>
    /// <param name="visible">本次点击后、复制前的已勾选气泡，按视觉顺序排列。</param>
    /// <returns>保持消息顺序的预览。没有任何有效内容时返回空。</returns>
    internal static ImportBatch? Build(string text, IReadOnlyList<byte[]?> clipboardImages, IReadOnlyList<SelectedBubble> visible)
    {
        IReadOnlyList<ClipboardMessage> messages = string.IsNullOrWhiteSpace(text)
            ? clipboardImages.Select(_ => new ClipboardMessage("", null, "[图片]")).ToArray()
            : WeChatCopyReader.Read(text);
        if (messages.Count == 0) return null;
        var slots = messages.Count(message => WeChatCopyReader.IsPicture(message.Text));
        bool direct = slots > 0 && clipboardImages.Count == slots;
        var candidates = MatchPreviews(messages, visible);
        var imageRows = new List<int>();
        var images = new List<byte[]>();
        var lines = new List<string>(messages.Count);
        int index = 0, previews = 0, missingStickers = 0, videos = 0, remaining = 12 * 1024 * 1024;
        for (int row = 0; row < messages.Count; row++)
        {
            var message = messages[row];
            var body = message.Text;
            if (WeChatCopyReader.IsVideo(body))
            {
                videos++;
                body = "[视频，未附带]";
            }
            else if (WeChatCopyReader.IsPicture(body))
            {
                bool sticker = body == "[动画表情]";
                var original = direct ? clipboardImages[index] : null;
                var bytes = original ?? candidates[row];
                index++;
                if (bytes is { Length: > 0 } && bytes.Length <= remaining && images.Count < 8)
                {
                    remaining -= bytes.Length;
                    imageRows.Add(lines.Count);
                    images.Add(bytes);
                    if (original == null || sticker) previews++;
                    body = sticker ? $"[图片 {images.Count}，动画表情静态预览]"
                        : original != null ? $"[图片 {images.Count}]" : $"[图片 {images.Count}，微信预览图]";
                }
                else
                {
                    if (sticker) missingStickers++;
                    body = sticker ? "[动画表情未附]" : "[图片未附]";
                }
            }
            lines.Add(MultiSelectCopy.Format(message, body));
        }
        return ImportBatch.FromLines(lines, images, imageRows) with
        {
            CompleteSelection = true,
            SelectedCount = messages.Count,
            MissingImages = slots - images.Count,
            MissingStickers = missingStickers,
            OmittedVideos = videos,
            PreviewImages = previews
        };
    }

    /// <summary>从两端分别匹配可见勾选行。仅当最早与最晚的匹配位置相同时才附图，视频参与定位但不取封面。</summary>
    /// <param name="messages">微信复制得到的全部消息。</param>
    /// <param name="visible">点击前确认的勾选行，可能缺少滚出屏幕或被裁切的文字。</param>
    /// <returns>按完整消息行号存放的预览，位置不唯一或行不完整时留空。</returns>
    private static byte[]?[] MatchPreviews(IReadOnlyList<ClipboardMessage> messages, IReadOnlyList<SelectedBubble> visible)
    {
        var previews = new byte[]?[messages.Count];
        if (visible.Count == 0 || visible.Count > messages.Count) return previews;
        // 视频号卡片可能被渲染为图文或普通文字。它本身不作为附件，也不能阻断后续表情的匹配。
        var media = messages.Select(m => m.Text.StartsWith("[视频号]", StringComparison.Ordinal)
            ? (bool?)null : WeChatCopyReader.IsPicture(m.Text) || WeChatCopyReader.IsVideo(m.Text)).ToArray();
        var earliest = new int[visible.Count];
        int index = 0;
        for (int i = 0; i < visible.Count; i++)
        {
            while (index < media.Length && media[index] == visible[i].IsText) index++;
            if (index == media.Length) return previews;
            earliest[i] = index++;
        }
        index = media.Length - 1;
        for (int i = visible.Count - 1; i >= 0; i--)
        {
            while (index >= 0 && media[index] == visible[i].IsText) index--;
            if (index == earliest[i] && !visible[i].IsText && WeChatCopyReader.IsPicture(messages[index].Text))
                previews[index] = visible[i].Png;
            index--;
        }
        return previews;
    }
}
