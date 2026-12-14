namespace MsgAgentBridge.Capture.Models;

/// <summary>前台客户端范围。仅有窗口信息不能作为显示转发入口的依据。</summary>
/// <param name="Handle">原生句柄。</param>
/// <param name="Left">客户区左边缘，屏幕像素。</param>
/// <param name="Top">客户区上边缘，屏幕像素。</param>
/// <param name="Width">客户区宽度，像素。</param>
/// <param name="Height">客户区高度，像素。</param>
/// <param name="Scale">系统 DPI 与 96 的比值。</param>
/// <param name="Work">是否为企业微信。</param>
internal sealed record ChatWindow(nint Handle, int Left, int Top, int Width, int Height, double Scale, bool Work);
