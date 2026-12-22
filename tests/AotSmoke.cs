using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using MsgAgentBridge.Acp.Services;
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
            // 仅在本机临时目录构造文件头，验证无图片的文件引用在裁剪后也能绑定到附件列表。
            if (OperatingSystem.IsWindows())
            {
                var sample = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.mp4");
                try
                {
                    File.WriteAllBytes(sample, "\0\0\0\u000cftypisom"u8.ToArray());
                    vm.LocalFiles.Add(LocalAttachment.Open(sample) ?? throw new InvalidDataException("文件引用验证失败。"));
                }
                finally { File.Delete(sample); }
            }
            owner.DataContext = vm;
            if (OperatingSystem.IsWindows())
            {
                // ItemsControl 要在窗口应用主题和模板后才生成行。隐藏测试窗口且不抢用户焦点。
                owner.Opacity = 0;
                owner.ShowActivated = false;
                owner.ShowInTaskbar = false;
                owner.Show();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }
            var content = (Control)owner.Content!;
            var size = new Size(1024, 720);
            content.Measure(size);
            content.Arrange(new Rect(size));
            if (owner.FindControl<TextBox>("QuoteEditor")?.Text != draft.Quote)
                throw new InvalidOperationException("预览绑定失效。");
            if (OperatingSystem.IsWindows() && !Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(content)
                .OfType<TextBlock>().Any(item => item.IsVisible && item.Text == vm.LocalFiles[0].FullName))
                throw new InvalidOperationException("文件路径预览绑定失效。");
            if (OperatingSystem.IsWindows()) CheckConversationPicker(owner, draft);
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

    /// <summary>在实际窗口中切换下拉项，核对双向绑定与按钮状态，不启动外部进程。</summary>
    private static void CheckConversationPicker(MainWindow owner, Forward draft)
    {
        var agent = new AcpAgent("WorkBuddy", () => throw new InvalidOperationException("不应自动发送。"), "fixture")
        {
            LocalSessions = _ => [(draft.Project, new Conversation("已有对话", "existing"))]
        };
        using var vm = new MainViewModel([agent], new DesktopImporter(owner)) { Quote = draft.Quote };
        owner.DataContext = vm;
        vm.Projects = [draft.Project];
        vm.SelectedProject = draft.Project;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (vm.Loading)
        {
            limit.Token.ThrowIfCancellationRequested();
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        Dispatcher.UIThread.RunJobs();
        var picker = owner.FindControl<ComboBox>("ConversationPicker") ?? throw new InvalidOperationException("缺少对话列表。");
        var button = owner.FindControl<Control>("SendButton") ?? throw new InvalidOperationException("缺少发送按钮。");
        if (picker.SelectedIndex != -1 || button.IsEnabled) throw new InvalidOperationException("未选对话时应禁用发送。");
        foreach (int index in new[] { 0, -1, 1, -1 })
        {
            picker.SelectedIndex = index;
            Dispatcher.UIThread.RunJobs();
            var target = index < 0 ? null : vm.Conversations[index];
            if (!ReferenceEquals(target, vm.SelectedConversation) || button.IsEnabled != (index >= 0))
                throw new InvalidOperationException("对话选择与发送按钮状态不一致。");
        }
    }
}
