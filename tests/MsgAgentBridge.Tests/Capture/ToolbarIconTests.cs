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

    /// <summary>模拟单行拼音候选栏误中三枚图标的情况，只有下方三组标签也对齐才允许显示。</summary>
    /// <param name="paper">工具栏背景色。</param>
    /// <param name="ink">图标和标签前景色。</param>
    /// <param name="step">相邻中心间距，96 对应 caozuo 候选栏误中的间距，108 对应微信参考尺寸。</param>
    [Theory]
    [InlineData(0xffffff, 0, 96)]
    [InlineData(0, 0xffffff, 96)]
    [InlineData(0xffffff, 0, 108)]
    [InlineData(0, 0xffffff, 108)]
    public void RequiresAlignedLabelsAndClearIconGaps(int paper, int ink, int step)
    {
        const int width = 600, height = 130, middle = 300, line = 76;
        double ratio = step / 108d;
        var pixels = Enumerable.Repeat(paper, width * height).ToArray();
        // 用参考点模拟接近三枚图标的候选文字，不依赖输入法、系统字体或真实聊天截图。
        void Mark(int center, params (int X, int Y)[] points)
        {
            foreach (var (x, y) in points)
                pixels[(line + (int)Math.Round(y * ratio)) * width + center + (int)Math.Round(x * ratio)] = ink;
        }
        Mark(middle - step, (1,-18), (1,-14), (-5,-12), (-9,-7), (-10,-1), (-3,-5), (1,-3), (5,-16), (10,-11), (6,-5));
        Mark(middle, (-8,-14), (-8,-7), (0,-8), (0,-12), (2,-14), (6,-15), (8,-14), (6,-12));
        Mark(middle + step, (-9,-12), (-9,-2), (-4,-15), (3,-11), (3,-1), (-1,2), (-5,-18), (1,-20), (8,-17), (8,-6));
        Array.Fill(pixels, ink, line * width + middle - 9, 18);
        Assert.Null(ToolbarIcons.MatchAcrossScreens(pixels, width, height, 1.5, false));

        // 输入法面板的底边横跨整排，单条横线不能算作三组标签。
        var panel = pixels.ToArray();
        Array.Fill(panel, ink, (line + 23) * width, width * 2);
        Assert.Null(ToolbarIcons.MatchAcrossScreens(panel, width, height, 1.5, false));
        foreach (int center in new[] { middle - step, middle, middle + step })
        {
            for (int y = line + 22; y < line + 36; y++)
                for (int x = center - 15; x < center + 16; x += 5)
                    Array.Fill(pixels, ink, y * width + x, 2);
            if (center != middle + step)
                Assert.Null(ToolbarIcons.MatchAcrossScreens(pixels, width, height, 1.5, false));
        }
        var bar = ToolbarIcons.MatchAcrossScreens(pixels, width, height, 1.5, false);
        Assert.NotNull(bar);
        Assert.Equal(paper == 0, bar.DarkBackground);
        Assert.Null(ToolbarIcons.MatchAcrossScreens(pixels.AsSpan(0, width * (line + 14)), width, line + 14, 1.5, false));
        foreach (int center in new[] { middle - step / 2, middle + step / 2 })
        {
            var composer = pixels.ToArray();
            for (int y = line - 16; y < line; y++) Array.Fill(composer, ink, y * width + center, 3);
            Assert.Null(ToolbarIcons.MatchAcrossScreens(composer, width, height, 1.5, false));
        }
    }
}
