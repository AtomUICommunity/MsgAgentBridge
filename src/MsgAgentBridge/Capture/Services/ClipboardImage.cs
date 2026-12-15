using System.Buffers.Binary;
using SkiaSharp;

namespace MsgAgentBridge.Capture.Services;

/// <summary>将本次复制携带的标准图像转成预览使用的 PNG。仅在内存中处理，不打开外部文件。</summary>
internal static class ClipboardImage
{
    /// <summary>解码前限制像素规模，重新编码后检查附件大小。</summary>
    /// <param name="data">新剪贴板载荷。</param>
    /// <param name="dib">标准 Windows 位图为真，注册 PNG 格式为假。</param>
    /// <returns>PNG 内容，遇到无效位图或超限时为空。</returns>
    internal static byte[]? Decode(byte[] data, bool dib)
    {
        if (data.Length is < 8 or > 32 * 1024 * 1024) return null;
        if (dib)
        {
            // DIB 缺少 BMP 文件头。只接受常见的真彩色像素，不能将剪贴板偏移直接交给解码器。
            if (data.Length < 40) return null;
            int header = BinaryPrimitives.ReadInt32LittleEndian(data);
            int width = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
            long height = Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8)));
            int depth = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(14));
            int mode = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(16));
            if (header is not (40 or 108 or 124) || width <= 0 || height == 0 || width * height > 24_000_000 ||
                depth is not (24 or 32) || mode is not (0 or 3) ||
                BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(12)) != 1 ||
                BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(32)) != 0) return null;
            int offset = header + (mode == 3 && header == 40 ? 12 : 0);
            if (offset + ((width * (long)depth + 31) / 32 * 4) * height > data.Length) return null;
            var file = new byte[14 + data.Length];
            file[0] = (byte)'B';
            file[1] = (byte)'M';
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(2), file.Length);
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(10), offset + 14);
            data.CopyTo(file, 14);
            data = file;
        }
        else if (!data.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return null;
        return DecodeEncoded(data, data.Length);
    }

    /// <summary>将内嵌或标准位图转为 PNG，只解码实际写入的字节并限制像素数。</summary>
    /// <param name="data">当前图片缓冲区。</param>
    /// <param name="length">有效字节数，不能包含后续附件。</param>
    /// <returns>校验且重新编码的图片，过大或无效时返回空。</returns>
    internal static byte[]? DecodeEncoded(byte[] data, int length)
    {
        if (length is < 8 or > 32 * 1024 * 1024 || length > data.Length) return null;
        using var codec = SKCodec.Create(new MemoryStream(data, 0, length, writable: false));
        if (codec == null || (long)codec.Info.Width * codec.Info.Height is <= 0 or > 24_000_000) return null;
        using var bitmap = SKBitmap.Decode(codec);
        using var encoded = bitmap?.Encode(SKEncodedImageFormat.Png, 100);
        return encoded is { Size: > 0 and <= 12 * 1024 * 1024 } ? encoded.ToArray() : null;
    }
}
