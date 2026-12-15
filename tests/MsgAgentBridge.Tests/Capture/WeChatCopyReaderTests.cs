using MsgAgentBridge.Capture.Services;
using Xunit;

namespace MsgAgentBridge.Tests.Capture;

/// <summary>
/// 用合成数据验证微信「复制」按钮写出的纯文本能被还原成消息列表，
/// 不依赖真实客户端、不包含任何真实聊天内容。
/// </summary>
public sealed class WeChatCopyReaderTests
{
    /// <summary>微信的固定排版：发送者一行、日期一行、正文一行，消息之间空一行。</summary>
    [Fact]
    public void ReadsSenderTimeAndBody()
    {
        const string text = """
            甲
            2026年12月14日 17:58
            第一条正文

            乙
            2026年12月14日 18:00
            第二条正文
            """;

        var messages = WeChatCopyReader.Read(text);

        Assert.Equal(2, messages.Count);
        Assert.Equal("甲", messages[0].Sender);
        Assert.Equal("第一条正文", messages[0].Text);
        Assert.Equal(new DateTime(2026, 12, 14, 17, 58, 0), messages[0].Time!.Value.DateTime);
        Assert.Equal("乙", messages[1].Sender);
        Assert.Equal("第二条正文", messages[1].Text);
    }

    /// <summary>正文里本来就有空行时不能当成两条消息：只有"日期行"才算消息头。</summary>
    [Fact]
    public void KeepsBlankLinesInsideBody()
    {
        const string text = """
            甲
            2026年12月14日 17:58
            第一段

            第二段

            乙
            2026年12月14日 18:00
            收尾
            """;

        var messages = WeChatCopyReader.Read(text);

        Assert.Equal(2, messages.Count);
        Assert.Equal("第一段\n\n第二段", messages[0].Text);
        Assert.Equal("收尾", messages[1].Text);
    }

    /// <summary>图片消息在剪贴板里带一串加密缓存文件名，取不到像素，只保留占位符。</summary>
    [Theory]
    [InlineData("[图片] 微信图片_20260101000000_12345.dat")]
    [InlineData("[图片]")]
    public void StripsEncryptedImageName(string body)
    {
        var messages = WeChatCopyReader.Read($"甲\n2026年12月14日 17:58\n{body}");

        Assert.Equal("[图片]", Assert.Single(messages).Text);
    }

    /// <summary>连续图片共享消息头时保留全部图片位置，允许缓存文件名有空格，文字中的占位符仍是正文。</summary>
    [Fact]
    public void PreservesConsecutiveImagesUnderOneHeader()
    {
        const string rows = "[图片] 微信图片 01.dat\n\n[图片] 微信图片_02.dat";
        var messages = WeChatCopyReader.Read($"甲\n2026年12月14日 17:58\n{rows}\n\n乙\n2026年12月14日 18:00\n[图片]");
        Assert.Equal(new[] { "甲", "甲", "乙" }, messages.Select(m => m.Sender));
        Assert.All(messages, m => Assert.Equal("[图片]", m.Text));
        Assert.Equal(2, WeChatCopyReader.Read(rows).Count);
        Assert.Equal("示例\n[图片]", Assert.Single(WeChatCopyReader.Read("示例\n[图片]")).Text);
    }

    /// <summary>非图片的占位符（视频、语音、文件）保留原样，它们本身带信息。</summary>
    [Fact]
    public void KeepsOtherPlaceholders()
    {
        var messages = WeChatCopyReader.Read("甲\n2026年12月14日 17:58\n[文件] 报价单.pdf");

        Assert.Equal("[文件] 报价单.pdf", Assert.Single(messages).Text);
    }

    /// <summary>格式变了（没有日期行）时整段当一条，不整批丢弃。</summary>
    [Fact]
    public void FallsBackToSingleMessage()
    {
        var messages = WeChatCopyReader.Read("系统提示：以上是打招呼的内容");

        var message = Assert.Single(messages);
        Assert.Equal(string.Empty, message.Sender);
        Assert.Null(message.Time);
        Assert.Equal("系统提示：以上是打招呼的内容", message.Text);
    }

    /// <summary>第一条消息头之前的内容（系统提示）单独留一条，不静默丢掉。</summary>
    [Fact]
    public void KeepsTextBeforeFirstHeader()
    {
        const string text = """
            以下为新消息
            甲
            2026年12月14日 17:58
            正文
            """;

        var messages = WeChatCopyReader.Read(text);

        Assert.Equal(2, messages.Count);
        Assert.Equal("以下为新消息", messages[0].Text);
        Assert.Equal("正文", messages[1].Text);
    }

    /// <summary>客户端写的是 CRLF，解析前统一成换行符。</summary>
    [Fact]
    public void HandlesCarriageReturns()
    {
        var messages = WeChatCopyReader.Read("甲\r\n2026年12月14日 17:58\r\n正文\r\n");

        var message = Assert.Single(messages);
        Assert.Equal("正文", message.Text);
    }

    /// <summary>空内容不产出消息，交给调用方继续走其它路径。</summary>
    [Theory]
    [InlineData("")]
    [InlineData("   \n\n  ")]
    public void ReturnsNothingForBlankText(string text) => Assert.Empty(WeChatCopyReader.Read(text));
}
