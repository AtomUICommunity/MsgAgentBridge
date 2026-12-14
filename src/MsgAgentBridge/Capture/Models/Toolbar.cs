namespace MsgAgentBridge.Capture.Models;

/// <summary>仅在检测到原生转发工具栏时生成的锚点，坐标为工具栏左边缘和垂直中心。</summary>
/// <param name="X">原生工具栏左边缘的屏幕像素坐标。</param>
/// <param name="Y">原生工具栏垂直中心的屏幕像素坐标。</param>
/// <param name="Handle">Windows 源窗口，其他平台为零。</param>
/// <param name="VisualOnly">图标定位未证明原生复制可用，点击时必须独立核对勾选行。</param>
public sealed record Toolbar(int X, int Y, nint Handle = 0, bool VisualOnly = false)
{
    /// <summary>浮窗逻辑尺寸，供视图、定位和多屏验证共用。</summary>
    public const double ButtonWidth = 64, ButtonHeight = 56;

    /// <summary>从工具栏图标的前景色判断背景是否为深色。</summary>
    public bool DarkBackground { get; init; }

    /// <summary>已确认的相邻原生按钮中心间距，单位为实际像素，供点击后定位勾选列。</summary>
    public int Pitch { get; init; }

    /// <summary>优先在原生工具栏左侧居中显示。左侧空间不足时上移，避免遮住转发按钮。</summary>
    /// <param name="scale">当前屏幕缩放倍数。</param>
    /// <param name="left">可用工作区或源窗口左界，使用屏幕像素。</param>
    /// <returns>尚未裁剪到屏幕工作区的浮窗左上角。</returns>
    internal (int X, int Y) Place(double scale, int left)
    {
        int x = X - (int)Math.Ceiling((ButtonWidth + 8) * scale);
        return x >= left
            ? (x, Y - (int)Math.Round(ButtonHeight * scale / 2))
            : (Math.Max(X, left), Y - (int)Math.Ceiling((ButtonHeight + 46) * scale));
    }
}
