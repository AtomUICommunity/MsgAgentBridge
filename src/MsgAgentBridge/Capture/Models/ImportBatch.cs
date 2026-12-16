using MsgAgentBridge.Routing.Models;

namespace MsgAgentBridge.Capture.Models;

/// <summary>用户单次粘贴或导入的临时快照，图片均为解码并重新编码后的 PNG。</summary>
/// <param name="Text">原始文本，保留换行、发送人及时间。</param>
/// <param name="Images">按用户选择次序存放的图片字节。</param>
public sealed record ImportBatch(string Text, IReadOnlyList<byte[]> Images)
{
    /// <summary>只记录本程序生成的图片序号位置，聊天原文中形似图片标记的文字不参与改写。</summary>
    private IReadOnlyList<int> ImagePositions { get; init; } = [];

    /// <summary>拼接逐条消息，并将附图行的序号换算为正文中的字符位置。</summary>
    /// <param name="lines">保持原顺序的消息文本。</param>
    /// <param name="images">对应的图片附件。</param>
    /// <param name="imageRows">实际插入图片标记的消息行下标。</param>
    internal static ImportBatch FromLines(List<string> lines, List<byte[]> images, List<int> imageRows)
    {
        var positions = new List<int>();
        int start = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            if (positions.Count < imageRows.Count && imageRows[positions.Count] == i)
            {
                int marker = lines[i].LastIndexOf("图片 ", StringComparison.Ordinal);
                if (marker < 0) throw new InvalidDataException("图片编号缺失。");
                positions.Add(start + marker + "图片 ".Length);
            }
            start += lines[i].Length + Environment.NewLine.Length;
        }
        return new(string.Join(Environment.NewLine, lines), images) { ImagePositions = positions };
    }

    /// <summary>追加时按已有图片数顺延编号，界面最多允许八张图片，序号始终为一位数。</summary>
    /// <param name="offset">原预览保留的图片数量。</param>
    internal string TextWithImageOffset(int offset)
    {
        if (offset == 0 || ImagePositions.Count == 0) return Text;
        var text = Text.ToCharArray();
        for (int i = 0; i < ImagePositions.Count; i++)
            text[ImagePositions[i]] = (char)('1' + offset + i);
        return new string(text);
    }

    /// <summary>仅本机按勾选行导入时提供实际提取数，不能用文本换行数代替。</summary>
    public int SelectedCount { get; init; }

    /// <summary>系统多选容器返回的结构化选中项，无需按屏幕区域截取。</summary>
    public bool NativeSelection { get; init; }

    /// <summary>客户端通过批量复制返回的消息。不能据此断言与实际勾选总数相等。</summary>
    public bool CompleteSelection { get; init; }

    /// <summary>已明确有图片占位符、但无法可靠取得图像的条数。</summary>
    public int MissingImages { get; init; }

    /// <summary>缺失图片中属于动画表情的条数，已包含在 MissingImages 内。</summary>
    public int MissingStickers { get; init; }

    /// <summary>本次导入明确匹配的本机文件，顺序与消息一致，不含封面或抽帧。</summary>
    public IReadOnlyList<LocalAttachment> LocalFiles { get; init; } = [];

    /// <summary>只保留消息位置、未作为附件导入的视频条数。</summary>
    public int OmittedVideos { get; init; }

    /// <summary>未能在企业微信文件缓存中匹配到原件的普通文件数。</summary>
    public int MissingFiles { get; init; }

    /// <summary>以已勾选气泡截图或动画表情静态帧作为预览的图片数。</summary>
    public int PreviewImages { get; init; }
}
