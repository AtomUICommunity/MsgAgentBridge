using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace MsgAgentBridge.Capture.Services;

/// <summary>
/// 系统剪贴板的只读访问，外加一次 Ctrl+C 模拟。
/// <para>
/// 只读取本次复制的消息格式、纯文本和标准图像，
/// 也不把任何字节写入磁盘：这里拿到的是聊天正文，落盘等于把聊天记录存到本地。
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ClipboardReader
{
    /// <summary>单个格式允许读取的上限，防止异常句柄把内存撑爆。</summary>
    private const int MaxBytes = 32 * 1024 * 1024;

    /// <summary>打开剪贴板的重试次数：别的程序短暂占用是常态。</summary>
    private const int OpenAttempts = 6;

    private const byte VK_CONTROL = 0x11;
    private const byte VK_C = 0x43;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    /// <summary>标准纯文本格式。客户端「复制」按钮写的就是它。</summary>
    private const uint CF_UNICODETEXT = 13;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(nint owner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint EnumClipboardFormats(uint format);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int GetClipboardFormatNameW(uint format, [Out] char[] name, int count);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetClipboardData(uint format);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    private static extern nint GetClipboardOwner();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalLock(nint memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(nint memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nuint GlobalSize(nint memory);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);

    /// <summary>剪贴板版本号，每次内容被替换都会递增，用于判断本次复制是否真的发生了。</summary>
    /// <returns>当前序号，零表示不可用。</returns>
    internal static uint Sequence() => GetClipboardSequenceNumber();

    /// <summary>当前剪贴板数据的拥有者进程，用来排除"内容不是目标客户端写的"。</summary>
    /// <returns>拥有者进程号；剪贴板无主或已被清空时为零。</returns>
    internal static int OwnerProcessId()
    {
        var owner = GetClipboardOwner();
        if (owner == 0) return 0;
        GetWindowThreadProcessId(owner, out var pid);
        return (int)pid;
    }

    /// <summary>向当前前台窗口发一次 Ctrl+C。</summary>
    /// <remarks>
    /// 用 <c>keybd_event</c> 而不是 <c>SendInput</c>：本机真机验证就是这条路径，
    /// 两者在单次组合键上没有行为差异，这里沿用已验证的实现。
    /// 调用前必须由调用方确认目标窗口仍在前台，否则按键会送到别的程序。
    /// </remarks>
    internal static void SendCopy()
    {
        keybd_event(VK_CONTROL, 0, 0, 0);
        keybd_event(VK_C, 0, 0, 0);
        Thread.Sleep(50);
        keybd_event(VK_C, 0, KEYEVENTF_KEYUP, 0);
        keybd_event(VK_CONTROL, 0, KEYEVENTF_KEYUP, 0);
    }

    /// <summary>按格式名读取剪贴板里的原始字节。</summary>
    /// <param name="name">注册格式名，大小写不敏感。</param>
    /// <returns>该格式的完整内容；格式不存在或读取失败时为空。</returns>
    internal static byte[]? Read(string name)
    {
        if (!TryOpen()) return null;
        try
        {
            for (uint format = EnumClipboardFormats(0); format != 0; format = EnumClipboardFormats(format))
            {
                if (!Name(format).Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                return Copy(format);
            }
            return null;
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <summary>
    /// 读取剪贴板里的纯文本。微信「复制」按钮写的就是这个标准格式。
    /// </summary>
    /// <returns>文本内容；格式不存在或长度异常时为空。</returns>
    internal static string? ReadText()
    {
        if (!TryOpen()) return null;
        try
        {
            var handle = GetClipboardData(CF_UNICODETEXT);
            if (handle == 0) return null;
            var size = GlobalSize(handle);
            // 至少要有结尾的空字符；异常大的句柄按失败处理，不跟着它分配。
            if (size < 2 || size > MaxBytes) return null;
            var pointer = GlobalLock(handle);
            if (pointer == 0) return null;
            try
            {
                var buffer = new char[(int)(size / 2)];
                Marshal.Copy(pointer, buffer, 0, buffer.Length);
                var text = new string(buffer);
                var end = text.IndexOf('\0');
                return end >= 0 ? text[..end] : text;
            }
            finally
            {
                GlobalUnlock(handle);
            }
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <summary>只在同一次微信复制中读取 PNG 或标准位图，不访问剪贴板里的路径和链接。</summary>
    /// <param name="stamp">本次新写入的剪贴板序号。</param>
    /// <param name="owner">已核对的客户端进程。</param>
    /// <returns>经过解码校验的 PNG；没有图像或图像无效时为空。</returns>
    internal static byte[]? ReadImage(uint stamp, int owner)
    {
        if (stamp == 0 || owner == 0 || !TryOpen()) return null;
        try
        {
            if (stamp != Sequence() || owner != OwnerProcessId()) return null;
            // 只读显式枚举出的格式。部分客户端同时提供多个表示，优先无损 PNG。
            uint png = 0;
            var formats = new HashSet<uint>();
            for (uint id = EnumClipboardFormats(0); id != 0 && formats.Add(id); id = EnumClipboardFormats(id))
                if (id >= 0xc000 && Name(id).ToLowerInvariant() is "png" or "image/png") png = id;
            foreach (uint id in new uint[] { png, 17, 8 })
            {
                if (id == 0 || !formats.Contains(id) || Copy(id) is not { } data) continue;
                try
                {
                    if (ClipboardImage.Decode(data, id != png) is { } image) return image;
                }
                finally { Array.Clear(data); }
            }
            return null;
        }
        catch (Exception) { return null; }
        finally { CloseClipboard(); }
    }

    /// <summary>列出剪贴板里的全部格式名，只用于诊断"客户端到底写了什么"。</summary>
    /// <returns>格式名集合；注册格式返回名称，标准格式返回空串。</returns>
    internal static IReadOnlyList<string> Names()
    {
        if (!TryOpen()) return [];
        try
        {
            var names = new List<string>();
            for (uint format = EnumClipboardFormats(0); format != 0; format = EnumClipboardFormats(format))
                names.Add(Name(format));
            return names;
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <summary>读取一个格式句柄指向的全局内存。</summary>
    /// <param name="format">已经确认存在的格式号。</param>
    /// <returns>格式内容的副本；句柄为空或长度异常时为空。</returns>
    private static byte[]? Copy(uint format)
    {
        var handle = GetClipboardData(format);
        if (handle == 0) return null;
        var size = GlobalSize(handle);
        if (size == 0 || size > MaxBytes) return null;
        var pointer = GlobalLock(handle);
        if (pointer == 0) return null;
        try
        {
            var buffer = new byte[(int)size];
            Marshal.Copy(pointer, buffer, 0, buffer.Length);
            return buffer;
        }
        finally
        {
            GlobalUnlock(handle);
        }
    }

    /// <summary>取格式名。标准格式没有名字，返回空串。</summary>
    /// <param name="format">格式号。</param>
    /// <returns>注册格式的名称。</returns>
    private static string Name(uint format)
    {
        var buffer = new char[256];
        var length = GetClipboardFormatNameW(format, buffer, buffer.Length);
        return length > 0 ? new string(buffer, 0, length) : string.Empty;
    }

    /// <summary>打开剪贴板，短暂占用时重试而不是直接放弃。</summary>
    /// <returns>打开成功且调用方必须负责关闭时为真。</returns>
    private static bool TryOpen()
    {
        for (var attempt = 0; attempt < OpenAttempts; attempt++)
        {
            if (OpenClipboard(0)) return true;
            Thread.Sleep(15);
        }
        return false;
    }
}
