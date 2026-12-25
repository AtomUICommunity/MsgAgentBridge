using System.Text;
using MsgAgentBridge.Capture.Services;
using MsgAgentBridge.Presentation.ViewModels;
using MsgAgentBridge.Tests.Presentation;
using Xunit;

namespace MsgAgentBridge.Tests.Capture;

/// <summary>
/// 用合成数据验证企业微信剪贴板私有格式的解析，不依赖真实客户端、不包含任何真实聊天内容。
/// </summary>
public sealed class WeWorkMessageReaderTests
{
    /// <summary>按 protobuf wire format 编码一个 varint 字段。</summary>
    private static byte[] VarintField(int number, ulong value) =>
        [.. Varint((ulong)(number << 3)), .. Varint(value)];

    /// <summary>按 protobuf wire format 编码一个长度前缀字段。</summary>
    private static byte[] BytesField(int number, byte[] payload) =>
        [.. Varint((ulong)((number << 3) | 2)), .. Varint((ulong)payload.Length), .. payload];

    /// <summary>编码一个 protobuf varint。</summary>
    private static byte[] Varint(ulong value)
    {
        var bytes = new List<byte>();
        do
        {
            var current = (byte)(value & 0x7F);
            value >>= 7;
            bytes.Add(value == 0 ? current : (byte)(current | 0x80));
        }
        while (value != 0);
        return [.. bytes];
    }

    /// <summary>拼字节序列。</summary>
    private static byte[] Join(params byte[][] parts)
    {
        var buffer = new List<byte>();
        foreach (var part in parts) buffer.AddRange(part);
        return [.. buffer];
    }

    /// <summary>正文编码：类型标记 + 长度 + UTF-8。标记长度与真实数据一样有一字节和两字节两种。</summary>
    private static byte[] Content(string text, bool wide)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return wide
            ? Join([0x20, 0x0A], Varint((ulong)bytes.Length), bytes)
            : Join([0x0A], Varint((ulong)bytes.Length), bytes);
    }

    /// <summary>构造一条消息记录。</summary>
    private static byte[] Record(string sender, long unix, byte[]? content, params byte[][] extras) =>
        Join(
            VarintField(1, 1),
            VarintField(2, (ulong)unix),
            BytesField(11, Encoding.UTF8.GetBytes(sender)),
            content == null ? [] : BytesField(101, content),
            Join(extras));

    /// <summary>套上 Boost.Serialization 文本归档头。</summary>
    private static byte[] Archive(byte[] blob) =>
        Join(Encoding.ASCII.GetBytes($"22 serialization::archive 19 0 0 1 0 {blob.Length} "), blob);

    /// <summary>把记录列表装进集合容器。真实数据里每条记录是容器下的一个 <c>#1</c> 子消息。</summary>
    private static byte[] Collection(params byte[][] records) =>
        Join(VarintField(7, (ulong)records.Length), BytesField(8, Join(records.Select(record => BytesField(1, record)).ToArray())));

    /// <summary>复制版本已变化但私有数据尚未就绪时，等待同一客户端写完，再核对悬浮入口的实际预览。</summary>
    [Fact]
    public async Task DelayedPrivateFormatReachesToolbarPreview()
    {
        if (!OperatingSystem.IsWindows()) return;
        int polls = 0, reads = 0;
        var payload = Archive(Collection(Record("甲", 1_700_000_001, Content("第一条", false)),
            Record("乙", 1_700_000_002, Content("第二条", true))));
        var batch = MultiSelectCopy.WaitForWeWork(7, 12,
            () => ++polls == 1 ? (7u, 12, true) : (8u, 12, true),
            stamp =>
            {
                Assert.Equal(8u, stamp);
                return ++reads == 1 ? null : payload;
            }, default);
        var desktop = new SimulatedDesktop();
        using var vm = new MainViewModel([desktop], desktop);
        await vm.FromToolbarAsync(0, batch);
        Assert.Contains("甲：第一条", vm.Quote);
        Assert.Contains("乙：第二条", vm.Quote);
        Assert.Equal(2, reads);
        Assert.Equal(0, desktop.Reads);
    }

    /// <summary>等待期间若前台窗口或剪贴板持有者发生变化，不能再接收随后出现的数据。</summary>
    [Theory]
    [InlineData(99, true)]
    [InlineData(12, false)]
    public void StopsWaitingWhenSourceChanges(int owner, bool current)
    {
        if (!OperatingSystem.IsWindows()) return;
        int reads = 0;
        var result = MultiSelectCopy.WaitForWeWork(7, 12,
            () => reads == 0 ? (8u, 12, true) : (9u, owner, current),
            _ => { reads++; return null; }, default);
        Assert.Null(result);
        Assert.Equal(1, reads);
    }

    /// <summary>读到消息后仍需复核版本，期间发生新的复制时丢弃这批数据。</summary>
    [Fact]
    public void RejectsClipboardReplacementDuringRead()
    {
        if (!OperatingSystem.IsWindows()) return;
        uint version = 8;
        var result = MultiSelectCopy.WaitForWeWork(7, 12, () => (version, 12, true), _ =>
        {
            version++;
            return Archive(Collection(Record("甲", 1_700_000_001, Content("过期消息", false))));
        }, default);
        Assert.Null(result);
    }

    /// <summary>每条勾选消息都要还原出发送者、时间和正文，且保持客户端给出的顺序。</summary>
    [Fact]
    public void ReadsSenderTimeAndBodyInOrder()
    {
        var payload = Archive(Collection(
            Record("张三", 1_700_000_001, Content("你好", wide: false)),
            Record("李四", 1_700_000_002, Content("这是第二条测试消息吗？", wide: true))));

        var messages = WeWorkMessageReader.Read(payload);

        Assert.Equal(2, messages.Count);
        Assert.Equal("张三", messages[0].Sender);
        Assert.Equal("你好", messages[0].Text);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_700_000_001), messages[0].Time);
        Assert.Equal("李四", messages[1].Sender);
        Assert.Equal("这是第二条测试消息吗？", messages[1].Text);
    }

    /// <summary>图片消息没有正文，必须留占位符，不能因为解不出文字就少一条。</summary>
    [Fact]
    public void KeepsNonTextRecordAsPlaceholder()
    {
        var payload = Archive(Collection(
            Record("张三", 1_700_000_001, null, BytesField(103, Encoding.UTF8.GetBytes("企业微信截图_1.png"))),
            Record("张三", 1_700_000_003, Content("后面这条是文字", wide: false))));

        var messages = WeWorkMessageReader.Read(payload);

        Assert.Equal(2, messages.Count);
        Assert.Equal("[图片]", messages[0].Text);
        Assert.Equal("后面这条是文字", messages[1].Text);
    }

    /// <summary>企业微信视频优先于同条消息的封面，正文、昵称、路径和普通消息均不能触发视频查找。</summary>
    [Fact]
    public void RecognizesOnlyStructuredVideoNames()
    {
        var media = BytesField(102, Join(BytesField(1, "ignored/clip.MP4"u8.ToArray()),
            VarintField(3, 1234), BytesField(107, "clip.MP4"u8.ToArray())));
        var payload = Archive(Collection(
            Record("甲", 1_700_000_001, null, media),
            Record("乙", 1_700_000_002, Content("clip.mp4", false), media),
            Record("clip.mp4", 1_700_000_003, null),
            Record("丙", 1_700_000_004, null, BytesField(102, BytesField(107, "../other.mp4"u8.ToArray()))),
            Record("丁", 1_700_000_005, null, BytesField(103, Join(BytesField(2, "测试.txt"u8.ToArray()), VarintField(4, 42))))));
        var messages = WeWorkMessageReader.Read(payload);
        Assert.Equal(5, messages.Count);
        Assert.Equal(1234L, messages[0].AttachmentSize);
        Assert.Equal("测试.txt", messages[4].FileName);
        Assert.Equal(42L, messages[4].AttachmentSize);
        Assert.Equal("[视频]", messages[0].Text);
        Assert.Equal("clip.MP4", messages[0].VideoName);
        Assert.Null(messages[0].ImageName);
        Assert.Equal("clip.mp4", messages[1].Text);
        Assert.All(messages.Skip(1), item => Assert.Null(item.VideoName));
    }

    /// <summary>客户端对截图做过文字识别时，把那段文字带进正文，比一句"[图片]"有用。</summary>
    [Fact]
    public void IncludesClientSideImageText()
    {
        var media = BytesField(1042, Join(
            BytesField(1, Encoding.ASCII.GetBytes("306b0201")),
            BytesField(2, Encoding.UTF8.GetBytes("图片示例 蓝色和绿色测试文字"))));
        var record = Join(
            VarintField(1, 1),
            VarintField(2, 1_700_000_001),
            BytesField(11, Encoding.UTF8.GetBytes("张三")),
            BytesField(17, media),
            BytesField(103, Encoding.UTF8.GetBytes("企业微信截图_1.png")));
        var payload = Archive(Collection(record));

        var messages = WeWorkMessageReader.Read(payload);

        Assert.Single(messages);
        Assert.Equal("[图片] 客户端识别的图片内文字：图片示例 蓝色和绿色测试文字", messages[0].Text);
    }

    /// <summary>长正文的长度字段会占两个字节，长度对齐必须按 varint 解析而不是单字节。</summary>
    [Fact]
    public void HandlesMultiByteLengthPrefix()
    {
        var text = new string('聊', 200);
        var payload = Archive(Collection(Record("张三", 1_700_000_001, Content(text, wide: true))));

        var messages = WeWorkMessageReader.Read(payload);

        Assert.Single(messages);
        Assert.Equal(text, messages[0].Text);
    }

    /// <summary>归档头的计数字段个数可能随客户端版本变化，只要有一个字段与剩余长度相等就要能对齐。</summary>
    [Fact]
    public void FindsBodyWhenHeaderHasExtraCounters()
    {
        var blob = Collection(Record("张三", 1_700_000_001, Content("正文", wide: false)));
        var payload = Join(Encoding.ASCII.GetBytes($"22 serialization::archive 19 0 0 1 0 0 0 {blob.Length} "), blob);

        var messages = WeWorkMessageReader.Read(payload);

        Assert.Single(messages);
        Assert.Equal("正文", messages[0].Text);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\n\0\0")]
    [InlineData("\0\0\0\0\0\0\0\0\0\0\0\0")]
    public void ReadsOnlyDeclaredBodyBeforeArchiveTerminator(string suffix)
    {
        var records = Enumerable.Range(1, 21)
            .Select(i => Record("测试", 1_700_000_000 + i, Content($"第{i}条", false))).ToArray();
        var payload = Join(Archive(Collection(records)), Encoding.ASCII.GetBytes(suffix));

        var messages = WeWorkMessageReader.Read(payload);

        Assert.Equal(Enumerable.Range(1, 21).Select(i => $"第{i}条"), messages.Select(m => m.Text));
    }

    [Fact]
    public void RejectsTruncationAndUnexpectedDataAfterDeclaredBody()
    {
        var payload = Archive(Collection(Record("测试", 1_700_000_001, Content("消息", false))));
        Assert.Empty(WeWorkMessageReader.Read(payload[..^1]));
        Assert.Empty(WeWorkMessageReader.Read(Join(payload, [10, 1, 65])));
    }

    /// <summary>
    /// 引用回复消息会把被引用的那条渲染成 <c>"某人：\n内容"\n------</c> 放进正文区，
    /// 它和真正的回复正文层数相同。必须取回复正文，不能取引用块。
    /// </summary>
    [Fact]
    public void PrefersReplyBodyOverQuotedBlock()
    {
        // 真实结构：正文区里引用块和回复正文各自是一个独立容器，容器内再套"标记 + 长度 + UTF-8"，
        // 两者层数相同，只是引用在前、回复在后。
        var quote = BytesField(1, Content("\"张三：\n上一句被引用的话\"\n------", wide: false));
        var reply = BytesField(2, Content("这是本次回复的正文", wide: false));
        var payload = Archive(Collection(Record("李四", 1_700_000_004, BytesField(1, Join(quote, reply)))));

        var messages = WeWorkMessageReader.Read(payload);

        Assert.Single(messages);
        Assert.Equal("这是本次回复的正文", messages[0].Text);
    }

    /// <summary>图片记录要带回原图文件名，调用方据此去缓存里取像素。</summary>
    [Fact]
    public void ReturnsImageFileNameForImageRecord()
    {
        var payload = Archive(Collection(
            Record("张三", 1_700_000_001, null, BytesField(103, Encoding.UTF8.GetBytes("企业微信截图_1700000000001.png")))));

        var messages = WeWorkMessageReader.Read(payload);

        Assert.Single(messages);
        Assert.Equal("企业微信截图_1700000000001.png", messages[0].ImageName);
        Assert.Equal("[图片]", messages[0].Text);
    }

    /// <summary>文本消息没有图片名，不能把正文误当成文件名。</summary>
    [Fact]
    public void LeavesImageNameEmptyForTextRecord()
    {
        var payload = Archive(Collection(Record("张三", 1_700_000_001, Content("普通文字", wide: false))));

        var messages = WeWorkMessageReader.Read(payload);

        Assert.Single(messages);
        Assert.Null(messages[0].ImageName);
    }

    /// <summary>结构完全对不上时返回空集合，绝不能抛异常打断采集。</summary>
    [Fact]
    public void ReturnsEmptyForUnrelatedPayload()
    {
        Assert.Empty(WeWorkMessageReader.Read([]));
        Assert.Empty(WeWorkMessageReader.Read(Encoding.UTF8.GetBytes("这不是私有格式的内容")));
        Assert.Empty(WeWorkMessageReader.Read([0xFF, 0xFF, 0xFF, 0xFF, 0xFF]));
    }
    /// <summary>模拟三十条跨页勾选消息，检查原序、重复正文、发送人与时间。</summary>
    [Fact]
    public void ReadsThirtyOrderedMessages()
    {
        var records = Enumerable.Range(0, 30).Select(i => Record($"User{i % 3}", 1700000000 + i, Content($"Message{i % 7}", i % 2 == 0))).ToArray();
        var parsed = WeWorkMessageReader.Read(Archive(Collection(records)));
        Assert.Equal(30, parsed.Count);
        for (int i = 0; i < parsed.Count; i++)
        {
            Assert.Equal($"User{i % 3}", parsed[i].Sender);
            Assert.Equal(1700000000L + i, parsed[i].Time?.ToUnixTimeSeconds());
            Assert.Equal($"Message{i % 7}", parsed[i].Text);
        }
    }
}
