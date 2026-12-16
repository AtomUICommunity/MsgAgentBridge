using System.Runtime.Versioning;
using MsgAgentBridge.Routing.Models;

namespace MsgAgentBridge.Capture.Services;

/// <summary>
/// 按附件文件名匹配企业微信本机 Cache 下的 Image 原图、Video 原片和 File 普通文件。
/// <para>
/// 剪贴板里只有图片的文件名和哈希，没有像素；但客户端把收到和发出的图片缓存在
/// <c>Documents\WXWork\&lt;账号&gt;\Cache\Image\&lt;年-月&gt;\&lt;文件名&gt;</c>，
/// 名字一模一样，所以按名字就能把原图取回来，屏幕外的图片同样适用。
/// </para>
/// <para>
/// 只做"按确切文件名查一个文件"，不遍历、不读聊天数据库、不解析客户端私有格式。
/// 数据目录不在默认位置时，可用环境变量 <c>MSGBRIDGE_WXWORK_FILES</c> 指定。
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ImageCacheLocator
{
    /// <summary>单张图片的大小上限，与预览的图片总预算同量级。</summary>
    private const int MaxBytes = 12 * 1024 * 1024;

    /// <summary>各图片格式的文件头，读到的内容必须是其中一种才算图片。</summary>
    private static readonly byte[][] Signatures =
    [
        [0x89, 0x50, 0x4E, 0x47],             // PNG
        [0xFF, 0xD8, 0xFF],                   // JPEG
        [0x47, 0x49, 0x46, 0x38],             // GIF
        [0x42, 0x4D],                         // BMP
        [0x52, 0x49, 0x46, 0x46]              // RIFF（WebP）
    ];

    /// <summary>按文件名取原图。</summary>
    /// <param name="name">剪贴板里记录的图片文件名，不带路径。</param>
    /// <returns>图片字节；缓存里没有、名字不安全或内容不是图片时为空。</returns>
    internal static byte[]? Find(string name)
    {
        if (!IsSafeName(name)) return null;
        foreach (var directory in Directories())
        {
            try
            {
                var path = Path.Combine(directory, name);
                if (!File.Exists(path)) continue;
                var info = new FileInfo(path);
                if (info.Length is <= 0 or > MaxBytes) continue;
                var bytes = File.ReadAllBytes(path);
                if (LooksLikeImage(bytes)) return bytes;
            }
            catch (Exception)
            {
                // 权限不足、文件正被客户端占用等情况只放弃这一处，不影响其它候选目录。
            }
        }
        return null;
    }

    /// <summary>判断文件名是否只由名字本身构成，杜绝借此访问缓存目录之外的文件。</summary>
    /// <param name="name">候选文件名。</param>
    /// <returns>不含路径分隔符、不是相对路径、长度合理时为真。</returns>
    internal static bool IsSafeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 260) return false;
        if (name.Contains('\\') || name.Contains('/') || name.Contains(':')) return false;
        if (name.Contains("..", StringComparison.Ordinal)) return false;
        return name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }

    /// <summary>核对视频或文件的名称和大小。不同账号或月份存在多个匹配时放弃，避免误发。</summary>
    /// <param name="name">已从附件字段提取的纯文件名。</param>
    /// <param name="video">是否从 Video 目录匹配，普通附件从 File 目录匹配。</param>
    /// <param name="size">企业微信提供的原文件字节数，缺失时仅接受唯一同名项。</param>
    /// <param name="cacheRoot">测试时隔离的缓存根目录，默认使用企业微信数据目录。</param>
    /// <returns>唯一匹配且可读的本机附件，无法确认时为空。</returns>
    internal static LocalAttachment? FindAttachment(string name, bool video, long? size, string? cacheRoot = null)
    {
        if (!IsSafeName(name) || (video && !name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))) return null;
        string? found = null;
        foreach (var directory in Directories(video ? "Video" : "File", cacheRoot))
        {
            try
            {
                var path = Path.Combine(directory, name);
                if (!File.Exists(path) || (size.HasValue && new FileInfo(path).Length != size)) continue;
                if (found != null && !string.Equals(found, path, StringComparison.OrdinalIgnoreCase)) return null;
                found = path;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return null;
            }
        }
        return found == null ? null : LocalAttachment.Open(found);
    }

    /// <summary>列出指定媒体的缓存目录及其月份子目录。</summary>
    /// <param name="kind">固定的 Image、Video 或 File 子目录名称。</param>
    /// <param name="cacheRoot">测试环境的独立数据根，防止访问真实缓存。</param>
    /// <returns>依次返回媒体目录和其月份子目录。</returns>
    private static IEnumerable<string> Directories(string kind = "Image", string? cacheRoot = null)
    {
        foreach (var root in cacheRoot == null ? Roots() : [cacheRoot])
        {
            foreach (var image in MediaDirectories(root, kind))
            {
                // 少数版本把文件直接放在媒体目录下，先试这一层。
                yield return image;
                string[] months;
                try
                {
                    months = Directory.GetDirectories(image);
                }
                catch (Exception)
                {
                    continue;
                }
                foreach (var month in months) yield return month;
            }
        }
    }

    /// <summary>列出某个数据根目录下的媒体缓存目录。</summary>
    /// <param name="root">企业微信数据根目录。</param>
    /// <param name="kind">固定的媒体子目录名称。</param>
    /// <returns>账号缓存和全局缓存中匹配的目录。</returns>
    private static IEnumerable<string> MediaDirectories(string root, string kind)
    {
        string[] accounts;
        try
        {
            accounts = Directory.GetDirectories(root);
        }
        catch (Exception)
        {
            yield break;
        }
        foreach (var account in accounts)
        {
            var image = Path.Combine(account, "Cache", kind);
            if (Directory.Exists(image)) yield return image;
        }
        var global = Path.Combine(root, "Global", kind);
        if (Directory.Exists(global)) yield return global;
    }

    /// <summary>企业微信数据根目录。</summary>
    /// <returns>按优先级排列的候选根目录。</returns>
    private static IEnumerable<string> Roots()
    {
        var custom = Environment.GetEnvironmentVariable("MSGBRIDGE_WXWORK_FILES");
        if (!string.IsNullOrWhiteSpace(custom)) yield return custom;
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (!string.IsNullOrEmpty(documents)) yield return Path.Combine(documents, "WXWork");
    }

    /// <summary>按文件头确认读到的是图片而不是别的文件。</summary>
    /// <param name="bytes">文件内容。</param>
    /// <returns>命中任一图片签名时为真。</returns>
    private static bool LooksLikeImage(byte[] bytes)
    {
        foreach (var signature in Signatures)
            if (bytes.Length >= signature.Length && bytes.AsSpan(0, signature.Length).SequenceEqual(signature)) return true;
        return false;
    }
}
