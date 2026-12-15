using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MsgAgentBridge.Capture.Models;

namespace MsgAgentBridge.Capture.Services;

/// <summary>将微信逐条导出的文件与同次 CF_HDROP 交叉核对。只读取明确导出的图片，不查找聊天历史或缓存。</summary>
[SupportedOSPlatform("windows")]
internal static class WeChatFileImages
{
    internal const string Format = "x-xwechat-multiselect-copy";
    private static readonly Regex ExportPath = new(
        @"\\xwechat_files\\[^\\]+\\temp\\[^\\]+\\\d{4}-\d{2}\\[a-f0-9]{32}\\[a-f0-9]{32}\.(png|jpe?g|gif|webp|bmp)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    /// <summary>按微信消息数组顺序建立图片对应关系。文件列表的顺序不能用作消息顺序。</summary>
    /// <param name="payload">本次微信多选格式的 UTF-8 JSON 数组。</param>
    /// <param name="drop">本次复制中的 Windows DROPFILES 数据。</param>
    /// <param name="messages">同一剪贴板序号的纯文本解析结果。</param>
    /// <returns>每条图片或表情对应一个位置。无文件时保留空位，整批不匹配时返回空列表。</returns>
    internal static IReadOnlyList<byte[]?> Read(byte[] payload, byte[] drop, IReadOnlyList<ClipboardMessage> messages)
    {
        if (messages.Count is 0 or > 500 || payload.Length > 4 * 1024 * 1024) return [];
        var files = DropPaths(drop);
        if (files.Count == 0) return [];
        var paths = new List<string?>();
        try
        {
            int size = payload.AsSpan().TrimEnd((byte)0).Length;
            using var json = JsonDocument.Parse(payload.AsMemory(0, size), new JsonDocumentOptions { MaxDepth = 8 });
            var items = json.RootElement;
            if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() != messages.Count) return [];
            int index = 0;
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("text", out var text) ||
                    text.ValueKind != JsonValueKind.String) return [];
                var row = WeChatCopyReader.Read(text.GetString()!);
                var expected = messages[index++];
                if (row.Count != 1 || row[0] != expected) return [];
                if (!WeChatCopyReader.IsPicture(expected.Text)) continue;
                string? path = item.TryGetProperty("file", out var file) && file.ValueKind == JsonValueKind.String
                    ? file.GetString() : null;
                paths.Add(path != null && files.Contains(path) ? path : null);
            }
        }
        catch (JsonException) { return []; }

        // 完整核对后才接触文件，坏图、无文件的表情和超限图片都不挤占下一条的位置。
        var images = new byte[]?[paths.Count];
        int remaining = 12 * 1024 * 1024;
        // 未导出文件的表情只占消息位置，不能消耗普通图片的八次文件读取额度。
        for (int i = 0, attempts = 0; i < paths.Count && attempts < 8 && remaining > 0; i++)
        {
            if (paths[i] is not { } path) continue;
            attempts++;
            if (ReadExport(path) is not { } png || png.Length > remaining) continue;
            images[i] = png;
            remaining -= png.Length;
        }
        return images;
    }

    /// <summary>仅接收宽字符路径列表，校验文件区偏移和双空字符结束符，拒绝截断数据。</summary>
    /// <param name="drop">原生 DROPFILES 结构和紧随其后的文件列表。</param>
    /// <returns>本次明确导出的路径集合，不包含从文本推断的任何路径。</returns>
    private static HashSet<string> DropPaths(byte[] drop)
    {
        if (drop.Length is < 24 or > 1024 * 1024 || BinaryPrimitives.ReadInt32LittleEndian(drop.AsSpan(16)) == 0) return [];
        int offset = BinaryPrimitives.ReadInt32LittleEndian(drop);
        if (offset < 20 || offset > drop.Length - 4 || offset % 2 != 0) return [];
        var list = Encoding.Unicode.GetString(drop, offset, (drop.Length - offset) & ~1);
        int end = list.IndexOf("\0\0", StringComparison.Ordinal);
        return end <= 0 ? [] : list[..end].Split('\0').ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>只接受本地固定磁盘中符合微信临时导出布局的图片，拒绝网络路径、重解析点和其他文件。</summary>
    /// <param name="path">由多选格式和系统文件列表同时指定的路径。</param>
    /// <returns>重新编码的 PNG，文件缺失、无效或超限时为空。</returns>
    private static byte[]? ReadExport(string path)
    {
        if (path.Length is < 3 or > 1024 || !char.IsAsciiLetter(path[0]) || path[1..3] != @":\" ||
            path.AsSpan(2).ContainsAny(':', '/') || !ExportPath.IsMatch(path)) return null;
        try
        {
            if (Path.GetFullPath(path) != path || new DriveInfo(path[..3]).DriveType != DriveType.Fixed) return null;
            var file = new FileInfo(path);
            for (var dir = file.Directory; dir != null; dir = dir.Parent)
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return null;
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0) return null;
            using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > 12 * 1024 * 1024) return null;
            var bytes = new byte[(int)stream.Length];
            try
            {
                stream.ReadExactly(bytes);
                return ClipboardImage.DecodeEncoded(bytes, bytes.Length);
            }
            finally { Array.Clear(bytes); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
