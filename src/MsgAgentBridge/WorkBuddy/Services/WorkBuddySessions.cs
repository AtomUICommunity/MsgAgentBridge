using System.Text.Json;
using MsgAgentBridge.Routing.Models;

namespace MsgAgentBridge.WorkBuddy.Services;

/// <summary>桌面版支持恢复但未提供 ACP 会话列表，从本地项目文件头提取用于核对去向的元数据。</summary>
/// <param name="projects">对应 WorkBuddy 发行版的 projects 目录。</param>
internal sealed class WorkBuddySessions(string projects)
{
    /// <summary>按最近修改时间列出可核对的会话。跳过链接、重复标识和已删除的本地项目。</summary>
    /// <param name="token">逐个文件检查取消，取消后不继续使用部分列表。</param>
    /// <returns>可按工作目录归组的项目及对话，未初始化客户端时为空。</returns>
    internal IReadOnlyList<(Project Project, Conversation Thread)> Read(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var root = new DirectoryInfo(projects);
        if (!root.Exists) return [];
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
            if (!Guid.TryParseExact(id, "D", out _)) continue;
            if (!ids.Add(id)) { duplicate.Add(id); continue; }
            try
            {
                if (ReadHeader(file, id, buffer) is { } session) sessions.Add(session);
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
    /// <param name="buffer">本轮枚举复用的缓冲区，最多扫描前 64 KiB。</param>
    /// <returns>从元数据核实的项目与标题，缺少归属证据时为空。</returns>
    private static (Project, Conversation)? ReadHeader(FileInfo file, string id, byte[] buffer)
    {
        using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        int length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        int start = 0;
        Project? project = null;
        string? title = null;
        for (int line = 0; line < 10 && start < length; line++)
        {
            int end = Array.IndexOf(buffer, (byte)'\n', start, length - start);
            if (end < 0 && length == buffer.Length) break;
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
        return (project, new Conversation(string.IsNullOrWhiteSpace(title) ? "未命名对话" : title, id));
    }
}
