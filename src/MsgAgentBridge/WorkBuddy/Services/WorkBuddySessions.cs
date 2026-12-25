using System.Text.Json;
using MsgAgentBridge.Routing.Models;

namespace MsgAgentBridge.WorkBuddy.Services;

/// <summary>桌面版支持恢复但未提供 ACP 会话列表，从本地项目文件头提取用于核对去向的元数据。</summary>
/// <param name="projects">对应 WorkBuddy 发行版的 projects 目录。</param>
/// <param name="requireTitle">独立 CLI 续发时排除没有标题、无法在桌面辨认的记录。</param>
internal sealed class WorkBuddySessions(string projects, bool requireTitle = false)
{
    /// <summary>内置 ACP 沿用只读文件枚举，不需要独立 CLI 账号或数据库。</summary>
    internal IReadOnlyList<(Project Project, Conversation Thread)> Read(CancellationToken token) =>
        Read(token, null);

    /// <summary>按最近修改时间列出可核对的会话。跳过链接、重复标识和已删除的本地项目。</summary>
    /// <param name="token">逐个文件检查取消，取消后不继续使用部分列表。</param>
    /// <param name="index">可用时只显示当前账号已登记且目录一致的对话，补充独立 CLI 缺失的标题。</param>
    /// <param name="verifyNew">登记前仅核对这个新建 ID 的文件和目录，不要求已生成标题。</param>
    /// <returns>可按工作目录归组的项目及对话，未初始化客户端时为空。</returns>
    internal IReadOnlyList<(Project Project, Conversation Thread)> Read(CancellationToken token,
        WorkBuddyIndex? index, string? verifyNew = null)
    {
        token.ThrowIfCancellationRequested();
        var root = new DirectoryInfo(projects);
        if (!root.Exists) return [];
        var titles = index?.ReadTitles();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, MaxRecursionDepth = 1, AttributesToSkip = FileAttributes.ReparsePoint
        };
        var sessions = new List<(Project Project, Conversation Thread)>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicate = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var buffer = new byte[65536];
        foreach (var file in root.EnumerateFiles("*.jsonl", options).OrderByDescending(f => f.LastWriteTimeUtc))
        {
            token.ThrowIfCancellationRequested();
            var id = Path.GetFileNameWithoutExtension(file.Name);
            if (verifyNew != null && !string.Equals(id, verifyNew, StringComparison.OrdinalIgnoreCase)) continue;
            if (!Guid.TryParseExact(id, "D", out _)) continue;
            if (!ids.Add(id)) { duplicate.Add(id); continue; }
            try
            {
                if (titles != null && !titles.ContainsKey(id)) continue;
                if (ReadHeader(file, id, buffer, titles?[id], verifyNew != null) is { } session) sessions.Add(session);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                // 单个文件被占用或格式不兼容时，不从文件名猜测目录或向其他项目回退。
            }
        }
        sessions.RemoveAll(s => duplicate.Contains(s.Thread.Id!));
        return sessions;
    }

    /// <summary>只解析文件开头的完整记录，要求会话 ID 和工作目录一致，不读取正文属性或回放消息。</summary>
    /// <param name="file">客户端写入的会话记录文件。</param>
    /// <param name="id">由文件名解析的原始会话 ID。</param>
    /// <param name="buffer">枚举时复用前 64 KiB。仅在独立 CLI 首行过大时按需扩展。</param>
    /// <param name="entry">需要与文件头相符的桌面索引条目。</param>
    /// <param name="creating">是否在检查本次已完成的 CLI 新建记录。</param>
    /// <returns>从元数据核实的项目与标题，缺少归属证据时为空。</returns>
    private (Project, Conversation)? ReadHeader(FileInfo file, string id, byte[] buffer,
        (string Root, string Title)? entry, bool creating)
    {
        using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        int length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        // 长聊天或内嵌图片可能排在 sessionId 和 cwd 之前。只扩展到能读取第一条完整记录，
        // 不根据整个历史文件长度分配空间，也不允许截断后仅凭文件名放行。
        if (entry != null || creating)
        {
            const int maxHeader = 32 * 1024 * 1024;
            int scan = 0;
            while (length == buffer.Length && Array.IndexOf(buffer, (byte)'\n', scan, length - scan) < 0 &&
                   length < stream.Length && length < maxHeader)
            {
                scan = length;
                Array.Resize(ref buffer, Math.Min(maxHeader, length * 2));
                length += stream.ReadAtLeast(buffer.AsSpan(length), buffer.Length - length, throwOnEndOfStream: false);
            }
        }
        int start = 0;
        Project? project = null;
        string? title = null;
        for (int line = 0; line < 10 && start < length; line++)
        {
            int end = Array.IndexOf(buffer, (byte)'\n', start, length - start);
            if (end < 0 && length < stream.Length) break;
            if (end < 0) end = length;
            using var record = JsonDocument.Parse(buffer.AsMemory(start, end - start));
            start = end + 1;
            var row = record.RootElement;
            if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("sessionId", out var key)) continue;
            if (key.ValueKind != JsonValueKind.String || !key.ValueEquals(id)) return null;
            if (row.TryGetProperty("cwd", out var cwd) && cwd.ValueKind == JsonValueKind.String)
            {
                var path = cwd.GetString()!;
                if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//") ||
                    !Directory.Exists(path) || project != null && !project.Matches(path)) return null;
                project ??= new Project(new DirectoryInfo(path).Name, path);
            }
            if (row.TryGetProperty("aiTitle", out var value) && value.ValueKind == JsonValueKind.String)
            {
                title = value.GetString()?.ReplaceLineEndings(" ");
                if (project != null) break;
            }
        }
        if (project == null) return null;
        if (entry is { } indexed)
        {
            if (!project.Matches(indexed.Root)) return null;
            if (!string.IsNullOrWhiteSpace(indexed.Title)) title = indexed.Title;
        }
        if (!creating && requireTitle && string.IsNullOrWhiteSpace(title)) return null;
        return (project, new Conversation(string.IsNullOrWhiteSpace(title) ? "未命名对话" : title, id));
    }
}
