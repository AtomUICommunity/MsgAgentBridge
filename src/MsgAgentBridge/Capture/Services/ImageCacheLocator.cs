using System.Runtime.Versioning;

namespace MsgAgentBridge.Capture.Services;

/// <summary>
/// 按文件名到企业微信本地图片缓存里取原图。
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

    /// <summary>列出可能的缓存目录：每个账号的 <c>Cache\Image</c> 及其下的月份子目录。</summary>
    /// <returns>候选目录，按"先月份、后根目录"的顺序展开。</returns>
    private static IEnumerable<string> Directories()
    {
        foreach (var root in Roots())
        {
            foreach (var image in ImageDirectories(root))
            {
                // 少数版本把文件直接放在 Image 下，先试这一层。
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

    /// <summary>列出某个数据根目录下的图片缓存目录。</summary>
    /// <param name="root">企业微信数据根目录。</param>
    /// <returns>形如 <c>&lt;账号&gt;\Cache\Image</c> 与 <c>Global\Image</c> 的目录。</returns>
    private static IEnumerable<string> ImageDirectories(string root)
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
            var image = Path.Combine(account, "Cache", "Image");
            if (Directory.Exists(image)) yield return image;
        }
        var global = Path.Combine(root, "Global", "Image");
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
