using MsgAgentBridge.Capture.Services;
using Xunit;

namespace MsgAgentBridge.Tests.Capture;

/// <summary>验证"按文件名取缓存原图"不会越出缓存目录。</summary>
public sealed class ImageCacheLocatorTests
{
    /// <summary>剪贴板给出的就是纯文件名，这类名字必须被接受。</summary>
    [Theory]
    [InlineData("企业微信截图_1700000000001.png")]
    [InlineData("00000000-1111-2222-3333-444444444444.jpg")]
    [InlineData("0123456789abcdef0123456789abcdef.png")]
    [InlineData("1700000000002.png")]
    public void AcceptsPlainFileNames(string name) => Assert.True(ImageCacheLocator.IsSafeName(name));

    /// <summary>带路径、相对路径或盘符的名字一律拒绝，避免借文件名读到缓存之外。</summary>
    [Theory]
    [InlineData("..\\..\\secret.png")]
    [InlineData("../../secret.png")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("sub\\a.png")]
    [InlineData("sub/a.png")]
    [InlineData("")]
    [InlineData("   ")]
    public void RejectsNamesThatEscapeTheCache(string name) => Assert.False(ImageCacheLocator.IsSafeName(name));

    /// <summary>不安全的文件名连查都不查，直接返回空。</summary>
    [Fact]
    public void DoesNotReadOutsideTheCache() => Assert.Null(ImageCacheLocator.Find("..\\..\\Windows\\win.ini"));
}
