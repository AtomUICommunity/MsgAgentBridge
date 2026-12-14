using Xunit;

namespace MsgAgentBridge.Tests.Routing;

/// <summary>仅在测试脚本提供隔离的模拟服务时运行 CLI 集成用例。</summary>
public sealed class LoopbackFactAttribute : FactAttribute
{
    /// <summary>普通测试标记为跳过，防止把未调用真实协议报告为成功。</summary>
    public LoopbackFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("BRIDGE_TEST_HOME") == null)
            Skip = "使用 python tests/loopback.py 在独立存储中运行。";
    }
}
