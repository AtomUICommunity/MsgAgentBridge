namespace MsgAgentBridge.Presentation.ViewModels;

/// <summary>独立 CLI 的准备阶段。仅完成账号检测后才允许向已有对话发送。</summary>
internal enum CodeBuddyStep
{
    Hidden,
    Checking,
    Missing,
    Installing,
    NeedsDesktop,
    NeedsLogin,
    LoginOpened,
    CheckFailed,
    Ready
}
