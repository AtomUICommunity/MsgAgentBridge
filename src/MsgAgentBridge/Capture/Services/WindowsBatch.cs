using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using MsgAgentBridge.Capture.Models;
#if WINDOWS
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using SkiaSharp;
using System.Runtime.InteropServices.WindowsRuntime;
#endif

namespace MsgAgentBridge.Capture.Services;

/// <summary>仅由用户点击触发的批量导入。优先原生勾选复制，无法调用时只处理本机确认的可见行。</summary>
[SupportedOSPlatform("windows10.0.19041")]
internal static class WindowsBatch
{
    /// <summary>
    /// 依次尝试客户端剪贴板、系统选区、原生复制和可见勾选气泡。
    /// </summary>
    /// <param name="expected">点击之前看到的工具栏。</param>
    /// <param name="last">同一窗口的最后一个选区事件标识。</param>
    /// <param name="progress">仅回报已确认的行数。</param>
    /// <param name="token">用户在悬浮按钮上取消或超时后停止。</param>
    /// <param name="unchanged">选中项事件版本是否仍与本次点击一致。</param>
    /// <returns>原生复制成功时返回系统序号，否则返回本机提取的草稿或空结果。</returns>
    internal static async Task<(uint Stamp, ImportBatch? Batch)> CaptureAsync(Toolbar expected,
        (nint Handle, int Object, int Child) last, Action<int> progress, CancellationToken token,
        Func<bool> unchanged)
    {
        if (expected.Handle == 0) return default;
        CaptureTrace.Step("batch", "start");
        var client = WindowsSelection.Foreground();
        if (client == null || client.Handle != expected.Handle)
        {
            CaptureTrace.Step("batch", "miss", "window-changed");
            return default;
        }
        var verified = WindowsToolbarBand.Locate(client) ?? WindowsSelection.Locate(null, out _);
        if (verified == null || verified.Handle != client.Handle || Math.Abs(verified.X - expected.X) > 25 * client.Scale ||
            Math.Abs(verified.Y - expected.Y) > 32 * client.Scale)
        {
            CaptureTrace.Step("batch", "miss", verified == null ? "no-toolbar" : "toolbar-moved");
            return default;
        }
        token.ThrowIfCancellationRequested();
        if (!unchanged()) return default;
        // 先复核多选工具栏，再请求该客户端导出选区。
        try
        {
            var copied = MultiSelectCopy.TryCapture(client, verified, token);
            if (copied != null)
            {
                CaptureTrace.Step("batch", "done", $"path=clipboard rows={copied.SelectedCount}");
                return (0, copied);
            }
        }
        catch (Exception error) when (!token.IsCancellationRequested) { CaptureTrace.Fail("clipboard", error); /* 私有格式不可用时仍可退回系统选区和读屏。 */ }
        token.ThrowIfCancellationRequested();
        try
        {
            var direct = NativeSelection.TryRead(client, verified, last, token);
            if (direct != null)
            {
                CaptureTrace.Step("batch", "done", $"path=uia rows={direct.SelectedCount}");
                return (0, direct);
            }
        }
        catch (Exception error) when (!token.IsCancellationRequested) { CaptureTrace.Fail("uia", error); /* 不支持选择模式时仍可尝试同组复制。 */ }
        token.ThrowIfCancellationRequested();
        try
        {
            WindowsSelection.Locate(expected, out var stamp, token);
            token.ThrowIfCancellationRequested();
            if (stamp != 0)
            {
                CaptureTrace.Step("batch", "done", "path=copy");
                return (stamp, null);
            }
        }
        catch (Exception error) when (!token.IsCancellationRequested) { CaptureTrace.Fail("copy", error); /* 原生控件失效时，仍须重新确认自绘工具栏。 */ }
        token.ThrowIfCancellationRequested();
        if (WindowsSelection.Foreground() != client)
        {
            CaptureTrace.Step("batch", "miss", "focus-lost");
            return default;
        }
        var current = WindowsToolbarBand.Locate(client);
        if (current == null || Math.Abs(current.X - expected.X) > 25 * client.Scale ||
            Math.Abs(current.Y - expected.Y) > 32 * client.Scale)
        {
            CaptureTrace.Step("batch", "miss", "toolbar-moved");
            return default;
        }
        var bubbles = WindowsToolbarBand.ReadCheckedRows(client, current);
        if (bubbles == null || bubbles.Count == 0)
        {
            CaptureTrace.Step("batch", "miss", "no-rows");
            return default;
        }
        progress(bubbles.Count);
        var batch = await RecognizeAsync(bubbles, token);
        bool stable = WindowsSelection.Foreground() == client && WindowsToolbarBand.Locate(client) == current;
        CaptureTrace.Step("batch", stable ? "done" : "miss",
            stable ? $"path=local rows={bubbles.Count}" : "window-changed");
        return stable ? (0u, batch) : default;
    }

    /// <summary>按屏幕顺序处理已确认的消息。非文本或识别失败时保留单条图片，禁止静默丢弃。</summary>
    /// <param name="bubbles">已经分离的勾选气泡，里面不含其他行。</param>
    /// <param name="token">用户取消后不再识别后续气泡。</param>
    /// <returns>可供用户逐项检查和编辑的批次。</returns>
    internal static async Task<ImportBatch> RecognizeAsync(IReadOnlyList<SelectedBubble> bubbles, CancellationToken token = default)
    {
        var imageRows = new List<int>();
        var images = new List<byte[]>();
        var lines = new List<string>();
        int fromOcr = 0, fromImage = 0;
#if WINDOWS
        OcrEngine? engine = null;
        try
        {
            engine = OcrEngine.TryCreateFromLanguage(new Language("zh-CN")) ?? OcrEngine.TryCreateFromUserProfileLanguages();
        }
        catch (Exception) { /* 未安装系统语言包时保留勾选气泡图片。 */ }
#endif
        foreach (var bubble in bubbles)
        {
            token.ThrowIfCancellationRequested();
            string? text = null;
#if WINDOWS
            if (engine != null && bubble.IsText)
            {
                try { text = await ReadTextAsync(engine, bubble.Png); }
                catch (Exception) { /* 个别图片无法解码时按附件导入，避免跳过该消息。 */ }
            }
#else
            await Task.CompletedTask;
#endif
            if (string.IsNullOrWhiteSpace(text))
            {
                imageRows.Add(lines.Count);
                images.Add(bubble.Png);
                lines.Add($"[所选消息图片 {images.Count}]");
                fromImage++;
            }
            else
            {
                lines.Add(text);
                fromOcr++;
            }
        }
        // 每条消息的最终来源都记下来：本机识别/图片。转发结果不准时先看这两个数。
        CaptureTrace.Step("recognize", "done", $"ocr={fromOcr} image={fromImage}");
        return ImportBatch.FromLines(lines, images, imageRows) with { SelectedCount = bubbles.Count };
    }

#if WINDOWS
    /// <summary>只在 Windows 本机识别已选气泡。提高小字号的采样尺寸，合并中文字符间的 OCR 空格。</summary>
    /// <param name="engine">系统当前可用的离线 OCR 引擎。</param>
    /// <param name="png">一条独立气泡的像素，不写入临时文件。</param>
    /// <returns>保留原有换行的可编辑文字，无法识别时为空。</returns>
    private static async Task<string> ReadTextAsync(OcrEngine engine, byte[] png)
    {
        // 短消息也要给系统 OCR 留出分行和分词的空白。
        using var source = SKBitmap.Decode(png);
        double factor = Math.Min(2.0, (OcrEngine.MaxImageDimension - 64d) / Math.Max(source.Width, source.Height));
        int width = (int)Math.Max(1, source.Width * factor);
        int height = (int)Math.Max(1, source.Height * factor);
        // 系统在孤立的两三个字上可能找不到文本行。短气泡仅在识别缓冲内平铺，
        // 输出时按词的右边界裁回第一份，不拼接重复文字。
        bool shortLine = width < 320 && height < 160;
        using var padded = new SKBitmap((shortLine ? width * 3 : width) + 64, height + 64, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(padded))
        using (var image = SKImage.FromBitmap(source))
        {
            canvas.Clear(SKColors.White);
            for (int x = 32; x < padded.Width - 32; x += width)
                canvas.DrawImage(image, SKRect.Create(x, 32, width, height), new SKSamplingOptions(SKFilterMode.Linear));
        }
        var bytes = padded.Bytes;
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(bytes.AsBuffer(), BitmapPixelFormat.Bgra8,
            padded.Width, padded.Height, BitmapAlphaMode.Ignore);
        var result = await engine.RecognizeAsync(bitmap);
        string text = string.Join(Environment.NewLine, result.Lines.Select(line =>
            FormatWords(line.Words, shortLine ? 32 + width : padded.Width)));
        return Regex.Replace(text, @"(?<=[\u3400-\u9fff]) +(?=[\u3400-\u9fff])", "").Trim();
    }

    /// <summary>依据相邻数字的实际字框间距去除 OCR 分词产生的空格，保留不同数字组之间的间隔。</summary>
    /// <param name="words">系统返回的同行单词，按视觉顺序排列。</param>
    /// <param name="right">本次原始气泡在识别缓冲中的右侧边界，排除短句平铺副本。</param>
    /// <returns>重建的单行文本，不跨行或跨气泡拼接。</returns>
    private static string FormatWords(IReadOnlyList<OcrWord> words, int right)
    {
        var line = new System.Text.StringBuilder();
        OcrWord? previous = null;
        foreach (var word in words)
        {
            if (word.BoundingRect.Right > right || string.IsNullOrEmpty(word.Text)) continue;
            if (previous != null)
            {
                var gap = word.BoundingRect.Left - previous.BoundingRect.Right;
                var height = Math.Min(previous.BoundingRect.Height, word.BoundingRect.Height);
                if (!char.IsDigit(previous.Text[^1]) || !char.IsDigit(word.Text[0]) || gap > height / 3)
                    line.Append(' ');
            }
            line.Append(word.Text);
            previous = word;
        }
        return line.ToString().Trim();
    }
#endif
}
