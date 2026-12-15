using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;
using Windows.Win32.System.Variant;
using Windows.Win32.UI.Accessibility;
using static Windows.Win32.UI.Accessibility.UIA_PROPERTY_ID;

namespace MsgAgentBridge.Capture.Services;

/// <summary>一次同步查询独占 COM 单元和原生接口，禁止跨线程传递指针。所有接口调用使用 CsWin32 生成的虚表。</summary>
[SupportedOSPlatform("windows10.0.19041")]
internal sealed unsafe class AutomationSession : IDisposable
{
    private readonly List<nint> references = [];
    private bool initialized;

    /// <summary>本次查询使用的原生 UI Automation 客户端。</summary>
    internal IUIAutomation* Client { get; }

    /// <summary>在调用线程创建 UIA 实例。已有 STA 的线程沿用原单元，不替其他调用方反初始化。</summary>
    internal AutomationSession()
    {
        var result = PInvoke.CoInitializeEx(COINIT.COINIT_MULTITHREADED);
        if (result.Value != unchecked((int)0x80010106)) // RPC_E_CHANGED_MODE
        {
            result.ThrowOnFailure();
            initialized = true;
        }
        try
        {
            Guid clsid = new("ff48dba4-60ef-4201-aa87-54103eef594e");
            Guid iid = IUIAutomation.IID_Guid;
            void* client;
            PInvoke.CoCreateInstance(&clsid, null, CLSCTX.CLSCTX_INPROC_SERVER, &iid, &client).ThrowOnFailure();
            Client = Own((IUIAutomation*)client);
        }
        catch { Dispose(); throw; }
    }

    /// <summary>接收一个新返回的 COM 引用。每次成功调用分别释放，即使指针地址与其他调用相同。</summary>
    /// <param name="value">原生 API 返回的接口。</param>
    /// <param name="optional">查找结果允许为空，后续解引用前必须检查。</param>
    internal T* Own<T>(T* value, bool optional = false) where T : unmanaged
    {
        if (value != null) references.Add((nint)value);
        else if (!optional) throw new COMException("辅助功能控件已失效。");
        return value;
    }

    /// <summary>获取直接父级，树根或窗口销毁时允许没有父级。</summary>
    internal IUIAutomationElement* Parent(IUIAutomationElement* element) =>
        Own(Own(Client->ControlViewWalker)->GetParentElement(element), true);

    /// <summary>判断调用时的直接父控件是否仍为之前已确认的消息列表。</summary>
    internal bool IsChild(IUIAutomationElement* element, IUIAutomationElement* list)
    {
        var parent = Parent(element);
        return parent != null && Client->CompareElements(parent, list);
    }

    /// <summary>使用显示名称精确匹配工具栏。条件对象在创建时复制字符串。</summary>
    internal IUIAutomationCondition* Named(string name)
    {
        VARIANT value = default;
        value.vt = VARENUM.VT_BSTR;
        value.bstrVal = (BSTR)Marshal.StringToBSTR(name);
        try { return Own(Client->CreatePropertyCondition(UIA_NamePropertyId, value)); }
        finally { PInvoke.VariantClear(ref value); }
    }

    /// <summary>为控件类型和勾选值建立原生整数筛选条件。</summary>
    internal IUIAutomationCondition* Equal(UIA_PROPERTY_ID property, int expected)
    {
        VARIANT value = default;
        value.vt = VARENUM.VT_I4;
        value.lVal = expected;
        return Own(Client->CreatePropertyCondition(property, value));
    }

    /// <summary>仅在系统明确报告布尔属性为真时接受该控件。</summary>
    internal IUIAutomationCondition* Enabled(UIA_PROPERTY_ID property)
    {
        VARIANT value = default;
        value.vt = VARENUM.VT_BOOL;
        value.boolVal = true;
        return Own(Client->CreatePropertyCondition(property, value));
    }

    /// <summary>绑定控件类型筛选，避免使用运行时对象封送。</summary>
    internal IUIAutomationCondition* Type(UIA_CONTROLTYPE_ID type) => Equal(UIA_ControlTypePropertyId, (int)type);

    /// <summary>按调用者指定的接口 IID 请求控件模式，未实现时允许使用备用模式。</summary>
    internal T* Pattern<T>(IUIAutomationElement* element, UIA_PATTERN_ID pattern) where T : unmanaged, IComIID
    {
        var iid = T.Guid;
        try { return Own((T*)element->GetCurrentPatternAs(pattern, &iid), true); }
        catch (COMException e) when (e.HResult is unchecked((int)0x80004002) or unchecked((int)0x80040204)) { return null; }
        catch (InvalidCastException) { return null; }
    }

    /// <summary>从已核实的原生事件或点击区域取得 MSAA 子标识。只接受明确的整数子号。</summary>
    internal IUIAutomationElement* Accessible(Point point, (nint Handle, int Object, int Child)? source)
    {
        IAccessible* hit = null;
        VARIANT child = default;
        try
        {
            var status = source is { } last
                ? PInvoke.AccessibleObjectFromEvent((HWND)last.Handle, (uint)last.Object, (uint)last.Child, &hit, &child)
                : PInvoke.AccessibleObjectFromPoint(point, &hit, &child);
            if (status.Value != 0 || hit == null || child.vt != VARENUM.VT_I4) return null;
            return Own(Client->ElementFromIAccessible(hit, child.lVal), true);
        }
        finally
        {
            PInvoke.VariantClear(ref child);
            if (hit != null) hit->Release();
        }
    }

    /// <summary>仅在验证选中状态后调用，取出文本后立即释放原生 BSTR。</summary>
    internal static string? Name(IUIAutomationElement* row)
    {
        var text = row->CurrentName;
        try { return text.ToString()?.Trim(); }
        finally { PInvoke.SysFreeString(text); }
    }

    /// <summary>将一维整型运行时标识转成短期去重键；不可信的数组不参与匹配。</summary>
    internal static string Identity(IUIAutomationElement* row)
    {
        var array = row->GetRuntimeId();
        if (array == null) throw new COMException("没有可用的控件标识。");
        try
        {
            if (array->cDims != 1 || array->cbElements != sizeof(int))
                throw new COMException("无法确认控件标识类型。");
            PInvoke.SafeArrayGetLBound(array, 1, out int lower).ThrowOnFailure();
            PInvoke.SafeArrayGetUBound(array, 1, out int upper).ThrowOnFailure();
            long count = (long)upper - lower + 1;
            if (count is < 1 or > 256) throw new COMException("无法确认控件标识长度。");
            PInvoke.SafeArrayAccessData(array, out void* data).ThrowOnFailure();
            try { return string.Join(".", new ReadOnlySpan<int>(data, (int)count).ToArray()); }
            finally { PInvoke.SafeArrayUnaccessData(array); }
        }
        finally { PInvoke.SafeArrayDestroy(array); }
    }

    /// <summary>在本次查询所在的线程上按获取顺序逆序释放所有接口和单元。</summary>
    public void Dispose()
    {
        for (int i = references.Count - 1; i >= 0; i--) ((IUnknown*)references[i])->Release();
        references.Clear();
        if (initialized) PInvoke.CoUninitialize();
        initialized = false;
    }
}
