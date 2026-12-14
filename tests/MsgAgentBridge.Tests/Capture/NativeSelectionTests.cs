#if WINDOWS
using System.Runtime.InteropServices;
using Interop.UIAutomationClient;
using MsgAgentBridge.Capture.Services;
using Xunit;
using Forms = System.Windows.Forms;

namespace MsgAgentBridge.Tests.Capture;

/// <summary>用独立的模拟列表核验进程外事件、离屏选中行及未选行隔离，不需要真实聊天窗口。</summary>
public sealed class NativeSelectionTests
{
    [DllImport("user32.dll")]
    private static extern void NotifyWinEvent(uint kind, nint hwnd, int objectId, int childId);

    /// <summary>一个只可显示几行的原生列表中有 45 条模拟记录。选中其中 30 条，验证没有滚动、没有读取未选项。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeListReturnsOnlyTheThirtySelectedRows(bool checkBoxes)
    {
        var ready = new TaskCompletionSource<(nint Handle, int Revision)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var completed = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            try
            {
                using var window = new Forms.Form { Opacity = 0, ShowInTaskbar = false, Height = 150, Width = 540 };
                using Forms.ListBox list = checkBoxes ? new Forms.CheckedListBox() :
                    new Forms.ListBox { SelectionMode = Forms.SelectionMode.MultiSimple };
                list.Dock = Forms.DockStyle.Fill;
                window.Controls.Add(list);
                for (int i = 1; i <= 45; i++) list.Items.Add($"模拟行{i}");
                window.Show();
                using var hook = new SelectionEventHook(window.Handle);
                for (int i = 1; i <= 45; i++)
                {
                    if (i % 3 == 0) continue;
                    if (list is Forms.CheckedListBox boxes) boxes.SetItemChecked(i - 1, true);
                    else list.SetSelected(i - 1, true);
                }
                list.TopIndex = 0;
                int count = list is Forms.CheckedListBox marked ? marked.CheckedIndices.Count : list.SelectedIndices.Count;
                if (count != 30) throw new InvalidOperationException($"selected={count}");
                NotifyWinEvent(0x8009, list.Handle, -4, 0);
                var time = System.Diagnostics.Stopwatch.StartNew();
                while (!completed.IsSet && time.Elapsed < TimeSpan.FromSeconds(15))
                {
                    Forms.Application.DoEvents();
                    if (hook.Revision > 0 || time.ElapsedMilliseconds > 2000) ready.TrySetResult((list.Handle, hook.Revision));
                    Thread.Sleep(1);
                }
            }
            catch (Exception error) { ready.TrySetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            var (handle, revision) = await ready.Task.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.True(revision > 0);
            IUIAutomation ui = new CUIAutomation();
            var list = ui.ElementFromHandle(handle);
            Assert.Equal(UIA_ControlTypeIds.UIA_ListControlTypeId, list.CurrentControlType);
            var result = NativeSelection.ReadRows(ui, list, Environment.ProcessId, default);
            Assert.NotNull(result);
            Assert.True(result.NativeSelection);
            Assert.Equal(30, result.SelectedCount);
            Assert.Equal(Enumerable.Range(1,45).Where(i => i % 3 != 0).Select(i => $"模拟行{i}"), result.Text.Split(Environment.NewLine));
        }
        finally
        {
            completed.Set();
            thread.Join(2000);
        }
    }
}
#endif
