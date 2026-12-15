#if WINDOWS
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using MsgAgentBridge.Capture.Models;
using MsgAgentBridge.Capture.Services;
using SkiaSharp;
using Xunit;

namespace MsgAgentBridge.Tests.Capture;

/// <summary>仅在独立临时目录构造微信导出文件及内存中的两种剪贴板格式，不接触系统剪贴板。</summary>
public sealed class WeChatFileImagesTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("MsgAgentBridge-");

    /// <summary>只清理当前用例独占的临时模拟导出目录。</summary>
    public void Dispose() => temp.Delete(recursive: true);

    /// <summary>按模拟消息的序号生成不同时间头，便于验证图文顺序。</summary>
    /// <param name="index">模拟消息序号。</param>
    /// <param name="body">固定的测试文字或占位符。</param>
    /// <returns>单条微信多选文本。</returns>
    private static string Row(int index, string body) => $"用户{index}\r\n2026年1月1日 12:{index:00}\r\n{body}";

    /// <summary>生成宽字符 DROPFILES，采用双空字符结束。</summary>
    /// <param name="names">本次导出的文件列表。</param>
    /// <returns>仅在内存中供解析器核对的测试数据。</returns>
    private static byte[] Drop(params string[] names)
    {
        var paths = Encoding.Unicode.GetBytes(string.Join('\0', names) + "\0\0");
        var result = new byte[20 + paths.Length];
        BinaryPrimitives.WriteInt32LittleEndian(result, 20);
        result[16] = 1;
        paths.CopyTo(result, 20);
        return result;
    }

    /// <summary>导出文件名使用随机值。不同颜色便于发现把最后一张重复附到前面消息的错误。</summary>
    /// <param name="directory">此用例独占的临时目录。</param>
    /// <param name="color">模拟像素的颜色。</param>
    /// <returns>合成图片路径。</returns>
    private static string Picture(string directory, SKColor color)
    {
        var path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".png");
        using var bitmap = new SKBitmap(4, 4);
        bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    /// <summary>连续八个只有标记的表情不会阻止读取后面的普通图片。</summary>
    [Fact]
    public void EmptyStickerSlotsDoNotConsumePhotoBudget()
    {
        var folder = Directory.CreateDirectory(Path.Combine(temp.FullName, "xwechat_files", "sample", "temp", "copy",
            "2026-01", Guid.NewGuid().ToString("N"))).FullName;
        string photo = Picture(folder, SKColors.Red);
        var rows = Enumerable.Range(1, 9).Select(i => Row(i, i == 9 ? "[图片]" : "[动画表情]")).ToArray();
        var text = string.Join("\r\n\r\n", rows);
        var payload = JsonSerializer.SerializeToUtf8Bytes(rows.Select((row, i) => new { text = row, file = i == 8 ? photo : null }));
        var images = WeChatFileImages.Read(payload, Drop(photo), WeChatCopyReader.Read(text));
        var batch = WeChatAttachments.Build(text, images, [])!;
        Assert.Equal(8, batch.MissingStickers);
        Assert.Single(batch.Images);
        Assert.Contains("用户9：[图片 1]", batch.Text);
    }

    /// <summary>图片、动画表情、视频和文字混排，文件顺序与正文顺序相反也必须保留两张图片。</summary>
    [Fact]
    public void UsesMessageOrderAndRequiresBothFormats()
    {
        var folder = Directory.CreateDirectory(Path.Combine(temp.FullName, "xwechat_files", "test", "temp", "copy",
            "2026-01", Guid.NewGuid().ToString("N"))).FullName;
        string first = Picture(folder, SKColors.Red), last = Picture(folder, SKColors.Blue);
        string video = Path.ChangeExtension(last, ".mp4");
        string[] rows = [Row(1, "[图片] a.dat"), Row(2, "[动画表情]"), Row(3, "测试"), Row(4, "[视频] b.mp4"), Row(5, "[图片] c.dat")];
        var text = string.Join("\r\n\r\n", rows);
        var payload = JsonSerializer.SerializeToUtf8Bytes(new object[] {
            new { text = rows[0], file = first }, new { text = rows[1] }, new { text = rows[2] },
            new { text = rows[3], file = video }, new { text = rows[4], file = last } });
        var drop = Drop(last, video, first);
        var messages = WeChatCopyReader.Read(text);
        var images = WeChatFileImages.Read(payload, drop, messages);
        Assert.Equal(3, images.Count);
        Assert.Null(images[1]);
        using var red = SKBitmap.Decode(images[0]!);
        using var blue = SKBitmap.Decode(images[2]!);
        Assert.Equal(SKColors.Red, red.GetPixel(0, 0));
        Assert.Equal(SKColors.Blue, blue.GetPixel(0, 0));
        var noScreen = WeChatAttachments.Build(text, images, [])!;
        Assert.Equal(2, noScreen.Images.Count);
        Assert.Equal(1, noScreen.MissingImages);
        Assert.Contains("[动画表情未附]", noScreen.Text);
        Assert.Contains("[视频，未附带]", noScreen.Text);
        Assert.DoesNotContain(".mp4", noScreen.Text);
        Assert.DoesNotContain(first, noScreen.Text);
        var missing = WeChatFileImages.Read(payload, Drop(last), messages);
        Assert.Null(missing[0]);
        Assert.NotNull(missing[2]);
        Assert.Empty(WeChatFileImages.Read(payload, drop[..^2], messages));
        Assert.Empty(WeChatFileImages.Read(payload, drop, messages.Reverse().ToArray()));
        Assert.Empty(WeChatFileImages.Read(payload[..^1], drop, messages));
        var outside = Picture(temp.FullName, SKColors.Green);
        var wrong = JsonSerializer.SerializeToUtf8Bytes(new[] { new { text = rows[0], file = outside } });
        Assert.Null(Assert.Single(WeChatFileImages.Read(wrong, Drop(outside), [messages[0]])));
    }

    /// <summary>模拟一张普通图片、两张表情、视频和文字。缺少明确位置时不把视频封面或最后一张图填入表情。</summary>
    [Fact]
    public void IncludesVisibleStickersAndExcludesVideo()
    {
        var rows = Enumerable.Range(1, 20).Select(i => Row(i, i switch
        {
            1 => "[图片] a.dat", 10 or 16 => "[动画表情]", 20 => "[视频] b.mp4", _ => "模拟文字"
        })).ToArray();
        string text = string.Join("\n\n", rows);
        var visible = Enumerable.Range(1, 20).Select(i =>
            new SelectedBubble([(byte)i], i is not (1 or 10 or 16 or 20))).ToArray();
        var batch = WeChatAttachments.Build(text, [[88], null, null], visible)!;
        Assert.Equal(new byte[] { 88, 10, 16 }, batch.Images.Select(image => image[0]));
        Assert.Equal(2, batch.PreviewImages);
        Assert.Equal(0, batch.MissingImages);
        Assert.Contains("[图片 3，动画表情静态预览]", batch.Text);
        var ambiguous = WeChatAttachments.Build(text, [[88], null, null], [visible[^1]])!;
        Assert.Single(ambiguous.Images);
        Assert.Equal(2, ambiguous.MissingImages);
        Assert.Equal(2, ambiguous.MissingStickers);
        Assert.Equal(1, ambiguous.OmittedVideos);
    }
}
#endif
