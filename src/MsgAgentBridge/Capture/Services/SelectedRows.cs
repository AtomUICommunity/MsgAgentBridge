using System.Drawing;
using System.Runtime.InteropServices;
using MsgAgentBridge.Capture.Models;
using SkiaSharp;

namespace MsgAgentBridge.Capture.Services;

/// <summary>仅在用户点击后工作。先确认勾选列，再按勾选行局部提取，永远不滚动、遍历聊天历史或识别整窗。</summary>
internal static class SelectedRows
{
    /// <summary>按工具栏中心反推聊天面板边缘。每行以独立勾选标记、选中底色和相邻空隙作为界限。</summary>
    /// <param name="window">点击时复核的窗口范围。</param>
    /// <param name="bar">复核过的自绘转发工具栏。</param>
    /// <param name="read">只允许读取前台客户区内的指定矩形。返回的内存由本方法清空。</param>
    /// <param name="header">排除系统标题栏。已裁切的测试样本传零。</param>
    /// <returns>从上至下排列的可见勾选消息，边界不明确的行不会进入预览。</returns>
    internal static IReadOnlyList<SelectedBubble> Extract(ChatWindow window, Toolbar bar, Func<Rectangle, int[]?> read,
        int header = 0)
    {
        if (bar.Handle != window.Handle || bar.Pitch <= 0) return [];
        double scale = bar.Pitch / (window.Work ? 68d : 72d);
        if (scale < 0.6 || scale > 4) return [];
        var center = bar.X - window.Left + (window.Work ? 4.15 : 3.17) * bar.Pitch;
        int approx = (int)Math.Round(2 * center - window.Width + (window.Work ? 23 : 38) * scale);
        int stop = Math.Min(window.Height, bar.Y - window.Top - (int)(37 * scale)) - header;
        if (stop < 30 * scale) return [];
        var marks = FindColumn(window, bar, read, approx, header, stop, scale);
        if (marks.IsEmpty) return [];
        int start = marks.X;
        var lane = read(marks);
        if (lane == null) return [];
        try
        {
            var points = Checks(lane, marks.Width, stop, scale, window.Work);
            if (points.Count == 0 || points.Any(p => Math.Abs(p.X - points[0].X) > 3 * scale)) return [];
            var results = new List<SelectedBubble>();
            for (int i = 0; i < points.Count; i++)
            {
                var point = points[i];
                int x = point.X + start;
                int gutter = point.X + (int)(12 * scale);
                if (gutter >= marks.Width) continue;
                int background = lane[point.Y * marks.Width + gutter];
                // 勾选框和白色对勾已由 Checks 验证，底色只用于确定行边界。
                if (!IsRowBackground(background, window.Work)) continue;
                int top = Math.Max(0, point.Y - (int)(17 * scale));
                for (int y = point.Y - 1; y >= top; y--)
                    if (Distance(lane[y * marks.Width + gutter], background) > 3) { top = y + 1; break; }
                int bottom = i + 1 < points.Count ? points[i + 1].Y - (int)(19 * scale) : stop;
                // 在相邻未勾选行之前，勾选栏底色已经改变；中途换色立即截断。
                for (int y = point.Y; y < bottom; y++)
                    if (Distance(lane[y * marks.Width + gutter], background) > 3) { bottom = y; break; }
                if (bottom - point.Y < 12 * scale) continue;
                int left = x + (int)((window.Work ? 56 : 77) * scale);
                int right = Math.Min(window.Width, (int)(2 * center - x - (window.Work ? 31 : 20) * scale));
                if (right - left < 60 * scale) continue;
                var region = Rectangle.FromLTRB(left, header + top, right, header + bottom);
                var data = read(region);
                if (data == null) continue;
                try
                {
                    var bubble = Crop(data, region.Width, region.Height, background, point.Y - top, scale,
                        top == 0, bottom == stop);
                    if (bubble != null) results.Add(bubble with { Y = header + point.Y });
                }
                finally { Array.Clear(data); }
            }
            // 读取期间发生滚动或勾选变化时，丢弃整批，避免将旧坐标用于新的消息。
            if (results.Count == 0) return [];
            var verified = read(marks);
            if (verified == null) return [];
            try
            {
                return points.SequenceEqual(Checks(verified, marks.Width, stop, scale, window.Work)) ? results : [];
            }
            finally { Array.Clear(verified); }
        }
        finally { Array.Clear(lane); }
    }

    /// <summary>群成员栏占据窗口右侧时，对称推算会把左边界算到会话列表。分段验证勾选标记，只对唯一匹配的列读取气泡。</summary>
    /// <param name="window">已核实的源窗口。</param>
    /// <param name="bar">转发栏位置。</param>
    /// <param name="read">受限的局部像素提供器。</param>
    /// <param name="approx">按无侧栏窗口推算的勾选列。</param>
    /// <param name="header">标题栏下界。</param>
    /// <param name="height">勾选标记搜索高度。</param>
    /// <param name="scale">按图标实测的缩放比例。</param>
    /// <returns>只含勾选标记和两侧留白的窄条。多列冲突时放弃。</returns>
    private static Rectangle FindColumn(ChatWindow window, Toolbar bar, Func<Rectangle,int[]?> read,
        int approx, int header, int height, double scale)
    {
        int half = (int)(53 * scale);
        int limit = Math.Min(window.Width, Math.Max(approx + half, bar.X - window.Left));
        int? column = null;
        int step = (int)(74 * scale);
        int max = window.Work ? 5 : 0;
        for (int i = 0; i <= max; i++)
        {
            int left = Math.Max(0, approx - half + i * step);
            int right = Math.Min(limit, approx + half + i * step);
            if (left >= limit) break;
            if (right - left < 20 * scale) continue;
            var strip = new Rectangle(left, header, right - left, height);
            var pixels = read(strip);
            if (pixels == null) continue;
            try
            {
                foreach (var p in Checks(pixels, strip.Width, height, scale, window.Work))
                {
                    int gutter = p.X + (int)(12 * scale);
                    if (gutter >= strip.Width || !IsRowBackground(pixels[p.Y * strip.Width + gutter], window.Work)) continue;
                    if (column.HasValue && Math.Abs(column.Value - (p.X + left)) > 3 * scale) return Rectangle.Empty;
                    column = p.X + left;
                }
            }
            finally { Array.Clear(pixels); }
            if (column.HasValue) break;
        }
        if (column is not int x) return Rectangle.Empty;
        int start = Math.Max(0, x - (int)(14 * scale));
        return new(start, header, Math.Min(window.Width, x + (int)(18 * scale)) - start, height);
    }

    /// <summary>企业微信勾选后可能只改变复选框，未重绘整行。底色本身永远不能证明消息已选。</summary>
    /// <param name="pixel">已验证勾选框右侧的留白像素。</param>
    /// <param name="work">企业微信为真，微信为假。</param>
    /// <returns>是否属于相应客户端已验证的行背景。</returns>
    private static bool IsRowBackground(int pixel, bool work) => work
        ? Distance(pixel, 0xeef0f3) <= 3 || Distance(pixel, 0xf5f7fa) <= 2
        : Distance(pixel, 0xe6e6e6) <= 3;

    /// <summary>匹配实心蓝方框或绿圆中的白色对勾。空圈、头像、纯色块和单个高亮点不能通过。</summary>
    /// <param name="data">勾选列的临时 BGR 数据。</param>
    /// <param name="width">勾选列行宽。</param>
    /// <param name="height">工具栏以上的可见高度。</param>
    /// <param name="scale">按按钮间距测得的实际缩放。</param>
    /// <param name="work">企业微信使用蓝色，微信使用绿色。</param>
    /// <returns>按屏幕纵坐标排序的勾选中心。</returns>
    private static List<Point> Checks(int[] data, int width, int height, double scale, bool work)
    {
        int fill = work ? 0x267ef0 : 0x00c375;
        int r = (int)Math.Round(8 * scale);
        var found = new List<Point>();
        for (int y = 1; y < height - 2 * r; y++)
        {
            for (int x = r + 1; x < width - r - 1; x++)
            {
                // 抗锯齿后的上沿可能正好处于两个阈值之间。使用同一个分界，确保只匹配一次进色边界。
                if (Distance(data[y * width + x], fill) >= 35 || Distance(data[(y - 1) * width + x], fill) < 35) continue;
                int cy = y + r;
                if (Distance(data[cy * width + x - r - 1], fill) < 45 ||
                    Distance(data[cy * width + x + r + 1], fill) < 45) continue;
                int colored = 0;
                int white = 0;
                int arms = 0;
                for (int v = -r; v < r; v++)
                for (int u = -r; u < r; u++)
                {
                    int pixel = data[(cy + v) * width + x + u];
                    if (Distance(pixel, fill) < 35) colored++;
                    if (Math.Abs(u) > r * 0.65 || Math.Abs(v) > r * 0.58 || Distance(pixel, 0xffffff) > 90) continue;
                    white++;
                    if (u < -0.25 * r && v >= -0.25 * r) arms |= 1;
                    if (u >= -0.3 * r && u <= 0.15 * r && v > 0.1 * r) arms |= 2;
                    if (u > 0.2 * r && v < 0) arms |= 4;
                }
                if (arms != 7 || white < r * 0.55 || white > r * r * 0.55 ||
                    colored < r * r * (work ? 3 : 2.45)) continue;
                found.Add(new Point(x, cy));
                y += 2 * r;
                break;
            }
        }
        return found;
    }

    /// <summary>只保留选中行内气泡的包围框，排除背景、空白及后续分隔行，无法确定边界时跳过。</summary>
    /// <param name="data">已验证勾选行的临时像素。</param>
    /// <param name="width">消息区域宽度。</param>
    /// <param name="height">消息区域高度。</param>
    /// <param name="background">勾选后的行底色。</param>
    /// <param name="mark">同一行勾选中心相对坐标。</param>
    /// <param name="scale">聊天面板缩放。</param>
    /// <param name="atViewportTop">是否紧贴可见消息区域上边缘。</param>
    /// <param name="atViewportBottom">是否紧贴可见消息区域下边缘。</param>
    /// <returns>只含气泡的 PNG 和文本候选标识。</returns>
    private static SelectedBubble? Crop(int[] data, int width, int height, int background, int mark, double scale,
        bool atViewportTop, bool atViewportBottom)
    {
        // 先限定连续气泡。右侧悬浮的「新消息」提示会使左侧文字的包围框横跨整行，
        // 既会把提示带进附件，也会让气泡底色占比过低而误判为图片。
        int limit = BubbleLimit(data, width, height, mark, scale, background);
        int left = width, right = -1, top = height, bottom = -1, blank = 0, surface = 0;
        for (int y = 0; y < height; y++)
        {
            int count = 0;
            for (int x = 0; x < limit; x++)
            {
                int color = data[y * width + x];
                if (Distance(color, background) < 5) continue;
                if (IsSurface(color)) surface++;
                count++;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
            }
            if (count >= 3)
            {
                blank = 0;
                top = Math.Min(top, y);
                bottom = y;
            }
            else if (++blank >= 3 * scale && bottom >= mark + 5 * scale) break;
        }
        // 气泡贴到采样边缘可能只有半行，跳过不完整的内容。
        if ((atViewportTop && top == 0) || (atViewportBottom && bottom == height - 1) || top > mark + 18 * scale ||
            bottom < mark + 5 * scale || left >= right || right - left < 10 * scale)
            return null;
        // 消息必须靠近左侧或右侧气泡起始位置，拒绝居中的系统时间与不明控件。
        if (left > 30 * scale && width - right > 30 * scale) return null;
        int w = right - left + 1;
        int h = bottom - top + 1;
        using var bitmap = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
        for (int row = 0; row < h; row++)
            Marshal.Copy(data, (top + row) * width + left, bitmap.GetPixels() + row * bitmap.RowBytes, w);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return new(encoded.ToArray(), surface > w * h * 0.28);
    }

    /// <summary>仅在行背景以外检查两种客户端的文本气泡底色。</summary>
    /// <param name="color">气泡候选像素。</param>
    /// <returns>是否匹配已知文本底色。</returns>
    private static bool IsSurface(int color) =>
        Distance(color, 0xe4e7eb) < 3 || Distance(color, 0xc9e7ff) < 3 ||
        Distance(color, 0xeeeef0) < 3 || Distance(color, 0x95ec69) < 8;

    /// <summary>仅当左侧明确存在文本气泡时，沿气泡后的连续空白排除右侧独立浮层。右侧发言和图片保留原边界。</summary>
    /// <param name="data">已确认勾选的单行临时区域。</param>
    /// <param name="width">原始像素宽度，也是每行的内存步长。</param>
    /// <param name="height">原始像素高度。</param>
    /// <param name="mark">行内的勾选中心。</param>
    /// <param name="scale">按工具栏测得的界面比例。</param>
    /// <param name="background">该行实际背景色。</param>
    /// <returns>气泡右侧排他边界，未发现分隔带时返回原宽度。</returns>
    private static int BubbleLimit(int[] data, int width, int height, int mark, double scale, int background)
    {
        int gap = (int)Math.Ceiling(18 * scale);
        int end = Math.Min(height, mark + (int)(26 * scale));
        int hits = 0;
        for (int y = Math.Max(0, mark - (int)(12 * scale)); y < end; y++)
        for (int x = 0; x < Math.Min(width, 24 * scale); x++)
        {
            int color = data[y * width + x];
            if (Distance(color, background) >= 5 && IsSurface(color)) hits++;
        }
        if (hits < 45 * scale * scale) return width;
        int blank = 0;
        for (int x = (int)(20 * scale); x < width; x++)
        {
            bool empty = true;
            for (int y = 0; y < height; y++)
            {
                if (Distance(data[y * width + x], background) < 5) continue;
                empty = false;
                break;
            }
            blank = empty ? blank + 1 : 0;
            if (blank >= gap) return x + 1;
        }
        return width;
    }

    /// <summary>用三通道最大差比较颜色，忽略窗口设备未定义的透明度。</summary>
    /// <param name="a">实测像素。</param>
    /// <param name="b">目标颜色。</param>
    /// <returns>0 至 255 的最大分量差。</returns>
    private static int Distance(int a, int b) => Math.Max(Math.Abs((a & 255) - (b & 255)),
        Math.Max(Math.Abs(((a >> 8) & 255) - ((b >> 8) & 255)), Math.Abs(((a >> 16) & 255) - ((b >> 16) & 255))));
}
