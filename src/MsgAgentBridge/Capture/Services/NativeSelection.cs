using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Interop.UIAutomationClient;
using MsgAgentBridge.Capture.Models;

namespace MsgAgentBridge.Capture.Services;

/// <summary>按选区事件和聊天区命中位置寻找多选容器。仅请求系统明确返回的已选项，支持离屏行。</summary>
[SupportedOSPlatform("windows")]
internal static class NativeSelection
{
    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromEvent(nint hwnd, uint objectId, uint childId,
        [MarshalAs(UnmanagedType.Interface)] out IAccessible value, [MarshalAs(UnmanagedType.Struct)] out object child);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromPoint(tagPOINT point,
        [MarshalAs(UnmanagedType.Interface)] out IAccessible value, [MarshalAs(UnmanagedType.Struct)] out object child);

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
        IUIAutomation ui = new CUIAutomation();
        int process = ui.ElementFromHandle(client.Handle).CurrentProcessId;
        var point = new tagPOINT
        {
            x = bar.X + 3 * bar.Pitch,
            y = client.Top + (bar.Y - client.Top) / 2
        };
        foreach (var method in new[] { 0, 1, 2 })
        {
            token.ThrowIfCancellationRequested();
            if (WindowsSelection.Foreground() != client) return null;
            try
            {
                IUIAutomationElement? element = null;
                if (method == 0 && last.Handle != 0 &&
                    AccessibleObjectFromEvent(last.Handle, unchecked((uint)last.Object), unchecked((uint)last.Child),
                        out var source, out var child) == 0 && child is int id)
                    element = ui.ElementFromIAccessible(source, id);
                if (method == 1 && AccessibleObjectFromPoint(point, out var hit, out var item) == 0 && item is int childId)
                    element = ui.ElementFromIAccessible(hit, childId);
                if (method == 2) element = ui.ElementFromPoint(point);
                for (int depth = 0; element != null && depth < 9; depth++)
                {
                    if (element.CurrentProcessId != process) break;
                    var rect = element.CurrentBoundingRectangle;
                    if (IsMessageList(element.CurrentControlType, rect, client, bar))
                    {
                        var result = ReadRows(ui, element, process, token);
                        if (result != null && WindowsSelection.Foreground() == client)
                        {
                            CaptureTrace.Step("uia", "hit", $"rows={result.SelectedCount} method={method}");
                            return result;
                        }
                        break;
                    }
                    element = ui.ControlViewWalker.GetParentElement(element);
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

    /// <summary>有些多选列表只给行提供勾选模式，常规列表选区仍指向焦点行。只查询直接子行中明确勾选的项目。</summary>
    internal static ImportBatch? ReadRows(IUIAutomation ui, IUIAutomationElement list, int process, CancellationToken token)
    {
        var rowTypes = ui.CreateOrCondition(
            ui.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_ControlTypeIds.UIA_CheckBoxControlTypeId),
            ui.CreateOrCondition(
                ui.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_ControlTypeIds.UIA_ListItemControlTypeId),
                ui.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_ControlTypeIds.UIA_DataItemControlTypeId)));
        var toggleRows = ui.CreateAndCondition(rowTypes,
            ui.CreatePropertyCondition(UIA_PropertyIds.UIA_IsTogglePatternAvailablePropertyId, true));
        if (list.FindFirst(TreeScope.TreeScope_Children, toggleRows) == null)
            return SelectedText(ui, list, process, token);
        var checkedRows = ui.CreateAndCondition(rowTypes,
            ui.CreatePropertyCondition(UIA_PropertyIds.UIA_ToggleToggleStatePropertyId, (int)ToggleState.ToggleState_On));
        var rows = list.FindAll(TreeScope.TreeScope_Children, checkedRows);
        if (rows.Length is < 1 or > 500)
        {
            CaptureTrace.Step("uia", "miss", $"checked-rows={rows.Length}");
            return null;
        }
        var names = new List<string>();
        var ids = new HashSet<string>();
        for (int i = 0; i < rows.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows.GetElement(i);
            if (row.CurrentProcessId != process ||
                row.GetCurrentPattern(UIA_PatternIds.UIA_TogglePatternId) is not IUIAutomationTogglePattern toggle ||
                toggle.CurrentToggleState != ToggleState.ToggleState_On ||
                ui.CompareElements(ui.ControlViewWalker.GetParentElement(row), list) == 0)
            {
                CaptureTrace.Step("uia", "miss", "row-not-toggled");
                return null;
            }
            var id = row.GetRuntimeId();
            if (id == null || id.Length == 0 || !ids.Add(string.Join(".", id)))
            {
                CaptureTrace.Step("uia", "miss", "row-id-missing");
                return null;
            }
            var name = row.CurrentName?.Trim();
            if (string.IsNullOrWhiteSpace(name) || name is "[图片]" or "[文件]" or "[视频]")
            {
                // 行没有可读名称时，说明该客户端不通过 UIA 暴露正文，只能靠复制或本机识别。
                CaptureTrace.Step("uia", "miss", string.IsNullOrWhiteSpace(name) ? "row-name-empty" : "row-attachment");
                return null;
            }
            names.Add(name);
        }
        var again = list.FindAll(TreeScope.TreeScope_Children, checkedRows);
        if (again.Length != rows.Length)
        {
            CaptureTrace.Step("uia", "miss", "row-set-changed");
            return null;
        }
        for (int i = 0; i < rows.Length; i++)
            if (ui.CompareElements(again.GetElement(i), rows.GetElement(i)) == 0) return null;
        return new(string.Join(Environment.NewLine, names), []) { NativeSelection = true, SelectedCount = names.Count };
    }

    /// <summary>排除左侧会话、右侧群成员、顶部导航和工具栏等非消息区域。</summary>
    internal static bool IsMessageList(int type, tagRECT bounds, ChatWindow client, Toolbar bar)
    {
        if (type != UIA_ControlTypeIds.UIA_ListControlTypeId && type != UIA_ControlTypeIds.UIA_DataGridControlTypeId)
            return false;
        double center = bar.X + (client.Work ? 4.15 : 3.17) * bar.Pitch;
        return bounds.top >= client.Top && bounds.bottom <= bar.Y && bounds.bottom >= bar.Y - 3 * bar.Pitch &&
            bounds.bottom - bounds.top > 1.5 * bar.Pitch && bounds.left >= client.Left && bounds.right <= client.Left + client.Width &&
            bounds.left < center - bar.Pitch && bounds.right > center + bar.Pitch &&
            Math.Abs((bounds.left + bounds.right) / 2d - center) <= 0.6 * bar.Pitch;
    }

    /// <summary>仅接受支持多选的 UIA 容器或 MSAA 多选列表，二次核对返回顺序和行身份。</summary>
    internal static ImportBatch? SelectedText(IUIAutomation ui, IUIAutomationElement list, int process, CancellationToken token)
    {
        Func<IUIAutomationElementArray?> query;
        if (list.GetCurrentPattern(UIA_PatternIds.UIA_SelectionPatternId) is IUIAutomationSelectionPattern selection &&
            selection.CurrentCanSelectMultiple != 0)
        {
            // 某些原生列表的 GetCurrentSelection 仅返回焦点行。让系统按已选状态过滤，
            // 仅当返回集合包含全部原生选区时，才采用数量更多的结果。
            var selectedOnly = ui.CreatePropertyCondition(UIA_PropertyIds.UIA_SelectionItemIsSelectedPropertyId, true);
            query = () =>
            {
                var group = selection.GetCurrentSelection();
                var filtered = list.FindAll(TreeScope.TreeScope_Children, selectedOnly);
                if (filtered.Length > 500 || group?.Length > 500) return null;
                if (group == null || group.Length == 0) return filtered;
                if (filtered.Length == 0) return group;
                var larger = group.Length >= filtered.Length ? group : filtered;
                var smaller = group.Length >= filtered.Length ? filtered : group;
                var keys = Enumerable.Range(0, larger.Length)
                    .Select(i => string.Join(".", larger.GetElement(i).GetRuntimeId())).ToHashSet();
                for (int i = 0; i < smaller.Length; i++)
                {
                    if (!keys.Contains(string.Join(".", smaller.GetElement(i).GetRuntimeId()))) return null;
                }
                return larger;
            };
        }
        else if (list.GetCurrentPattern(UIA_PatternIds.UIA_LegacyIAccessiblePatternId) is IUIAutomationLegacyIAccessiblePattern legacy &&
            (legacy.CurrentState & 0x03000000) != 0) query = legacy.GetCurrentSelection;
        else
        {
            CaptureTrace.Step("uia", "miss", "no-selection-pattern");
            return null;
        }

        var rows = query();
        if (rows == null || rows.Length is < 1 or > 500)
        {
            CaptureTrace.Step("uia", "miss", $"selection-rows={rows?.Length ?? -1}");
            return null;
        }
        var confirmed = new List<IUIAutomationElement>();
        var lines = new List<string>();
        var identities = new HashSet<string>();
        for (int i = 0; i < rows.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows.GetElement(i);
            int type = row.CurrentControlType;
            if (row.CurrentProcessId != process ||
                (type != UIA_ControlTypeIds.UIA_ListItemControlTypeId && type != UIA_ControlTypeIds.UIA_DataItemControlTypeId))
                return null;
            if (row.GetCurrentPattern(UIA_PatternIds.UIA_SelectionItemPatternId) is IUIAutomationSelectionItemPattern selected)
            {
                if (selected.CurrentIsSelected == 0 || ui.CompareElements(selected.CurrentSelectionContainer, list) == 0) return null;
            }
            else if (row.GetCurrentPattern(UIA_PatternIds.UIA_LegacyIAccessiblePatternId) is not IUIAutomationLegacyIAccessiblePattern item ||
                (item.CurrentState & 3) != 2 || ui.CompareElements(ui.ControlViewWalker.GetParentElement(row), list) == 0)
                return null;
            var id = row.GetRuntimeId();
            if (id == null || id.Length == 0 || !identities.Add(string.Join(".", id))) return null;
            confirmed.Add(row);
        }
        foreach (var row in confirmed)
        {
            token.ThrowIfCancellationRequested();
            var text = row.CurrentName?.Trim();
            if (string.IsNullOrWhiteSpace(text) || text is "[图片]" or "[视频]" or "[文件]") return null;
            lines.Add(text);
        }
        var again = query();
        if (again == null || again.Length != confirmed.Count) return null;
        for (int i = 0; i < confirmed.Count; i++)
            if (ui.CompareElements(confirmed[i], again.GetElement(i)) == 0) return null;
        return new(string.Join(Environment.NewLine, lines), []) { SelectedCount = lines.Count, NativeSelection = true };
    }
}
