namespace MsgAgentBridge.WorkBuddy.Services;

/// <summary>CLI 已完成，但桌面登记未确认。界面保留回执，禁止把定位失败当作投递失败。</summary>
/// <param name="id">本次新建的会话标识，便于在 CLI 中核对。</param>
internal sealed class WorkBuddyRegistrationException(string id)
    : Exception("CLI 已完成，桌面登记未确认。请保留会话 ID，勿重复发送。")
{
    /// <summary>仅显示已核对的会话标识，不附带原始数据库错误。</summary>
    internal string SessionId => id;
}
