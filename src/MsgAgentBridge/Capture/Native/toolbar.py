"""按 AT-SPI 角色定位活动微信窗口内的转发按钮组，不进入聊天列表。"""
import pyatspi as at


def locate(parent, depth=0):
    if depth > 8:
        return
    buttons = {}
    groups = []
    for child in parent:
        role = child.getRole()
        if role == at.ROLE_PUSH_BUTTON and child.getState().contains(at.STATE_SHOWING):
            if child.name in ("逐条转发", "合并转发"):
                buttons[child.name] = child.queryComponent().getExtents(at.DESKTOP_COORDS)
        elif role in (at.ROLE_PANEL, at.ROLE_TOOL_BAR, at.ROLE_FILLER, at.ROLE_ROOT_PANE,
                      at.ROLE_LAYERED_PANE, at.ROLE_SPLIT_PANE):
            groups.append(child)
    if len(buttons) == 2:
        first, second = buttons["逐条转发"], buttons["合并转发"]
        if first.width > 0 and first.height > 0 and second.x > first.x and abs(first.y - second.y) <= 20:
            return first.x - first.width // 4, first.y + first.height // 2
    for group in groups:
        match = locate(group, depth + 1)
        if match:
            return match


for app in at.Registry.getDesktop(0):
    if app.name.lower() in ("wechat", "weixin", "wxwork", "wecom", "微信", "企业微信"):
        for window in app:
            if window.getState().contains(at.STATE_ACTIVE):
                anchor = locate(window)
                if anchor:
                    print(*anchor, sep=",")
                    raise SystemExit
