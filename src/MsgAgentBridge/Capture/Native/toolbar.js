// 只进入可布局的 AX 容器，跳过消息滚动区、列表和输入控件。
function locate(container, depth) {
    if (depth > 8) return "";
    const groups = [], pair = {};
    for (const child of container.uiElements()) {
        const role = child.role();
        if (role === "AXButton") {
            const name = child.name() || child.description();
            if (name === "逐条转发" || name === "合并转发") pair[name] = child;
        } else if (["AXGroup", "AXToolbar", "AXSplitGroup"].includes(role)) groups.push(child);
    }
    if (pair["逐条转发"] && pair["合并转发"]) {
        const a = pair["逐条转发"], b = pair["合并转发"];
        if (a.size()[0] <= 0 || a.size()[1] <= 0 || b.position()[0] <= a.position()[0] ||
            Math.abs(a.position()[1] - b.position()[1]) > 20) return "";
        return Math.round(a.position()[0] - a.size()[0] / 4) +
            "," + Math.round(a.position()[1] + a.size()[1] / 2);
    }
    for (const group of groups) {
        const result = locate(group, depth + 1);
        if (result) return result;
    }
    return "";
}
function run() {
    const active = Application("System Events").applicationProcesses.whose({frontmost:true})();
    if (!active.length || !["com.tencent.xinWeChat","com.tencent.WeWorkMac","com.tencent.WeWork"].includes(active[0].bundleIdentifier())) return "";
    return locate(active[0].windows[0], 0);
}
