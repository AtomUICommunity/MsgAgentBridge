using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using MsgAgentBridge.Capture.Services;
using MsgAgentBridge.Codex.Services;
using MsgAgentBridge.Presentation.ViewModels;
using MsgAgentBridge.Presentation.Views;
using MsgAgentBridge.Routing.Models;

namespace MsgAgentBridge;

/// <summary>使用发布后的原生入口验证裁剪效果。只运行模拟数据，不打开桌面生命周期或连接客户端。</summary>
internal static class AotSmoke
{
    /// <summary>按真实启动顺序验证消息编码、原生 UIA 和主题绑定。异常使构建验证失败。</summary>
    [STAThread]
    public static int Main()
    {
        try
        {
            if (RuntimeFeature.IsDynamicCodeSupported || JsonSerializer.IsReflectionEnabledByDefault)
                throw new InvalidOperationException("需要使用 Native AOT 发布测试入口。");
            var draft = new Forward(new("Mock", Path.GetTempPath()), new("新建"), "模拟消息\n测试", "摘要", [[1], [2]]);
            var input = JsonElement.Parse(CodexAgent.Input(draft).ToJsonString());
            var quote = JsonElement.Parse(input[0].GetProperty("text").GetString()!.Split('\n')[^1]);
            if (quote.GetProperty("quotedChat").GetString() != draft.Quote || input.GetArrayLength() != 3)
                throw new InvalidDataException("图文编码不完整。");
            Console.WriteLine("Native AOT JSON OK");
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            {
                using var session = new AutomationSession();
                unsafe { session.Named("模拟按钮"); }
                Console.WriteLine("UI Automation OK");
            }
            Program.BuildAvaloniaApp().SetupWithoutStarting();
            var owner = new MainWindow();
            using var vm = new MainViewModel([new CodexAgent()], new DesktopImporter(owner)) { Floating = false, Quote = draft.Quote };
            owner.DataContext = vm;
            var content = (Control)owner.Content!;
            var size = new Size(1024, 720);
            content.Measure(size);
            content.Arrange(new Rect(size));
            if (owner.FindControl<TextBox>("QuoteEditor")?.Text != draft.Quote)
                throw new InvalidOperationException("预览绑定失效。");
            owner.Close();
            Console.WriteLine("AtomUI OK");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
