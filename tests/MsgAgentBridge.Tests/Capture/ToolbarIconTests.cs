using MsgAgentBridge.Capture.Models;
using MsgAgentBridge.Capture.Services;
using Xunit;

namespace MsgAgentBridge.Tests.Capture;

/// <summary>使用合成像素验证多选工具栏和普通聊天输入区。</summary>
public sealed class ToolbarIconTests
{
    /// <summary>普通背景和单个横线图标都不足以证明正在多选。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RejectsOrdinaryComposer(bool work)
    {
        var pixels = Enumerable.Repeat(0xffffff, 800 * 140).ToArray();
        Assert.Null(ToolbarIcons.Match(pixels, 800, 140, 1.5, work));
        Array.Fill(pixels, 0, 800 * 82 + 400, work ? 30 : 18);
        Assert.Null(ToolbarIcons.Match(pixels, 800, 140, 1.5, work));
    }

    /// <summary>相同的三组轮廓，夹着输入工具或候选字笔画时不能当作转发栏。</summary>
    [Theory]
    [InlineData(0xffffff, 0)]
    [InlineData(0, 0xffffff)]
    public void RejectsInkBetweenOtherwiseMatchingIcons(int paper, int ink)
    {
        const int width = 600, height = 130, middle = 300, line = 76, step = 108;
        var pixels = Enumerable.Repeat(paper, width * height).ToArray();
        void Mark(int center, params (int X, int Y)[] points)
        {
            foreach (var (x, y) in points) pixels[(line + y) * width + center + x] = ink;
        }
        Mark(middle - step, (1,-18), (1,-14), (-5,-12), (-9,-7), (-10,-1), (-3,-5), (1,-3), (5,-16), (10,-11), (6,-5));
        Mark(middle, (-8,-14), (-8,-7), (0,-8), (0,-12), (2,-14), (6,-15), (8,-14), (6,-12));
        Mark(middle + step, (-9,-12), (-9,-2), (-4,-15), (3,-11), (3,-1), (-1,2), (-5,-18), (1,-20), (8,-17), (8,-6));
        Array.Fill(pixels, ink, line * width + middle - 9, 18);
        var bar = ToolbarIcons.MatchAcrossScreens(pixels, width, height, 1.5, false);
        Assert.NotNull(bar);
        Assert.Equal(paper == 0, bar.DarkBackground);
        foreach (int center in new[] { middle - step / 2, middle + step / 2 })
        {
            var composer = pixels.ToArray();
            for (int y = line - 16; y < line; y++) Array.Fill(composer, ink, y * width + center, 3);
            Assert.Null(ToolbarIcons.MatchAcrossScreens(composer, width, height, 1.5, false));
        }
    }
}
