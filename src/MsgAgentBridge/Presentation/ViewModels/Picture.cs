using Avalonia.Media.Imaging;

namespace MsgAgentBridge.Presentation.ViewModels;

/// <summary>预计发送的图片与对应缩略图绑定，移除时释放原生图形资源。</summary>
/// <param name="bytes">已固定的 PNG 数据。</param>
public sealed class Picture(byte[] bytes) : IDisposable
{
    /// <summary>确认时原样传入服务端的内容，预览后不再修改。</summary>
    public byte[] Bytes { get; } = bytes;

    /// <summary>只保留缩略图用于列表，限制预览所占显存。</summary>
    public Bitmap Preview { get; } = Thumbnail(bytes);

    /// <summary>按长边限制缩略图，避免超宽图片按固定高度放大后占用过多内存。</summary>
    /// <param name="data">用户导入且已通过尺寸校验的 PNG。</param>
    /// <returns>长边最多 640 像素的预览图，所有权交由当前列表项。</returns>
    private static Bitmap Thumbnail(byte[] data)
    {
        using var stream = new MemoryStream(data);
        int width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16));
        int height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20));
        if (Math.Max(width, height) <= 640) return new Bitmap(stream);
        return width > height ? Bitmap.DecodeToWidth(stream, 640) : Bitmap.DecodeToHeight(stream, 640);
    }

    /// <summary>图片从列表移除或窗口关闭时释放本机位图。</summary>
    public void Dispose() => Preview.Dispose();
}
