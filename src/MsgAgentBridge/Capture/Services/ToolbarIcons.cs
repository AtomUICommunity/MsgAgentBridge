using MsgAgentBridge.Capture.Models;

namespace MsgAgentBridge.Capture.Services;

/// <summary>自绘工具栏的局部几何检测。核对三个图标的轮廓、留白和下方标签布局，不做文字识别。</summary>
internal static class ToolbarIcons
{
    /// <summary>先按图标参考尺寸匹配，避免副屏窗口 DPI 把实际 102 像素的间距误判为 98。每档仍需通过三个图标校验。</summary>
    /// <param name="pixels">底部工具栏条带。</param>
    /// <param name="width">像素宽度。</param>
    /// <param name="height">像素高度。</param>
    /// <param name="scale">前台窗口的 DPI 比例。</param>
    /// <param name="work">企业微信为真。</param>
    /// <returns>根据实际图标间距测得的相对位置。</returns>
    internal static Toolbar? MatchAcrossScreens(ReadOnlySpan<int> pixels, int width, int height, double scale, bool work)
    {
        var match = Match(pixels, width, height, 1.5, work);
        if (match != null) return match;
        ReadOnlySpan<double> alternatives = [scale, 1, 1.25, 2, 1.75, 2.5, 3];
        foreach (var candidate in alternatives)
        {
            match = Match(pixels, width, height, candidate, work);
            if (match != null) return match;
        }
        return null;
    }

    // 以 150% 缩放下的合并转发下划线中点为原点。三组分别是逐条箭头、合并箭头和相邻的圆环或双页图标。
    private static readonly (int X, int Y)[][] WorkInk =
    [
        [(1,-26),(1,-20),(-6,-17),(-12,-14),(-15,-8),(-15,-2),(-6,-7),(1,-5),(7,-20),(14,-13),(8,-6),(3,-1)],
        [(-13,-22),(-14,-12),(-6,-11),(-4,-17),(1,-21),(6,-26),(12,-21),(14,-17),(6,-9),(1,-13)],
        [(-1,-28),(-14,-14),(-1,2),(14,-14),(-1,-20),(-7,-14),(-1,-6),(6,-14)]
    ];
    private static readonly (int X, int Y)[][] PersonalInk =
    [
        [(1,-18),(1,-14),(-5,-12),(-9,-7),(-10,-1),(-3,-5),(1,-3),(5,-16),(10,-11),(6,-5),(2,-1)],
        [(-8,-14),(-8,-7),(0,-8),(0,-12),(2,-14),(6,-15),(8,-14),(6,-12)],
        [(-9,-12),(-9,-2),(-4,-15),(3,-11),(3,-1),(-1,2),(-5,-18),(1,-20),(8,-17),(8,-6),(6,-2)]
    ];
    private static readonly (int X, int Y)[][] WorkBlank =
    [
        [(-8,-24),(-5,-11),(3,-12),(6,-15),(11,-3)],
        [(-10,-17),(-10,-5),(0,-6),(2,-17),(12,-6)],
        [(-1,-14),(-11,-14),(10,-14),(-1,-24),(-1,-2)]
    ];
    private static readonly (int X, int Y)[][] PersonalBlank =
    [
        [(-7,-17),(-4,-9),(3,-10),(5,-11),(8,-2)],
        [(-7,-10),(-7,-3),(4,-6),(5,-18),(10,-8)],
        [(-5,-10),(-3,-4),(-1,-10),(0,-17),(6,-8)]
    ];

    /// <summary>寻找合并转发图标的短横线，同时要求另外两个等距图标符合对应客户端的形状。</summary>
    /// <param name="pixels">仅限原生窗口底部工具栏候选区的 BGR 像素，方法不保留输入。</param>
    /// <param name="width">每行的像素数。</param>
    /// <param name="height">候选区域行数。</param>
    /// <param name="scale">每逻辑像素的实际像素数。</param>
    /// <param name="work">企业微信为真，微信为假。</param>
    /// <returns>相对候选区域的锚点。匹配不足时绝不显示按钮。</returns>
    internal static Toolbar? Match(ReadOnlySpan<int> pixels, int width, int height, double scale, bool work)
    {
        if (width < 200 || height < 20 || pixels.Length != (long)width * height || scale is < 0.5 or > 5) return null;
        var nominal = scale / 1.5;
        int minimum = (int)Math.Floor((work ? 23 : 13) * nominal);
        int maximum = (int)Math.Ceiling((work ? 38 : 25) * nominal);
        for (int y = (int)(20 * nominal); y < height - 2; y++)
        {
            var row = pixels.Slice(y * width, width);
            for (int x = 0; x < width;)
            {
                var color = Tone(row[x]);
                int start = x++;
                if (color == 0) continue;
                while (x < width && Tone(row[x]) == color) x++;
                if (x - start < minimum || x - start > maximum) continue;
                int middle = (start + x) / 2;
                int pitch = work ? 102 : 108;
                // 客户端可能有独立缩放，按实际步距逐像素验证三个轮廓，不能单凭横线判定。
                for (int delta = 0; delta <= Math.Ceiling(0.16 * pitch * nominal); delta++)
                {
                    for (int direction = -1; direction <= 1; direction += 2)
                    {
                        int step = (int)Math.Round(pitch * nominal) + delta * direction;
                        double ratio = (double)step / pitch;
                        if (middle < step + 20 * ratio || middle + step + 20 * ratio >= width ||
                            y < 32 * ratio || y + 6 * ratio >= height) continue;
                        if (!HasShape(pixels, width, middle, y, step, ratio, color, work)) continue;
                        // 单行拼音候选字也能同时命中三个轮廓。只有下方另有一排对齐的标签才接受。
                        if (!HasLabelRow(pixels, width, middle, y, step, color, work)) continue;
                        int edge = middle - step - (int)Math.Round(step * (work ? 0.75 : 0.5));
                        return new Toolbar(edge, y + (int)Math.Round((work ? 5 : 9) * ratio), VisualOnly: true)
                        { Pitch = step, DarkBackground = color > 0 };
                    }
                }
            }
        }
        return null;
    }

    /// <summary>在图标下方核实三个按钮各自都有多行像素构成的标签，排除单行候选词及面板边框。</summary>
    /// <param name="pixels">当前工具栏条带，不读取条带外的像素。</param>
    /// <param name="width">条带宽度，单位为物理像素。</param>
    /// <param name="x">合并转发图标下划线的中心横坐标。</param>
    /// <param name="y">下划线所在行。</param>
    /// <param name="step">实测按钮间距，用于适应客户端独立缩放及不同屏幕 DPI。</param>
    /// <param name="ink">图标前景色分类，标签沿用相同的明暗方向。</param>
    /// <param name="work">企业微信的标签更靠近图标。</param>
    /// <returns>三组标签有足够多的共同笔画行时为真，条带被截断且证据不足时为假。</returns>
    private static bool HasLabelRow(ReadOnlySpan<int> pixels, int width, int x, int y, int step, int ink, bool work)
    {
        int top = y + (int)Math.Round(step * (work ? 0.12 : 0.17));
        int bottom = Math.Min(pixels.Length / width, y + (int)Math.Round(step * (work ? 0.34 : 0.42)));
        int half = step / 5;
        if (x - step - half < 0 || x + step + half >= width) return false;

        int required = Math.Max(3, step / 20);
        for (int row = top; row < bottom; row++)
        {
            // 每个标签只看中间部分，保留两字短标签和不同字体的容差。连续实线不计入笔画行。
            int labels = 0;
            for (int center = x - step; center <= x + step; center += step)
            {
                int count = 0;
                foreach (int pixel in pixels.Slice(row * width + center - half, 2 * half + 1))
                    if (Tone(pixel) == ink) count++;
                if (count < 2 || count > half * 3 / 2) break;
                labels++;
            }
            if (labels == 3 && --required == 0) return true;
        }
        return false;
    }

    /// <summary>排除彩色背景，以亮度区分深色、浅色和不确定像素，深浅主题可反向匹配。</summary>
    /// <param name="pixel">当前像素的 BGR 字节组合。</param>
    /// <returns>深色为负，浅色为正，彩色或灰阶不明确时为零。</returns>
    private static int Tone(int pixel)
    {
        int green = (pixel >> 8) & 255;
        if (Math.Abs((pixel & 255) - green) > 55 || Math.Abs(((pixel >> 16) & 255) - green) > 55) return 0;
        return green < 132 ? -1 : green > 172 ? 1 : 0;
    }

    /// <summary>分别校验每个图标的轮廓、内部空白和两侧间隔，排除输入框、文字横线及其他工具条。</summary>
    /// <param name="buffer">窗口底部候选区。</param>
    /// <param name="width">行宽，单位像素。</param>
    /// <param name="x">横线中心横坐标。</param>
    /// <param name="y">横线纵坐标。</param>
    /// <param name="step">相邻按钮的中心间隔。</param>
    /// <param name="ratio">相对轮廓参考坐标的缩放比。</param>
    /// <param name="ink">本次候选的前景色分类。</param>
    /// <param name="work">是否匹配企业微信。</param>
    /// <returns>三个图标各自满足阈值时为真。</returns>
    private static bool HasShape(ReadOnlySpan<int> buffer, int width, int x, int y, int step, double ratio, int ink, bool work)
    {
        var stroke = work ? WorkInk : PersonalInk;
        var blank = work ? WorkBlank : PersonalBlank;
        int radius = Math.Max(1, (int)Math.Round(ratio));
        // 先验证合并转发，普通输入区的图标通常在这一步就会被排除。
        ReadOnlySpan<int> order = [1, 0, 2];
        foreach (int icon in order)
        {
            int center = x + (icon - 1) * step;
            int misses = 0;
            foreach (var point in blank[icon])
            {
                int offset = (y + (int)Math.Round(point.Y * ratio)) * width + center + (int)Math.Round(point.X * ratio);
                if (Tone(buffer[offset]) != -ink && ++misses > 1) return false;
            }
            misses = 0;
            foreach (var point in stroke[icon])
            {
                int offset = (y + (int)Math.Round(point.Y * ratio)) * width + center + (int)Math.Round(point.X * ratio);
                bool found = false;
                for (int i = -radius; i <= radius && !found; i++)
                    for (int j = -radius; j <= radius; j++)
                        if (Tone(buffer[offset + i * width + j]) == ink) { found = true; break; }
                if (!found && ++misses > stroke[icon].Length / 4) return false;
            }
        }
        if (work) return true;
        // 微信输入框里的文字、表情等也可能碰巧覆盖稀疏的轮廓采样点。真正的三个
        // 转发图标之间有两段连续留白，不能夹着输入工具或候选文字的笔画。
        int gap = (int)Math.Round(step * 0.28);
        int top = y - (int)Math.Round(18 * ratio);
        for (int start = x - step; start <= x; start += step)
        {
            int occupied = 0;
            int limit = (step - 2 * gap) * (y - top + 1) / 50;
            for (int row = top; row <= y; row++)
                for (int col = start + gap; col < start + step - gap; col++)
                    if (Tone(buffer[row * width + col]) != -ink && ++occupied > limit) return false;
        }
        return true;
    }
}
