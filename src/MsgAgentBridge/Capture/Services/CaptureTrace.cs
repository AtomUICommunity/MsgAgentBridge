namespace MsgAgentBridge.Capture.Services;

/// <summary>
/// 采集链路诊断输出。只有设置环境变量 <c>MSGAGENTBRIDGE_DIAGNOSTICS=1</c> 时才生效，
/// 同时写到标准错误流和临时目录下的 <c>msgagentbridge-capture.log</c>。
/// <para>
/// 只输出路径名、命中与否、计数和错误类型名，<b>绝不输出聊天正文、窗口标题或坐标</b>：
/// 诊断日志会落盘，写入这些内容等于把聊天记录存到磁盘上。
/// </para>
/// </summary>
internal static class CaptureTrace
{
    /// <summary>诊断开关，进程内只读取一次。</summary>
    internal static readonly bool Enabled = Environment.GetEnvironmentVariable("MSGAGENTBRIDGE_DIAGNOSTICS") == "1";

    /// <summary>诊断日志文件路径；未开启诊断时为空。GUI 程序不便重定向标准错误，因此直接落盘。</summary>
    private static readonly string? FilePath = Enabled
        ? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "msgagentbridge-capture.log")
        : null;

    /// <summary>串行化文件写入，避免并发追加互相踩。</summary>
    private static readonly object Gate = new();

    /// <summary>本次进程是否已经写过日志头。</summary>
    private static bool started;

    /// <summary>写一条采集链路事件。</summary>
    /// <param name="step">路径名，如 <c>uia</c>、<c>copy</c>、<c>clipboard</c>、<c>ocr</c>。</param>
    /// <param name="result">结果标识，如 <c>hit</c>、<c>miss</c>、<c>skip</c>。</param>
    /// <param name="detail">附加信息，只允许放计数、位掩码、错误类型名。</param>
    internal static void Step(string step, string result, string? detail = null)
    {
        if (!Enabled) return;
        var line = detail == null ? $"capture:{step}={result}" : $"capture:{step}={result} {detail}";
        Console.Error.WriteLine(line);
        Append(line);
    }

    /// <summary>写一条带异常类型名的事件，用于定位某条路径为何中断。</summary>
    /// <param name="step">路径名。</param>
    /// <param name="error">捕获到的异常，只记录类型名。</param>
    internal static void Fail(string step, Exception error) => Step(step, "error", error.GetType().Name);

    /// <summary>把一行事件追加到诊断文件。任何写入失败都不得影响采集本身。</summary>
    /// <param name="line">已经组装好的事件文本。</param>
    private static void Append(string line)
    {
        if (FilePath == null) return;
        try
        {
            lock (Gate)
            {
                if (!started)
                {
                    started = true;
                    File.AppendAllText(FilePath, $"{Environment.NewLine}==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} pid={Environment.ProcessId} ===={Environment.NewLine}");
                }
                File.AppendAllText(FilePath, $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
            }
        }
        catch (Exception)
        {
            // 磁盘满、文件被占用等情况只丢诊断，不能打断用户操作。
        }
    }
}
