using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using MsgAgentBridge.Capture.Models;
using MsgAgentBridge.Routing.Models;

namespace MsgAgentBridge.Capture.Services;

/// <summary>
/// 让客户端自己把勾选的整批消息写进剪贴板，再还原成完整消息列表。
/// <para>
/// 这条路的关键价值是<b>不依赖屏幕可见范围</b>：读屏只能拿到当前画面里的几行，
/// 而客户端写进剪贴板的是勾选集合本身，滚出屏幕的消息同样在内。
/// </para>
/// <para>
/// 两个客户端的导出通道不一样，各走各的：
/// 企业微信的多选态响应 <c>Ctrl+C</c>，写的是 <c>WeWork Message</c> 私有格式（带发送者、时间、图片文件名）；
/// 微信使用工具栏「复制」导出的消息，并按图片占位符核对附件。
/// </para>
/// <para>
/// 两条路都只在"剪贴板拥有者确实是目标客户端"时才采信内容，否则原样退出交给后续路径。
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
internal static class MultiSelectCopy
{
    /// <summary>一次复制共用的等待预算，包含剪贴板被占用时的等待。</summary>
    private const int PollTimeout = 1000;

    /// <summary>每次轮询间隔，总等待上限约一秒。</summary>
    private const int PollDelay = 25;

    /// <summary>单次导入最多附带的图片张数，与预览的上限保持一致。</summary>
    private const int MaxImages = 8;

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint pid);

    /// <summary>尝试用"客户端导出 → 还原"拿到全部勾选消息。</summary>
    /// <param name="client">已经确认在前台的目标客户端窗口。</param>
    /// <param name="anchor">检测阶段看到的工具栏；微信的复制按钮需要它定位。</param>
    /// <param name="token">用户取消后不再等待剪贴板。</param>
    /// <returns>客户端实际给出的消息集合；不支持或来源不可信时为空。</returns>
    internal static ImportBatch? TryCapture(ChatWindow client, Toolbar anchor, CancellationToken token) =>
        client.Work ? FromPrivateFormat(client, token) : FromCopyButton(client, anchor, token);

    /// <summary>企业微信：发一次 Ctrl+C，读 <c>WeWork Message</c> 私有格式。</summary>
    /// <param name="client">已经确认在前台的企业微信窗口。</param>
    /// <param name="token">用户取消后不再等待剪贴板。</param>
    /// <returns>完整消息集合；格式不可用或来源不可信时为空。</returns>
    private static ImportBatch? FromPrivateFormat(ChatWindow client, CancellationToken token)
    {
        GetWindowThreadProcessId(client.Handle, out var pid);
        if (pid == 0 || GetForegroundWindow() != client.Handle)
        {
            CaptureTrace.Step("clipboard", "miss", "focus-lost");
            return null;
        }
        var before = ClipboardReader.Sequence();
        token.ThrowIfCancellationRequested();
        ClipboardReader.SendCopy();
        return WaitForWeWork(before, (int)pid,
            () => (ClipboardReader.Sequence(), ClipboardReader.OwnerProcessId(), GetForegroundWindow() == client.Handle),
            stamp => ClipboardReader.Read(WeWorkMessageReader.FormatName, stamp, (int)pid), token);
    }

    /// <summary>等待单次复制的私有消息格式，独立于按键操作以便验证客户端分阶段写入的时序。</summary>
    /// <param name="before">发送复制指令之前的剪贴板序号。</param>
    /// <param name="pid">已确认的企业微信进程。</param>
    /// <param name="inspect">读取剪贴板序号、持有进程和目标窗口是否仍在前台。</param>
    /// <param name="read">按当前序号和源进程核对并读取私有格式，不再次触发复制。</param>
    /// <param name="token">用户取消或本次操作超时后停止等待。</param>
    internal static ImportBatch? WaitForWeWork(uint before, int pid,
        Func<(uint Stamp, int Owner, bool Current)> inspect, Func<uint, byte[]?> read, CancellationToken token)
    {
        long started = Environment.TickCount64;
        bool changed = false;
        do
        {
            Thread.Sleep(PollDelay);
            token.ThrowIfCancellationRequested();
            var (stamp, owner, current) = inspect();
            if (!current)
            {
                CaptureTrace.Step("clipboard", "miss", "focus-lost");
                return null;
            }
            if (stamp == 0 || stamp == before) continue;
            changed = true;
            // 清空和写入私有格式之间可能暂时没有持有者。遇到其他进程写入则立即放弃。
            if (owner == 0) continue;
            if (owner != pid)
            {
                CaptureTrace.Step("clipboard", "miss", "clipboard-foreign");
                return null;
            }
            // 序号改变时，WeWork Message 可能还不可读。只重试读取，不再发 Ctrl+C。
            var payload = read(stamp);
            if (payload == null) continue;
            try
            {
                token.ThrowIfCancellationRequested();
                if (inspect() != (stamp, pid, true))
                {
                    CaptureTrace.Step("clipboard", "miss", "source-changed");
                    return null;
                }
                var messages = WeWorkMessageReader.Read(payload);
                if (messages.Count > 0) return BuildWeWork(messages, token);
                CaptureTrace.Step("clipboard", "miss", "no-messages");
                return null;
            }
            finally { Array.Clear(payload); }
        } while (Environment.TickCount64 - started < PollTimeout);

        CaptureTrace.Step("clipboard", "miss", changed ? "format-not-ready" : "clipboard-unchanged");
        return null;
    }

    /// <summary>按勾选顺序组装企业微信消息。视频只使用原片引用，绝不把视频封面作为普通图片附带。</summary>
    /// <param name="messages">从本次企业微信私有格式解析的记录。</param>
    /// <param name="token">取消后不再查找后续附件。</param>
    /// <param name="cacheRoot">测试时使用隔离目录，实际导入使用企业微信数据根。</param>
    /// <returns>可核对的文字、图片和本机视频引用。</returns>
    internal static ImportBatch BuildWeWork(IReadOnlyList<ClipboardMessage> messages, CancellationToken token, string? cacheRoot = null)
    {
        var attachments = new List<LocalAttachment>();
        int omitted = 0, missing = 0;
        var imageRows = new List<int>();
        var images = new List<byte[]>();
        var lines = new List<string>(messages.Count);
        var attached = 0;
        foreach (var message in messages)
        {
            token.ThrowIfCancellationRequested();
            var body = message.Text;
            if ((message.VideoName ?? message.FileName) is { } fileName)
            {
                bool video = message.VideoName != null;
                string label = video ? "视频" : "文件";
                if (ImageCacheLocator.FindAttachment(fileName, video, message.AttachmentSize, cacheRoot) is { } file)
                {
                    attachments.Add(file);
                    body = $"[{label}：{file.Name}]";
                }
                else
                {
                    if (video) omitted++;
                    else missing++;
                    body = $"[{label}：{fileName}，未附带]";
                }
            }
            else if (message.ImageName is { } name)
            {
                if (attached >= MaxImages)
                    body = $"{body}（原图未附带：超出单次 {MaxImages} 张上限）";
                else if (ImageCacheLocator.Find(name) is { } picture)
                {
                    imageRows.Add(lines.Count);
                    images.Add(picture);
                    attached++;
                    body = $"[图片 {images.Count}]";
                }
            }
            lines.Add(Format(message, body));
        }
        CaptureTrace.Step("clipboard", "hit",
            $"rows={messages.Count} images={images.Count} files={attachments.Count} omitted={omitted + missing}");
        return ImportBatch.FromLines(lines, images, imageRows) with
        {
            SelectedCount = messages.Count,
            LocalFiles = attachments,
            MissingFiles = missing,
            OmittedVideos = omitted,
            CompleteSelection = true
        };
    }

    /// <summary>微信复制可能结束多选。先暂存本屏勾选图片，再使用本次复制得到的消息顺序。</summary>
    /// <param name="client">当前已核对的微信窗口。</param>
    /// <param name="anchor">已识别的多选工具栏。</param>
    /// <param name="token">取消后不再触发客户端复制。</param>
    /// <returns>本次复制成功时返回图文预览，否则为空。</returns>
    private static ImportBatch? FromCopyButton(ChatWindow client, Toolbar anchor, CancellationToken token)
    {
        IReadOnlyList<SelectedBubble> visible = [];
        try
        {
            // 仅在用户点击后读取明确勾选的行，不识别文本，也不读取微信本地缓存。
            visible = WindowsToolbarBand.ReadCheckedRows(client, anchor) ?? [];
        }
        catch (Exception error) when (!token.IsCancellationRequested) { CaptureTrace.Fail("preview", error); }
        token.ThrowIfCancellationRequested();
        var copied = ClipboardCopyButton.Press(client, anchor, token);
        if (copied == null) return null;
        var batch = WeChatAttachments.Build(copied.Value.Text, copied.Value.Images, visible);
        if (batch != null)
            CaptureTrace.Step("clipboard", "hit", $"rows={batch.SelectedCount} images={batch.Images.Count} missing={batch.MissingImages}");
        return batch;
    }

    /// <summary>把一条消息排成一行：<c>[时间] 发送者：正文</c>。正文自带换行时保持原样。</summary>
    /// <param name="message">客户端返回的单条消息。</param>
    /// <param name="body">已经决定好的正文，图片可能被替换成附件序号。</param>
    /// <returns>供用户核对和转发的一行文本。</returns>
    internal static string Format(ClipboardMessage message, string body)
    {
        var line = new StringBuilder();
        if (message.Time is { } time) line.Append('[').Append(time.ToLocalTime().ToString("MM-dd HH:mm")).Append("] ");
        if (!string.IsNullOrWhiteSpace(message.Sender)) line.Append(message.Sender).Append('：');
        return line.Append(body).ToString();
    }
}
