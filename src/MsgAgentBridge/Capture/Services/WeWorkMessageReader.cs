using System.Text;
using MsgAgentBridge.Capture.Models;

namespace MsgAgentBridge.Capture.Services;

/// <summary>
/// 解析企业微信在多选态按 Ctrl+C 时写入的私有剪贴板格式。
/// <para>
/// 原始数据形如 <c>"22 serialization::archive 19 0 0 1 0 6857 " + protobuf</c>：
/// 外层是 Boost.Serialization 的文本归档头，真正的消息集合是一段 protobuf。
/// 顶层 <c>#8</c> 是集合容器，其中重复的 <c>#1</c> 各对应一条勾选消息：
/// 发送者在 <c>#11</c>，Unix 秒时间在 <c>#2</c>，正文在 <c>#101</c>。
/// </para>
/// <para>
/// 正文本身又套了一层"类型标记 + 长度 + UTF-8"的编码，且不同消息类型的标记长度不同
/// （纯文本 1 字节、图文 2 字节），所以这里不写死偏移，而是逐字节试探
/// "长度字段是否恰好等于剩余字节数"，只有对得上才认作正文。
/// </para>
/// </summary>
internal static class WeWorkMessageReader
{
    /// <summary>企业微信注册的剪贴板格式名。</summary>
    internal const string FormatName = "WeWork Message";

    /// <summary>递归上限。正常结构不超过四层，超出即视为异常数据。</summary>
    private const int MaxDepth = 12;

    /// <summary>Unix 秒的合理区间，用来挡掉把随机整数当成时间戳。</summary>
    private const ulong MinUnix = 946_684_800;      // 2000-01-01
    private const ulong MaxUnix = 4_102_444_800;    // 2100-01-01

    private static readonly string[] ImageSuffixes = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp"];

    /// <summary>把一份 <see cref="FormatName"/> 内容还原成按客户端顺序排列的消息。</summary>
    /// <param name="payload">剪贴板里该格式的原始字节。</param>
    /// <returns>消息列表；结构无法识别时为空集合，不抛异常。</returns>
    internal static IReadOnlyList<ClipboardMessage> Read(byte[] payload)
    {
        var messages = new List<ClipboardMessage>();
        if (payload.Length == 0) return messages;
        var (start, length) = PayloadRange(payload);
        if (length == 0) return messages;
        foreach (var record in FindRecords(payload, start, length))
        {
            var fields = Fields(payload, record.Offset, record.Length);
            if (fields.Count == 0) continue;
            var sender = string.Empty;
            DateTimeOffset? time = null;
            Field? content = null;
            foreach (var field in fields)
            {
                if (field.Number == 11 && field.Wire == 2) sender = Decode(payload, field.Offset, field.Length) ?? string.Empty;
                else if (field.Number == 2 && field.Wire == 0 && field.Value is >= MinUnix and <= MaxUnix)
                    time = DateTimeOffset.FromUnixTimeSeconds((long)field.Value);
                else if (field.Number == 101 && field.Wire == 2) content ??= field;
            }
            string? text = null;
            if (content is { } body)
            {
                var found = new List<Candidate>();
                Collect(payload, body.Offset, body.Length, 0, found);
                text = Choose(found);
            }
            // 企业微信视频为 #102，图片和文件共用 #103。只认顶层附件，不读取 #20 的引用副本。
            if (text == null && fields.FirstOrDefault(f => f.Wire == 2 && f.Number is 102 or 103) is { Number: 102 or 103 } media)
            {
                bool video = media.Number == 102;
                var parts = Parse(payload, media.Offset, media.Length, out bool complete);
                var nameField = parts.FirstOrDefault(f => f.Wire == 2 && f.Number == (video ? 107 : 2));
                string? name = complete && nameField.Length is > 0 and <= 1024
                    ? Decode(payload, nameField.Offset, nameField.Length) : null;
                // 只使用结构化纯文件名。#102.1 即使形似完整路径也不能用来直接访问磁盘。
                if (name is { Length: <= 260 } && !name.Contains("..", StringComparison.Ordinal) &&
                    name.IndexOfAny(['/', '\\', ':', '\r', '\n', '\t']) < 0 && !IsImageName(name) &&
                    (video ? name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) : Path.HasExtension(name)))
                {
                    var size = parts.FirstOrDefault(f => f.Wire == 0 && f.Number == (video ? 3 : 4));
                    messages.Add(new ClipboardMessage(sender, time, video ? "[视频]" : "[文件]")
                    {
                        VideoName = video ? name : null,
                        FileName = video ? null : name,
                        AttachmentSize = size.Number != 0 && size.Value <= long.MaxValue ? (long)size.Value : null
                    });
                    continue;
                }
                if (video)
                {
                    // 没有可靠的原片名称时仍保留消息，绝不附带视频封面。
                    messages.Add(new ClipboardMessage(sender, time, "[视频，未附带]"));
                    continue;
                }
            }
            var image = text == null ? ImageName(payload, record) : null;
            var shown = text ?? (image != null ? Placeholder(payload, record) : "[非文本消息]");
            messages.Add(new ClipboardMessage(sender, time, shown) { ImageName = image });
        }
        return messages;
    }

    /// <summary>按 Boost 归档头声明的长度定位 protobuf，排除归档换行和剪贴板内存填充。</summary>
    /// <param name="data">完整剪贴板内容。</param>
    /// <returns>无归档头时使用原始 protobuf；有归档头但长度不符时拒绝整批。</returns>
    private static (int Offset, int Length) PayloadRange(byte[] data)
    {
        var index = data.AsSpan().IndexOf("serialization::archive"u8);
        if (index < 0) return (0, data.Length);
        var cursor = index + "serialization::archive".Length;
        // 不同版本的计数字段数量不同，只有正文之后恰好是合法归档尾的字段才是长度。
        while (cursor < data.Length)
        {
            while (cursor < data.Length && data[cursor] == (byte)' ') cursor++;
            long value = 0;
            var digits = 0;
            while (cursor < data.Length && data[cursor] is >= (byte)'0' and <= (byte)'9' && value <= data.Length)
            {
                value = value * 10 + (data[cursor] - '0');
                digits++;
                cursor++;
            }
            if (digits == 0 || cursor >= data.Length || data[cursor] != (byte)' ') return default;
            var body = cursor + 1;
            if (value <= 0 || value > data.Length - body) continue;
            // 企业微信 5.0.16 的归档可能以 LF 结束。只检查声明范围以外的字节，
            // 避免误删 protobuf 内部合法的 0x0A 或 0x00。
            var tail = data.AsSpan(body + (int)value);
            if (tail.StartsWith("\r\n"u8)) tail = tail[2..];
            else if (tail.StartsWith("\n"u8)) tail = tail[1..];
            if (tail.IndexOfAnyExcept((byte)0) < 0) return (body, (int)value);
        }
        return default;
    }

    /// <summary>找出集合里的每条消息记录。</summary>
    /// <param name="data">完整内容。</param>
    /// <param name="offset">protobuf 起点。</param>
    /// <param name="length">可用长度。</param>
    /// <returns>记录在缓冲区中的位置。</returns>
    private static List<Field> FindRecords(byte[] data, int offset, int length)
    {
        var top = Fields(data, offset, length);
        foreach (var field in top)
        {
            if (field.Number != 8 || field.Wire != 2) continue;
            var records = Fields(data, field.Offset, field.Length).Where(f => f.Number == 1 && f.Wire == 2).ToList();
            if (records.Count > 0) return records;
        }
        // 没有集合容器时退回"顶层重复 #1"，兼容只复制一条消息的情形。
        return top.Where(f => f.Number == 1 && f.Wire == 2).ToList();
    }

    /// <summary>
    /// 收集一段正文里所有可能的文本候选，再由 <see cref="Choose"/> 挑一条。
    /// </summary>
    /// <remarks>
    /// 正文外面可能套着不止一层长度前缀（整条消息一层、内容块一层、纯文本一层），
    /// 而每一层的"长度恰好等于剩余字节数"都成立，所以就近匹配会把外层长度字节当成正文的第一个字符
    /// （实测出现过正文以 <c>=</c>、<c>\</c> 开头）。这里全部收集后按层数挑最深的。
    /// </remarks>
    /// <param name="data">完整内容。</param>
    /// <param name="offset">段落起点。</param>
    /// <param name="length">段落长度。</param>
    /// <param name="depth">递归层数。</param>
    /// <param name="found">候选收集器。</param>
    private static void Collect(byte[] data, int offset, int length, int depth, List<Candidate> found)
    {
        if (length <= 0 || depth > MaxDepth) return;
        var end = offset + length;
        // 正文前的类型标记是 1 或 2 字节，逐个偏移试探，靠"长度恰好等于剩余字节数"自校验。
        for (var skip = 0; skip <= 3 && offset + skip < end; skip++)
        {
            var cursor = offset + skip;
            if (!TryVarint(data, ref cursor, end, out var size) || size == 0) continue;
            if ((ulong)(end - cursor) != size) continue;
            Collect(data, cursor, (int)size, depth + 1, found);
            if (Decode(data, cursor, (int)size) is { } text)
                found.Add(new Candidate(text, depth + 1, found.Count, IsQuote(text)));
        }
        // 这一层不是长度前缀而是 protobuf 容器时，继续在子字段里找。
        foreach (var field in Parse(data, offset, length, out var complete))
        {
            if (!complete || field.Wire != 2 || field.Length <= 0) continue;
            Collect(data, field.Offset, field.Length, depth + 1, found);
        }
    }

    /// <summary>从候选里挑出真正的消息正文。</summary>
    /// <remarks>
    /// 先取层数最深的；同一层里先排除"引用块"——引用回复消息会把被引用的那条渲染成
    /// <c>"某人：\n内容"\n------</c> 一并放进正文区，它和真正的回复正文层数相同，
    /// 只按层数挑会拿到引用而不是回复。都不像引用块时取文档顺序靠后的那条。
    /// </remarks>
    /// <param name="found">候选集合。</param>
    /// <returns>正文；没有候选时为空。</returns>
    private static string? Choose(List<Candidate> found)
    {
        if (found.Count == 0) return null;
        var deepest = found.Max(candidate => candidate.Depth);
        var same = found.Where(candidate => candidate.Depth == deepest).ToList();
        var plain = same.Where(candidate => !candidate.Quote).ToList();
        return (plain.Count > 0 ? plain[^1] : same[^1]).Text;
    }

    /// <summary>判断一段文本是不是"引用块"的渲染结果：最后一行只有横线。</summary>
    /// <param name="text">候选正文。</param>
    /// <returns>以三个以上横线结尾时为真。</returns>
    private static bool IsQuote(string text)
    {
        var trimmed = text.TrimEnd();
        var start = trimmed.Length;
        while (start > 0 && trimmed[start - 1] == '-') start--;
        return trimmed.Length - start >= 3;
    }

    /// <summary>把一段字节解成可读文本。</summary>
    /// <param name="data">完整内容。</param>
    /// <param name="offset">起点。</param>
    /// <param name="length">长度。</param>
    /// <returns>去掉首尾空白后的文本；含控制字符或非法 UTF-8 时为空。</returns>
    private static string? Decode(byte[] data, int offset, int length)
    {
        if (length <= 0) return null;
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(data, offset, length);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
        foreach (var character in text)
            if (char.IsControl(character) && character is not ('\t' or '\r' or '\n')) return null;
        text = text.Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>非文本消息的占位符。</summary>
    /// <param name="data">完整内容。</param>
    /// <param name="record">当前记录。</param>
    /// <returns>图片或通用占位符，保证条数与勾选数一致。</returns>
    private static string Placeholder(byte[] data, Field record)
    {
        var span = data.AsSpan(record.Offset, record.Length);
        var image = false;
        foreach (var suffix in ImageSuffixes)
        {
            if (span.IndexOf(Encoding.ASCII.GetBytes(suffix)) < 0) continue;
            image = true;
            break;
        }
        if (!image) return "[非文本消息]";
        // 剪贴板里只有图片的文件名和哈希，没有像素；原图由调用方按文件名去本地缓存取。
        // 客户端若对这张图做过文字识别，那段文字在记录里，带出来比一句"[图片]"有用。
        return ImageText(data, record) is { } text ? $"[图片] 客户端识别的图片内文字：{text}" : "[图片]";
    }

    /// <summary>取图片消息的原图文件名。</summary>
    /// <param name="data">完整内容。</param>
    /// <param name="record">当前记录。</param>
    /// <returns>不带路径的文件名；记录里没有图片名时为空。</returns>
    private static string? ImageName(byte[] data, Field record)
    {
        foreach (var field in Parse(data, record.Offset, record.Length, out _))
        {
            if (field.Wire != 2) continue;
            if (FindName(data, field.Offset, field.Length, 0) is { } name) return name;
        }
        return null;
    }

    /// <summary>在记录里递归找形如 <c>xxx.png</c> 的文件名。</summary>
    /// <param name="data">完整内容。</param>
    /// <param name="offset">段落起点。</param>
    /// <param name="length">段落长度。</param>
    /// <param name="depth">递归层数。</param>
    /// <returns>找到的文件名；没有时为空。</returns>
    private static string? FindName(byte[] data, int offset, int length, int depth)
    {
        if (length <= 0 || depth > MaxDepth) return null;
        if (Decode(data, offset, length) is { Length: >= 5 and <= 260 } text && IsImageName(text)) return text;
        foreach (var field in Parse(data, offset, length, out var complete))
        {
            if (!complete || field.Wire != 2 || field.Length <= 0) continue;
            if (FindName(data, field.Offset, field.Length, depth + 1) is { } name) return name;
        }
        return null;
    }

    /// <summary>判断一个字符串是不是纯文件名形式的图片名。</summary>
    /// <param name="text">候选字符串。</param>
    /// <returns>不含路径分隔符且以图片后缀结尾时为真。</returns>
    private static bool IsImageName(string text)
    {
        if (text.Contains('\\') || text.Contains('/') || text.Contains("..", StringComparison.Ordinal)) return false;
        foreach (var suffix in ImageSuffixes)
            if (text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>取图片消息里客户端自带的文字识别结果。</summary>
    /// <param name="data">完整内容。</param>
    /// <param name="record">当前记录。</param>
    /// <returns>识别出的文字；没有做过识别或文字过短时为空。</returns>
    private static string? ImageText(byte[] data, Field record)
    {
        foreach (var content in Parse(data, record.Offset, record.Length, out _))
        {
            if (content.Number != 17 || content.Wire != 2) continue;
            foreach (var media in Parse(data, content.Offset, content.Length, out _))
            {
                if (media.Number != 1042 || media.Wire != 2) continue;
                foreach (var field in Parse(data, media.Offset, media.Length, out _))
                    // 太短的多半是残留字符而不是识别结果，带进正文只会变成噪声。
                    if (field.Number == 2 && field.Wire == 2 &&
                        Decode(data, field.Offset, field.Length) is { Length: >= 12 } text) return text;
            }
        }
        return null;
    }

    /// <summary>把一段字节按 protobuf wire format 拆成字段。</summary>
    /// <param name="data">完整内容。</param>
    /// <param name="offset">起点。</param>
    /// <param name="length">长度。</param>
    /// <returns>已解析的字段；中途结构异常时返回已解析的部分。</returns>
    private static List<Field> Fields(byte[] data, int offset, int length) => Parse(data, offset, length, out _);

    /// <summary>按 protobuf wire format 拆字段，并报告是否完整消费了整段。</summary>
    /// <param name="data">完整内容。</param>
    /// <param name="offset">起点。</param>
    /// <param name="length">长度。</param>
    /// <param name="complete">恰好解析到段落末尾时为真。正文文本通常解不满，据此排除误判。</param>
    /// <returns>已解析的字段。</returns>
    private static List<Field> Parse(byte[] data, int offset, int length, out bool complete)
    {
        var fields = new List<Field>();
        var cursor = offset;
        var end = offset + length;
        complete = false;
        while (cursor < end)
        {
            if (!TryVarint(data, ref cursor, end, out var key)) return fields;
            var number = (int)(key >> 3);
            var wire = (int)(key & 7);
            if (number == 0) return fields;
            switch (wire)
            {
                case 0:
                    if (!TryVarint(data, ref cursor, end, out var value)) return fields;
                    fields.Add(new Field(number, wire, cursor, 0, value));
                    break;
                case 1:
                    if (cursor + 8 > end) return fields;
                    fields.Add(new Field(number, wire, cursor, 8, 0));
                    cursor += 8;
                    break;
                case 5:
                    if (cursor + 4 > end) return fields;
                    fields.Add(new Field(number, wire, cursor, 4, 0));
                    cursor += 4;
                    break;
                case 2:
                    if (!TryVarint(data, ref cursor, end, out var size) || size > (ulong)(end - cursor)) return fields;
                    fields.Add(new Field(number, wire, cursor, (int)size, 0));
                    cursor += (int)size;
                    break;
                default:
                    // 3/4 是已废弃的分组写法，真实数据里不出现；遇到即认为结构不可信。
                    return fields;
            }
        }
        complete = true;
        return fields;
    }

    /// <summary>读一个 protobuf varint。</summary>
    /// <param name="data">完整内容。</param>
    /// <param name="cursor">读取位置，成功后前移。</param>
    /// <param name="end">可用范围上界。</param>
    /// <param name="value">解出的数值。</param>
    /// <returns>读到完整 varint 时为真。</returns>
    private static bool TryVarint(byte[] data, ref int cursor, int end, out ulong value)
    {
        value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            if (cursor >= end) return false;
            var current = data[cursor++];
            value |= (ulong)(current & 0x7F) << shift;
            if ((current & 0x80) == 0) return true;
        }
        return false;
    }

    /// <summary>一个已解析的 protobuf 字段。wire 为 2 时 Offset/Length 指向负载，wire 为 0 时 Value 是数值。</summary>
    private readonly record struct Field(int Number, int Wire, int Offset, int Length, ulong Value);

    /// <summary>一条正文候选。<paramref name="Order"/> 是它在文档里的先后，用于同层比较。</summary>
    private readonly record struct Candidate(string Text, int Depth, int Order, bool Quote);
}
