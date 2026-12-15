using System.Text.RegularExpressions;
using MsgAgentBridge.Capture.Models;

namespace MsgAgentBridge.Capture.Services;

/// <summary>
/// 解析微信「复制」按钮写进剪贴板的纯文本。
/// <para>
/// 微信 4.x 的多选态不响应 <c>Ctrl+C</c>，但工具栏上的「复制」按钮可用，写的是
/// <c>CF_UNICODETEXT</c>：每条消息是"发送者 / 日期 / 正文"三行起，消息之间空一行，例如
/// <code>
/// 张三
/// 2026年12月14日 17:58
/// 第一条正文
///
/// 李四
/// 2026年12月14日 18:00
/// 第二条正文
/// </code>
/// </para>
/// <para>
/// 正文本身可能带空行，所以<b>不按空行切分</b>，而是以"日期行"为锚点：日期行前一行是发送者，
/// 之后到下一个发送者之前都算正文。
/// </para>
/// </summary>
internal static class WeChatCopyReader
{
    /// <summary>微信写入的日期行，形如 <c>2026年12月14日 17:58</c>。</summary>
    private static readonly Regex Header = new(
        @"^(?<year>\d{4})年(?<month>\d{1,2})月(?<day>\d{1,2})日\s+(?<hour>\d{1,2}):(?<minute>\d{2})$",
        RegexOptions.CultureInvariant);

    /// <summary>图片消息在剪贴板里是 <c>[图片] 微信图片_xxx.dat</c>，那串文件名是加密的图片缓存，留着无意义。</summary>
    private static readonly Regex ImageOnly = new(@"^\[图片\](?:[ \t]+[^\r\n/\\]+\.dat)?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>将独立的图片和动画表情都纳入附件顺序，普通文字里的表情符号保持原文。</summary>
    /// <param name="body">已解析的单条正文。</param>
    /// <returns>该条消息需要保留一个图片位置时为真。</returns>
    internal static bool IsPicture(string body) => body is "[图片]" or "[动画表情]";

    /// <summary>判断微信单独导出的视频消息，避免把视频封面填入图片或表情位置。</summary>
    /// <param name="body">已解析的单条正文。</param>
    /// <returns>纯视频标记或附有视频文件名的消息为真。</returns>
    internal static bool IsVideo(string body) => body == "[视频]" || body.StartsWith("[视频] ", StringComparison.Ordinal)
        && !body.Contains('\n') && body.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase);

    /// <summary>把剪贴板纯文本还原成消息列表。</summary>
    /// <param name="text">「复制」按钮写入的原文。</param>
    /// <returns>按原始顺序排列的消息；无法识别出任何消息时为空。</returns>
    internal static IReadOnlyList<ClipboardMessage> Read(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        // 日期行是消息头的第二行，它的前一行就是发送者。
        var heads = new List<int>();
        for (var i = 1; i < lines.Length; i++)
            if (Header.IsMatch(lines[i].Trim())) heads.Add(i);
        if (heads.Count == 0) return Fallback(lines);

        var messages = new List<ClipboardMessage>(heads.Count);
        // 第一个消息头之前可能还有内容（系统提示、打招呼语），单独留一条，不静默丢。
        // 注意减去发送者那一行：heads[0]-1 已经是第一条消息的发送者。
        var leading = Join(lines, 0, heads[0] - 2);
        if (leading.Length > 0) Append(messages, "", null, leading);
        for (var k = 0; k < heads.Count; k++)
        {
            var head = heads[k];
            var end = k + 1 < heads.Count ? heads[k + 1] - 2 : lines.Length - 1;
            Append(messages, lines[head - 1].Trim(), Time(lines[head].Trim()), Join(lines, head + 1, end));
        }
        return messages;
    }

    /// <summary>没有消息头时保留整段正文，仅将明确的连续图片行分开。</summary>
    /// <param name="lines">剪贴板文本按行拆开的结果。</param>
    /// <returns>纯图片序列或单条完整正文。</returns>
    private static IReadOnlyList<ClipboardMessage> Fallback(string[] lines)
    {
        var body = Join(lines, 0, lines.Length - 1);
        if (body.Length == 0) return [];
        var messages = new List<ClipboardMessage>();
        Append(messages, "", null, body);
        return messages;
    }

    /// <summary>取指定行区间，去掉首尾的空行；中间的空行属于正文，保留。</summary>
    /// <param name="lines">全部行。</param>
    /// <param name="from">起始下标，含。</param>
    /// <param name="to">结束下标，含。</param>
    /// <returns>拼接后的正文，全空时为空串。</returns>
    private static string Join(string[] lines, int from, int to)
    {
        from = Math.Max(from, 0);
        to = Math.Min(to, lines.Length - 1);
        while (from <= to && string.IsNullOrWhiteSpace(lines[from])) from++;
        while (to >= from && string.IsNullOrWhiteSpace(lines[to])) to--;
        if (from > to) return string.Empty;
        var body = new string[to - from + 1];
        for (var i = from; i <= to; i++) body[i - from] = lines[i].TrimEnd();
        return string.Join('\n', body);
    }

    /// <summary>同一消息头下的连续图片行分别保留位置，避免只把最后一条独立的图片识别为附件。</summary>
    /// <param name="messages">按复制顺序追加的结果。</param>
    /// <param name="sender">此段发送人，无消息头时为空字符串。</param>
    /// <param name="time">此段消息时间，无法解析时为空。</param>
    /// <param name="body">保留了段内换行的消息正文。</param>
    private static void Append(List<ClipboardMessage> messages, string sender, DateTimeOffset? time, string body)
    {
        if (body.Contains("[图片]", StringComparison.Ordinal))
        {
            var rows = body.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            // 普通文字提到“[图片]”时不拆分，引用、说明和聊天原文仍保持完整。
            if (rows.Length > 0 && rows.All(row => ImageOnly.IsMatch(row)))
            {
                foreach (var _ in rows) messages.Add(new(sender, time, "[图片]"));
                return;
            }
        }
        messages.Add(new(sender, time, body));
    }

    /// <summary>解析日期行。微信写的是本机本地时间，不带时区。</summary>
    /// <param name="line">已确认匹配格式的日期行。</param>
    /// <returns>带本机时区偏移的时间；日期本身非法时为空。</returns>
    private static DateTimeOffset? Time(string line)
    {
        var match = Header.Match(line);
        if (!match.Success) return null;
        try
        {
            var local = new DateTime(
                int.Parse(match.Groups["year"].Value, System.Globalization.CultureInfo.InvariantCulture),
                int.Parse(match.Groups["month"].Value, System.Globalization.CultureInfo.InvariantCulture),
                int.Parse(match.Groups["day"].Value, System.Globalization.CultureInfo.InvariantCulture),
                int.Parse(match.Groups["hour"].Value, System.Globalization.CultureInfo.InvariantCulture),
                int.Parse(match.Groups["minute"].Value, System.Globalization.CultureInfo.InvariantCulture),
                0, DateTimeKind.Local);
            return new DateTimeOffset(local);
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }
}
