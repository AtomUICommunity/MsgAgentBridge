#if WINDOWS
using System.Buffers.Binary;
using System.Text;
using MsgAgentBridge.Capture.Models;
using MsgAgentBridge.Capture.Services;
using SkiaSharp;
using Xunit;

namespace MsgAgentBridge.Tests.Capture;

/// <summary>完全使用模拟复制结果和合成位图，验证微信选区图文归属与缺图提示。</summary>
public sealed class WeChatAttachmentsTests
{
    /// <summary>生成微信多条复制格式，发送人和时间都采用固定的合成数据。</summary>
    private static string Payload(params string[] bodies) =>
        string.Join("\n\n", bodies.Select((line, i) => $"User{i}\n2026年01月01日 12:00\n{line}"));

    /// <summary>十三条混合消息中，复制提供两张原图，屏幕外的表情只留标记。</summary>
    [Fact]
    public void KeepsBothPhotosWhenTrailingStickerIsOffscreen()
    {
        var text = Payload("a", "b", "c", "d", "[图片]", "[图片]", "e", "f", "g", "h", "i", "j", "[动画表情]");
        var rows = "MTTT".Select((t, i) => new SelectedBubble([(byte)(3 + i)], t == 'T')).ToArray();
        var batch = WeChatAttachments.Build(text, [[1], [2], null], rows)!;
        Assert.Equal(13, batch.SelectedCount);
        Assert.Equal(new byte[] { 1, 2 }, batch.Images.Select(image => image[0]));
        Assert.Equal(1, batch.MissingStickers);
        Assert.Equal(0, batch.PreviewImages);
        Assert.Contains("User12：[动画表情未附]", batch.Text);
    }

    /// <summary>单图使用同一次复制中的像素，不能用气泡缩略图覆盖原图。</summary>
    [Fact]
    public void ClipboardImageWinsOverThumbnail()
    {
        byte[] picture = [1, 2];
        var batch = WeChatAttachments.Build(Payload("A", "[图片] 微信图片_sample.dat", "B"), [picture],
            [new([3], true), new([4], false), new([5], true)])!;
        Assert.Equal(3, batch.SelectedCount);
        Assert.Same(picture, Assert.Single(batch.Images));
        Assert.Equal(0, batch.PreviewImages);
        Assert.Equal(0, batch.MissingImages);
        Assert.Contains("User1：[图片 1]", batch.Text);
        Assert.DoesNotContain(".dat", batch.Text);
        Assert.Single(WeChatAttachments.Build("", [picture], [])!.Images);
    }

    /// <summary>七条复制中只有一张图片时，支持文字已滚出屏幕而该图片仍可见的情况。</summary>
    [Fact]
    public void MatchesOneVisiblePictureWithOffscreenText()
    {
        var batch = WeChatAttachments.Build(Payload("1", "2", "3", "4", "5", "6", "[图片]"), [],
            [new([1], true), new([2], false)])!;
        Assert.Equal(7, batch.SelectedCount);
        Assert.Equal(1, batch.PreviewImages);
        Assert.Equal(2, Assert.Single(batch.Images)[0]);
        Assert.Contains("User6：[图片 1，微信预览图]", batch.Text);
    }

    /// <summary>前后文字离开视口时，只要所有图片均已勾选并按顺序出现，仍能补足多个预览图。</summary>
    [Fact]
    public void KeepsBothVisiblePicturesWithOffscreenText()
    {
        var text = Payload("top", "[图片]", "middle", "[图片]", "bottom");
        var batch = WeChatAttachments.Build(text, [null, [9]], [new([1], false), new([3], true), new([2], false)])!;
        Assert.Equal(new byte[] { 1, 9 }, batch.Images.Select(image => image[0]));
        Assert.Equal(0, batch.MissingImages);
        Assert.Equal(1, batch.PreviewImages);
        var missing = WeChatAttachments.Build(text, [], [new([1], false)])!;
        Assert.Empty(missing.Images);
        Assert.Equal(2, missing.MissingImages);
    }

    /// <summary>多张图片只有部分可见时，不能把同一图重复附带，也不能猜测丢失的顺序。</summary>
    [Fact]
    public void KeepsOnlyUnambiguousPictures()
    {
        var text = Payload("[图片]", "x", "[图片]");
        var partial = WeChatAttachments.Build(text, [[4]], [new([2], false)])!;
        Assert.Empty(partial.Images);
        Assert.Equal(2, partial.MissingImages);
        var complete = WeChatAttachments.Build(text, [], [new([1], false), new([2], true), new([3], false)])!;
        Assert.Equal(new byte[] { 1, 3 }, complete.Images.Select(p => p[0]));
        Assert.Equal(0, complete.MissingImages);
        Assert.Empty(WeChatAttachments.Build(Payload("x", "[图片]"), [], [new([2], false), new([1], true)])!.Images);
        Assert.Empty(WeChatAttachments.Build(Payload("文字[图片]"), [[4]], [])!.Images);
        Assert.Empty(WeChatAttachments.Build(Payload("[图片]"), [], [])!.Images);
    }

    /// <summary>屏幕外的图文按复制顺序绑定；首图解码失败时第二张图仍属于最后一条消息。</summary>
    [Fact]
    public void KeepsImageSlotsAcrossOffscreenMessages()
    {
        var text = Payload("[图片]", "x", "[图片]");
        var complete = WeChatAttachments.Build(text, [[1], [2]], [])!;
        Assert.Equal(new byte[] { 1, 2 }, complete.Images.Select(p => p[0]));
        Assert.Equal(0, complete.PreviewImages);
        Assert.Contains("User0：[图片 1]", complete.Text);
        Assert.Contains("User2：[图片 2]", complete.Text);
        var partial = WeChatAttachments.Build(text, [null, [2]], [])!;
        Assert.Equal(1, partial.MissingImages);
        Assert.Contains("User0：[图片未附]", partial.Text);
        Assert.Contains("User2：[图片 1]", partial.Text);
        var mixed = WeChatAttachments.Build(text, [null, [2]], [new([3], false), new([4], true), new([5], false)])!;
        Assert.Equal(1, mixed.PreviewImages);
        Assert.Equal(new byte[] { 3, 2 }, mixed.Images.Select(p => p[0]));
    }

    /// <summary>图文片段仅接收内嵌图片，忽略片段外标签，拒绝链接、路径和损坏内容。</summary>
    [Fact]
    public void PreservesEmbeddedImagesWithoutFollowingLinks()
    {
        using var bitmap = new SKBitmap(3, 2);
        bitmap.Erase(SKColors.Red);
        using var red = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        bitmap.Erase(SKColors.Blue);
        using var blue = bitmap.Encode(SKEncodedImageFormat.Jpeg, 100);
        var html = Encoding.UTF8.GetBytes($"""
            <img src="file:///ignored"><!--StartFragment-->
            <img src="data:image/png;base64,{Convert.ToBase64String(red.ToArray())}">
            <img src="https://example.invalid/sample.png">
            <img src="file:///C:/test.png">
            <img src="data:image/png;base64,????">
            <IMG SRC='data:image/jpeg;base64,{Convert.ToBase64String(blue.ToArray())}'>
            <!--EndFragment-->
            """);
        var images = WeChatHtmlImages.Read(html, 5);
        Assert.Equal(5, images.Count);
        using var first = SKBitmap.Decode(images[0]!);
        using var last = SKBitmap.Decode(images[4]!);
        Assert.Equal(SKColors.Red, first.GetPixel(0, 0));
        Assert.True(last.GetPixel(0, 0).Blue > 240);
        Assert.All(images.Skip(1).Take(3), item => Assert.Null(item));
        Assert.Empty(WeChatHtmlImages.Read(html, 2));
    }

    /// <summary>一像素红色 DIB 可以转成 PNG，截断数据和异常尺寸必须拒绝。</summary>
    [Fact]
    public void DecodesBoundedBitmapAndPng()
    {
        var data = new byte[44];
        data[0] = 40;
        data[4] = data[8] = data[12] = 1;
        data[14] = 24;
        data[42] = 255;
        var png = ClipboardImage.Decode(data, true);
        Assert.NotNull(png);
        using var decoded = SKBitmap.Decode(ClipboardImage.Decode(png, false)!);
        Assert.Equal(SKColors.Red, decoded.GetPixel(0, 0));
        Assert.Null(ClipboardImage.Decode(data[..41], true));
        Assert.Null(ClipboardImage.Decode(data, false));
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), int.MaxValue);
        Assert.Null(ClipboardImage.Decode(data, true));
    }
}
#endif
