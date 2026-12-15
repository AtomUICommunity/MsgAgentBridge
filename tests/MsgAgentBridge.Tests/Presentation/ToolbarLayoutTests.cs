#if WINDOWS
using Avalonia;
using Avalonia.Controls;
using MsgAgentBridge.Presentation.ViewModels;
using MsgAgentBridge.Presentation.Views;
using MsgAgentBridge.Capture.Services;
using SkiaSharp;
using Xunit;

namespace MsgAgentBridge.Tests.Presentation;

/// <summary>以桌面实际主题加载转发浮窗。只检查界面布局，不显示窗口或调用聊天客户端。</summary>
public sealed class ToolbarLayoutTests
{
    /// <summary>图标位于标题上方，提取期间同一按钮切换成取消入口。</summary>
    [Fact]
    public async Task SingleActionFitsInsideTheOverlay()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                Program.BuildAvaloniaApp().SetupWithoutStarting();
                var desktop = new SimulatedDesktop();
                using var vm = new MainViewModel([desktop], desktop) { Floating = false };
                var owner = new MainWindow { DataContext = vm };
                var window = new ToolbarWindow();
                window.Attach(owner, vm);
                try
                {
                    var button = Assert.IsType<Button>(window.Content);
                    var area = new Size(window.Width, window.Height);
                    button.Measure(area);
                    button.Arrange(new Rect(area));
                    Assert.True(button.IsVisible);
                    Assert.Equal("转发到 AI", vm.CaptureCaption);
                    Assert.Equal(new Rect(0, 0, 64, 56), button.Bounds);
                    var stack = Assert.IsType<StackPanel>(button.Content);
                    var icon = Assert.IsType<Avalonia.Controls.Shapes.Path>(stack.Children[0]);
                    var label = Assert.IsType<TextBlock>(stack.Children[1]);
                    Assert.NotNull(icon.Data);
                    Assert.True(icon.Bounds.Height > 0 && icon.Bounds.Bottom < label.Bounds.Top);
                    Assert.Equal("转发到 AI", label.Text);
                    var forward = icon.Data;
                    button.Classes.Set("capturing", true);
                    vm.CaptureCaption = "取消 12";
                    Assert.Equal("取消 12", label.Text);
                    Assert.NotSame(forward, icon.Data);
                    VerifyMultiplePictures(vm);
                }
                finally { window.Close(); owner.Close(); }
                completion.SetResult();
            }
            catch (Exception error) { completion.SetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    /// <summary>在同一个 Avalonia 测试线程核对图文导入后保留了首尾两张不同的图片。</summary>
    /// <param name="vm">只连接模拟桌面的预览模型。</param>
    private static void VerifyMultiplePictures(MainViewModel vm)
    {
        using var bitmap = new SKBitmap(4, 3);
        bitmap.Erase(SKColors.Red);
        using var first = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        bitmap.Erase(SKColors.Blue);
        using var last = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var batch = WeChatAttachments.Build(
            "甲\n2026年1月1日 12:01\n[图片]\n\n乙\n2026年1月1日 12:02\n文字\n\n甲\n2026年1月1日 12:03\n[图片]",
            [first.ToArray(), last.ToArray()], []);
        Assert.NotNull(batch);
        vm.FromToolbarAsync(0, batch).GetAwaiter().GetResult();
        Assert.Equal(2, vm.Pictures.Count);
        Assert.Equal(first.ToArray(), vm.Pictures[0].Bytes);
        Assert.Equal(last.ToArray(), vm.Pictures[1].Bytes);
        Assert.Contains("附图 2 张", vm.Status);
    }
}
#endif
