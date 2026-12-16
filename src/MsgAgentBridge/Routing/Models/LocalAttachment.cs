namespace MsgAgentBridge.Routing.Models;

/// <summary>供 Codex 本机读取的文件引用。只记录预览时的文件信息，不复制内容或生成截图。</summary>
public sealed class LocalAttachment
{
    private readonly long length;
    private readonly DateTime modified;

    /// <summary>固定已经验证的文件元数据，供入队前复核。</summary>
    /// <param name="file">已核对来源的本机文件。</param>
    private LocalAttachment(FileInfo file)
    {
        FullName = file.FullName;
        Name = file.Name;
        length = file.Length;
        modified = file.LastWriteTimeUtc;
    }

    /// <summary>送入目标对话的绝对路径，预览时允许用户核对。</summary>
    public string FullName { get; }

    /// <summary>消息标记和附件列表所用的文件名，包含扩展名。</summary>
    public string Name { get; }

    /// <summary>验证文件是否可读，MP4 额外检查文件头，不解码或复制附件。</summary>
    /// <param name="path">由企业微信缓存唯一匹配或用户手动选择的绝对路径，禁止从普通聊天正文提取。</param>
    /// <returns>可供预览的文件引用，网络路径、重解析点、文件缺失或文件头异常时为空。</returns>
    internal static LocalAttachment? Open(string path)
    {
        if (!OperatingSystem.IsWindows() || path.Length < 4 || !char.IsAsciiLetter(path[0]) ||
            path[1..3] != @":\" || path.AsSpan(2).ContainsAny(':', '/')) return null;
        try
        {
            if (Path.GetFullPath(path) != path || new DriveInfo(path[..3]).DriveType != DriveType.Fixed) return null;
            var file = new FileInfo(path);
            for (var dir = file.Directory; dir != null; dir = dir.Parent)
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return null;
            if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0) return null;
            using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) return new LocalAttachment(file);
            Span<byte> header = stackalloc byte[12];
            stream.ReadExactly(header);
            return header[4..8].SequenceEqual("ftyp"u8) ? new LocalAttachment(file) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>重新核对本机路径、文件长度和修改时间，避免把已失效的缓存引用交给客户端。</summary>
    /// <returns>文件仍可访问且元数据与预览时一致时为真。</returns>
    internal bool IsCurrent() => Open(FullName) is { } file && file.length == length && file.modified == modified;
}
