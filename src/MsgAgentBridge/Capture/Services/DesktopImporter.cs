using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using System.Diagnostics;
using System.Runtime.Versioning;
using MsgAgentBridge.Capture.Contracts;
using MsgAgentBridge.Capture.Models;
using MsgAgentBridge.Routing.Models;

namespace MsgAgentBridge.Capture.Services;

/// <summary>显式导入图文和本机文件。图片在预览前固定内容，视频仅保留已验证的本机文件引用。</summary>
/// <param name="owner">系统选择器所属的主窗口。</param>
internal sealed class DesktopImporter(Window owner) : IImporter
{
    /// <summary>以单张 PNG 的形式固定当前画面，并丢弃输入的外部元数据。</summary>
    /// <param name="bitmap">当前选择的图片。</param>
    /// <returns>重新编码的图像。</returns>
    private static byte[] Encode(Bitmap bitmap)
    {
        if ((long)bitmap.PixelSize.Width * bitmap.PixelSize.Height > 24_000_000)
            throw new InvalidDataException("图片超过 2400 万像素，请先缩小。");
        using var output = new MemoryStream();
        bitmap.Save(output, PngBitmapEncoderOptions.Default);
        return output.ToArray();
    }

    /// <inheritdoc/>
    public async Task<ImportBatch> PasteAsync(uint? stamp)
    {
        if (stamp is { } check && (!OperatingSystem.IsWindows() || !WindowsSelection.Unchanged(check)))
            throw new InvalidOperationException("剪贴板来源变化，请手动粘贴。");
        // 微信多选需要同时读取正文及有序图片。普通粘贴仍由 Avalonia 处理，避免改写其他应用的文本。
        if (OperatingSystem.IsWindows())
        {
            var batch = await PasteWeChatAsync(stamp);
            if (batch != null) return batch;
        }
        var clipboard = owner.Clipboard ?? throw new InvalidOperationException("系统剪贴板不可用。");
        var text = await clipboard.TryGetTextAsync();
        // 剪贴板中图片与文本可能是同一内容的两种格式，均显示在预览中供用户取舍。
        using var bitmap = await clipboard.TryGetBitmapAsync();
        if (stamp is { } after && (!OperatingSystem.IsWindows() || !WindowsSelection.Unchanged(after)))
            throw new InvalidOperationException("复制内容已变化，已放弃读取。");
        if (bitmap == null && string.IsNullOrWhiteSpace(text))
            throw new InvalidDataException("没有可用的文字或图片，请复制所选消息或导入文件。");
        return new(text ?? "", bitmap == null ? [] : [Encode(bitmap)]);
    }

    /// <summary>在后台执行 Windows 剪贴板查询，平台约束同时适用于工作线程中的回调。</summary>
    /// <param name="stamp">主动复制后需要复核的剪贴板序号。</param>
    [SupportedOSPlatform("windows")]
    private static Task<ImportBatch?> PasteWeChatAsync(uint? stamp) => Task.Run(() => PasteWeChat(stamp));

    /// <summary>手动粘贴和辅助功能复制复用微信图文及企业微信附件解析，仅在来源与序号一致时接收附件。</summary>
    /// <param name="expected">原生复制序号，手动粘贴使用当前序号。</param>
    /// <returns>微信图文预览。其他来源或普通文本交给系统粘贴。</returns>
    /// <exception cref="InvalidOperationException">读取过程中剪贴板遭到替换。</exception>
    [SupportedOSPlatform("windows")]
    private static ImportBatch? PasteWeChat(uint? expected)
    {
        uint stamp = expected ?? ClipboardReader.Sequence();
        int owner = ClipboardReader.OwnerProcessId();
        if (owner <= 0 || stamp == 0) return null;
        try
        {
            using var process = Process.GetProcessById(owner);
            var client = process.ProcessName.ToLowerInvariant();
            if (client is "wxwork" or "wecom")
            {
                // 手动复制企业微信多选时，文件引用也必须来自本次私有格式，不能从普通文本推测。
                var payload = ClipboardReader.Read(WeWorkMessageReader.FormatName, stamp, owner);
                if (payload == null) return null;
                try
                {
                    var messages = WeWorkMessageReader.Read(payload);
                    if (!messages.Any(message => message.VideoName != null || message.FileName != null)) return null;
                    if (stamp != ClipboardReader.Sequence() || owner != ClipboardReader.OwnerProcessId())
                        throw new InvalidOperationException("复制内容已变化，已放弃读取。");
                    return MultiSelectCopy.BuildWeWork(messages, default);
                }
                finally { Array.Clear(payload); }
            }
            if (client is not ("wechat" or "weixin")) return null;
        }
        catch (ArgumentException) { return null; }
        if (stamp != ClipboardReader.Sequence() || owner != ClipboardReader.OwnerProcessId())
            throw new InvalidOperationException("剪贴板来源变化，请重新复制。");
        var text = ClipboardReader.ReadText(stamp, owner) ?? "";
        if (!WeChatCopyReader.Read(text).Any(message => WeChatCopyReader.IsPicture(message.Text)
            || WeChatCopyReader.IsVideo(message.Text))) return null;
        var images = ClipboardReader.ReadImages(stamp, owner, text);
        if (stamp != ClipboardReader.Sequence() || owner != ClipboardReader.OwnerProcessId())
            throw new InvalidOperationException("复制内容已变化，已放弃读取。");
        return WeChatAttachments.Build(text, images, []);
    }

    /// <inheritdoc/>
    public async Task<ImportBatch?> FilesAsync()
    {
        var patterns = new List<string> { "*.txt", "*.md", "*.png", "*.jpg", "*.jpeg", "*.webp" };
        if (OperatingSystem.IsWindows()) patterns.Add("*.mp4");
        var files = await owner.StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "选择聊天文件", AllowMultiple = true,
            FileTypeFilter = [new("支持的聊天文件") { Patterns = patterns }]
        });
        if (files.Count == 0) return null;
        var texts = new List<string>();
        var images = new List<byte[]>();
        var attachments = new List<LocalAttachment>();
        foreach (var file in files)
        {
            // 没有缓存原片时可手动补充。只保留文件引用，不把视频读入内存或计入图片大小。
            if (OperatingSystem.IsWindows() && file.Name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
            {
                if (file.TryGetLocalPath() is not { } path || LocalAttachment.Open(path) is not { } attachment)
                    throw new InvalidDataException("请选择本机固定磁盘上可读取的 MP4 视频。");
                attachments.Add(attachment);
                continue;
            }
            await using var stream = await file.OpenReadAsync();
            if (stream.Length > 12 * 1024 * 1024) throw new InvalidDataException("单个文件不能超过 12 MB。");
            switch (Path.GetExtension(file.Name).ToLowerInvariant())
            {
                case ".txt" or ".md":
                    using (var reader = new StreamReader(stream)) texts.Add(await reader.ReadToEndAsync());
                    break;
                case ".png" or ".jpg" or ".jpeg" or ".webp":
                    using (var bitmap = new Bitmap(stream)) images.Add(Encode(bitmap));
                    break;
                default: throw new InvalidDataException("不支持该文件类型，请按文件选择器列出的格式导入。");
            }
            if (images.Count > 8 || images.Sum(i => i.Length) > 12 * 1024 * 1024 || texts.Sum(t => t.Length) > 50000)
                throw new InvalidDataException("超出导入上限，请分批选择。");
        }
        return new(string.Join(Environment.NewLine, texts), images) { LocalFiles = attachments };
    }

    /// <inheritdoc/>
    public async Task<string?> FolderAsync()
    {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new() { Title = "选择本地项目目录" });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }
}
