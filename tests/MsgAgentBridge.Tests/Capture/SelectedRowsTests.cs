using System.Drawing;
using MsgAgentBridge.Capture.Models;
using MsgAgentBridge.Capture.Services;
using SkiaSharp;
using Xunit;

namespace MsgAgentBridge.Tests.Capture;

/// <summary>用内存中的模拟窗口验证可见勾选行，不访问桌面或剪贴板。</summary>
public sealed class SelectedRowsTests
{
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 0)]
    [InlineData(true, -1920)]
    [InlineData(false, -1920)]
    public void OnlyCompleteCheckedRowsAreImported(bool work, int origin)
    {
        var (window, bar, read) = Scene(work, origin);
        var rows = SelectedRows.Extract(window, bar, read);
        Assert.Collection(rows,
            text => { Assert.Equal(60, text.Y); Assert.True(text.IsText); },
            photo => { Assert.Equal(200, photo.Y); Assert.False(photo.IsText); });
        using var image = SKBitmap.Decode(rows[1].Png);
        Assert.Equal(120, image.Width);
        Assert.Equal(32, image.Height);
        Assert.All(image.Pixels, pixel => Assert.Equal(new SKColor(0x22, 0x44, 0xcc), pixel));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DiscardRowsIfSelectionChangesDuringCapture(bool work)
    {
        var (window, bar, read) = Scene(work, 0);
        int checks = 0;
        var rows = SelectedRows.Extract(window, bar, area =>
            area.Width == 32 && ++checks == 2 ? new int[area.Width * area.Height] : read(area));
        Assert.Equal(2, checks);
        Assert.Empty(rows);
    }

    private static (ChatWindow Window, Toolbar Bar, Func<Rectangle, int[]> Read) Scene(bool work, int origin)
    {
        const int width = 900, height = 410, x = 180;
        var window = new ChatWindow(1, origin, 50, width, height, 1, work);
        var bar = new Toolbar(origin + (work ? 246 : 293), 50 + 337, 1) { Pitch = work ? 68 : 72 };
        var pixels = Enumerable.Repeat(work ? 0xeef0f3 : 0xe6e6e6, width * height).ToArray();
        void Block(int left, int top, int w, int h, int color)
        {
            for (int y = top; y < top + h; y++) Array.Fill(pixels, color, y * width + left, w);
        }
        void Check(int cy)
        {
            Block(x - 8, cy - 8, 16, 16, work ? 0x267ef0 : 0x00c375);
            for (int i = -4; i <= 4; i++)
                Block(x + i, cy + 2 - Math.Abs(i + 1), 1, 2, 0xffffff);
        }
        int left = x + (work ? 56 : 77);
        Check(60);
        Block(left, 48, 140, 32, work ? 0xe4e7eb : 0xeeeef0);
        Block(650, 48, 60, 32, 0xff0000); // 右侧独立通知
        Block(left, 118, 140, 32, 0xff0000); // 未勾选
        Check(200);
        Block(left, 188, 120, 32, 0x2244cc);
        Check(280);
        Block(left, 268, 120, 55, 0xff0000); // 被工具栏截断

        int[] Read(Rectangle area)
        {
            Assert.True(new Rectangle(0, 0, width, 300).Contains(area));
            var data = new int[area.Width * area.Height];
            for (int y = 0; y < area.Height; y++)
                Array.Copy(pixels, (area.Y + y) * width + area.X, data, area.Width * y, area.Width);
            return data;
        }
        return (window, bar, Read);
    }
}
