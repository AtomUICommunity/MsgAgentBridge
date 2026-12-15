using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Drawing;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;
using static Windows.Win32.UI.Accessibility.UIA_CONTROLTYPE_ID;
using static Windows.Win32.UI.Accessibility.UIA_PATTERN_ID;
using static Windows.Win32.UI.Accessibility.UIA_PROPERTY_ID;
using MsgAgentBridge.Capture.Models;

namespace MsgAgentBridge.Capture.Services;

/// <summary>按选区事件和聊天区命中位置寻找多选容器。仅请求系统明确返回的已选项，支持离屏行。</summary>
[SupportedOSPlatform("windows10.0.19041")]
internal static unsafe class NativeSelection
{
    /// <summary>只在点击后使用上一次事件；若客户端不派发事件，则尝试从消息区域命中控件向上定位。</summary>
    /// <param name="client">当前前台窗口。</param>
    /// <param name="bar">复核过的原生工具栏位置。</param>
    /// <param name="last">选区事件携带的源标识。</param>
    /// <param name="token">取消信号。</param>
    /// <returns>全部选中项均可验证时才交付；含未知行、非文本附件或来源不明时放弃此路径。</returns>
    internal static ImportBatch? TryRead(ChatWindow client, Toolbar bar, (nint Handle, int Object, int Child) last,
        CancellationToken token)
    {
        if (bar.Handle != client.Handle || bar.Pitch <= 0 || WindowsSelection.Foreground() != client)
        {
            CaptureTrace.Step("uia", "miss", "toolbar-mismatch");
            return null;
        }
        using var session = new AutomationSession();
        int process = session.Own(session.Client->ElementFromHandle((HWND)client.Handle))->CurrentProcessId;
        var point = new Point(bar.X + 3 * bar.Pitch, client.Top + (bar.Y - client.Top) / 2);
        for (int method = 0; method < 3; method++)
        {
            token.ThrowIfCancellationRequested();
            if (WindowsSelection.Foreground() != client) return null;
            try
            {
                IUIAutomationElement* element = method switch
                {
                    0 => last.Handle == 0 ? null : session.Accessible(point, last),
                    1 => session.Accessible(point, null),
                    _ => session.Own(session.Client->ElementFromPoint(point), true)
                };
                for (int depth = 0; element != null && depth < 9; depth++)
                {
                    if (element->CurrentProcessId != process) break;
                    if (IsMessageList(element->CurrentControlType, element->CurrentBoundingRectangle, client, bar))
                    {
                        var result = ReadRows(session, element, process, token);
                        if (result != null && WindowsSelection.Foreground() == client)
                        {
                            CaptureTrace.Step("uia", "hit", $"rows={result.SelectedCount} method={method}");
                            return result;
                        }
                        break;
                    }
                    element = session.Parent(element);
                }
            }
            catch (COMException) { /* 客户端可能只实现某一种无障碍接口。 */ }
            catch (InvalidCastException) { /* 不将缺失的模式视为选中。 */ }
            catch (ArgumentException) { /* 自绘控件可能没有可转换的 UIA 子对象。继续尝试直接命中。 */ }
            catch (NotSupportedException) { /* 仅当前访问方式不可用，不中断后续查询。 */ }
        }
        CaptureTrace.Step("uia", "miss", "no-message-list");
        return null;
    }

    /// <summary>按指定的原生列表句柄读取已勾选行。调用方负责确认列表归属，测试使用隔离的模拟列表。</summary>
    internal static ImportBatch? ReadRows(nint handle, int process, CancellationToken token)
    {
        using var session = new AutomationSession();
        var list = session.Own(session.Client->ElementFromHandle((HWND)handle));
        if (list->CurrentProcessId != process || list->CurrentControlType != UIA_ListControlTypeId) return null;
        return ReadRows(session, list, process, token);
    }

    /// <summary>优先检查列表是否提供独立勾选模式，防止把键盘焦点或单行高亮当作勾选。</summary>
    private static ImportBatch? ReadRows(AutomationSession session, IUIAutomationElement* list, int process, CancellationToken token)
    {
        var ui = session.Client;
        var items = session.Own(ui->CreateOrCondition(session.Type(UIA_ListItemControlTypeId), session.Type(UIA_DataItemControlTypeId)));
        var types = session.Own(ui->CreateOrCondition(session.Type(UIA_CheckBoxControlTypeId), items));
        var toggles = session.Own(ui->CreateAndCondition(types, session.Enabled(UIA_IsTogglePatternAvailablePropertyId)));
        if (session.Own(list->FindFirst(TreeScope.TreeScope_Children, toggles), true) != null)
        {
            var state = session.Equal(UIA_ToggleToggleStatePropertyId, (int)ToggleState.ToggleState_On);
            var filter = session.Own(ui->CreateAndCondition(types, state));
            return Confirm(session, list, process, token, true,
                () => session.Own(list->FindAll(TreeScope.TreeScope_Children, filter)));
        }

        var selection = session.Pattern<IUIAutomationSelectionPattern>(list, UIA_SelectionPatternId);
        if (selection != null && selection->CurrentCanSelectMultiple)
        {
            var filter = session.Enabled(UIA_SelectionItemIsSelectedPropertyId);
            // 有的控件只报告当前焦点。两个原生结果必须互相包含才能采用较大的集合。
            return Confirm(session, list, process, token, false, () =>
            {
                var group = session.Own(selection->GetCurrentSelection(), true);
                var filtered = session.Own(list->FindAll(TreeScope.TreeScope_Children, filter));
                if (filtered->Length > 500 || group != null && group->Length > 500) return null;
                if (group == null || group->Length == 0) return filtered;
                if (filtered->Length == 0) return group;
                var larger = group->Length >= filtered->Length ? group : filtered;
                var smaller = group->Length >= filtered->Length ? filtered : group;
                var keys = new HashSet<string>();
                for (int i = 0; i < larger->Length; i++)
                    keys.Add(AutomationSession.Identity(session.Own(larger->GetElement(i))));
                for (int i = 0; i < smaller->Length; i++)
                    if (!keys.Contains(AutomationSession.Identity(session.Own(smaller->GetElement(i))))) return null;
                return larger;
            });
        }
        var legacy = session.Pattern<IUIAutomationLegacyIAccessiblePattern>(list, UIA_LegacyIAccessiblePatternId);
        if (legacy == null || (legacy->CurrentState & 0x03000000) == 0) return null;
        return Confirm(session, list, process, token, false, () => session.Own(legacy->GetCurrentSelection(), true));
    }

    /// <summary>仅在同一次同步查询中重新获得选区，所有返回的引用由当前会话持有。</summary>
    private delegate IUIAutomationElementArray* ReadSelection();

    /// <summary>核验每行所属进程、父列表、选中状态和唯一标识后才读取名称，完成后再次核对顺序。</summary>
    private static ImportBatch? Confirm(AutomationSession session, IUIAutomationElement* list, int process,
        CancellationToken token, bool toggled, ReadSelection query)
    {
        var rows = query();
        if (rows == null || rows->Length is < 1 or > 500) return null;
        var confirmed = new IUIAutomationElement*[rows->Length];
        var identities = new HashSet<string>();
        for (int i = 0; i < confirmed.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = session.Own(rows->GetElement(i));
            if (row->CurrentProcessId != process) return null;
            if (toggled)
            {
                var pattern = session.Pattern<IUIAutomationTogglePattern>(row, UIA_TogglePatternId);
                if (pattern == null || pattern->CurrentToggleState != ToggleState.ToggleState_On ||
                    !session.IsChild(row, list)) return null;
            }
            else
            {
                if (row->CurrentControlType is not (UIA_ListItemControlTypeId or UIA_DataItemControlTypeId)) return null;
                var item = session.Pattern<IUIAutomationSelectionItemPattern>(row, UIA_SelectionItemPatternId);
                if (item != null)
                {
                    if (!item->CurrentIsSelected ||
                        !session.Client->CompareElements(session.Own(item->CurrentSelectionContainer), list)) return null;
                }
                else
                {
                    var legacy = session.Pattern<IUIAutomationLegacyIAccessiblePattern>(row, UIA_LegacyIAccessiblePatternId);
                    if (legacy == null || (legacy->CurrentState & 3) != 2 || !session.IsChild(row, list)) return null;
                }
            }
            if (!identities.Add(AutomationSession.Identity(row))) return null;
            confirmed[i] = row;
        }
        var lines = new List<string>();
        foreach (var row in confirmed)
        {
            token.ThrowIfCancellationRequested();
            var text = AutomationSession.Name(row);
            if (string.IsNullOrWhiteSpace(text) || text is "[图片]" or "[视频]" or "[文件]") return null;
            lines.Add(text);
        }
        var again = query();
        if (again == null || again->Length != confirmed.Length) return null;
        for (int i = 0; i < confirmed.Length; i++)
            if (!session.Client->CompareElements(confirmed[i], session.Own(again->GetElement(i)))) return null;
        return new(string.Join(Environment.NewLine, lines), []) { SelectedCount = lines.Count, NativeSelection = true };
    }

    /// <summary>排除左侧会话、右侧群成员、顶部导航和工具栏等非消息区域。</summary>
    internal static bool IsMessageList(UIA_CONTROLTYPE_ID type, RECT bounds, ChatWindow client, Toolbar bar)
    {
        if (type != UIA_ListControlTypeId && type != UIA_DataGridControlTypeId)
            return false;
        double center = bar.X + (client.Work ? 4.15 : 3.17) * bar.Pitch;
        return bounds.top >= client.Top && bounds.bottom <= bar.Y && bounds.bottom >= bar.Y - 3 * bar.Pitch &&
            bounds.bottom - bounds.top > 1.5 * bar.Pitch && bounds.left >= client.Left && bounds.right <= client.Left + client.Width &&
            bounds.left < center - bar.Pitch && bounds.right > center + bar.Pitch &&
            Math.Abs((bounds.left + bounds.right) / 2d - center) <= 0.6 * bar.Pitch;
    }
}
