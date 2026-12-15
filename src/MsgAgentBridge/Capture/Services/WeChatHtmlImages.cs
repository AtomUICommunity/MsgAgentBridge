using System.Text;
using System.Text.RegularExpressions;

namespace MsgAgentBridge.Capture.Services;

/// <summary>解析本次复制的 HTML 片段中按顺序内嵌的图片，不执行 HTML，不下载链接或打开本地路径。</summary>
internal static class WeChatHtmlImages
{
    private static readonly Regex Image = new(@"<img\b[^>]*>", RegexOptions.IgnoreCase |
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromSeconds(1));
    private static readonly Regex Source = new("""\ssrc\s*=\s*["'](?<value>[^"']+)["']""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromSeconds(1));

    /// <summary>只接受数量与正文占位一致的图片序列。每一项单独验证，损坏项留空以免后续图片错位。</summary>
    /// <param name="html">剪贴板 HTML Format 的 UTF-8 字节。</param>
    /// <param name="slots">本次复制中独立图片消息的条数。</param>
    /// <returns>按复制顺序转换的 PNG。格式不确定时返回空列表。</returns>
    internal static IReadOnlyList<byte[]?> Read(byte[] html, int slots)
    {
        if (slots is <= 0 or > 500 || html.Length is 0 or > 32 * 1024 * 1024) return [];
        try
        {
            var fragment = Encoding.UTF8.GetString(html);
            const string start = "<!--StartFragment-->", end = "<!--EndFragment-->";
            int first = fragment.IndexOf(start, StringComparison.OrdinalIgnoreCase);
            int last = fragment.IndexOf(end, StringComparison.OrdinalIgnoreCase);
            if (first >= 0 || last >= 0)
            {
                if (first < 0 || last < first + start.Length) return [];
                fragment = fragment[(first + start.Length)..last];
            }
            var tags = Image.Matches(fragment);
            if (tags.Count != slots) return [];
            var images = new byte[]?[slots];
            int remaining = 12 * 1024 * 1024;
            for (int i = 0; i < Math.Min(slots, 8) && remaining > 0; i++)
            {
                var src = Source.Match(tags[i].Value).Groups["value"].Value;
                int comma = src.IndexOf(',');
                if (comma is <= 0 or > 32 || src[..comma].ToLowerInvariant() is not
                    ("data:image/png;base64" or "data:image/jpeg;base64" or "data:image/webp;base64" or "data:image/gif;base64")) continue;
                var data = new byte[(src.Length - comma) / 4 * 3];
                try
                {
                    if (!Convert.TryFromBase64Chars(src.AsSpan(comma + 1), data, out int written)) continue;
                    if (ClipboardImage.DecodeEncoded(data, written) is not { } png || png.Length > remaining) continue;
                    images[i] = png;
                    remaining -= png.Length;
                }
                finally { Array.Clear(data); }
            }
            return images;
        }
        catch (RegexMatchTimeoutException) { return []; }
    }
}
