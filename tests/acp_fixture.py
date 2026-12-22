"""无网络、无凭据的 ACP v1 协议替身，模拟翻页、越界、拒绝权限与终态。"""
import json
from pathlib import Path
import sys
import time

root, mode = sys.argv[1:]
session = None
desktop = mode.startswith("workbuddy")
if desktop and mode not in ("workbuddy-quiet", "workbuddy-text"):
    print("  WorkBuddy HTTP Server", flush=True)


def send(payload):
    print(json.dumps({"jsonrpc": "2.0", **payload}), flush=True)


for message in sys.stdin:
    request = json.loads(message)
    args = request["params"]
    method = request["method"]
    if mode == "workbuddy-stall-" + method:
        # 只发无关回包，不能推进状态或延长握手与建会期限。
        send({"id": "0" + str(request["id"]), "result": {}})
        send({"method": "session/update", "params": {"sessionId": "other"}})
        time.sleep(30)
        break
    if method == "initialize":
        assert args["protocolVersion"] == 1 and args["clientCapabilities"] == {}
        caps = {} if mode == "basic" else {"loadSession": True, "promptCapabilities": {"image": True},
                                           "sessionCapabilities": {"list": {}}}
        if desktop:
            del caps["sessionCapabilities"]
        result = {"protocolVersion": 1, "agentCapabilities": caps}
    elif method == "session/list":
        assert mode != "basic" and not desktop
        if not args.get("cursor"):
            result = {"sessions": [{"sessionId": "wrong", "cwd": str(Path(root) / "foreign")}],
                      "nextCursor": "second"}
        else:
            assert args["cursor"] == "second"
            result = {"sessions": [{"sessionId": "right", "cwd": root, "title": "Mock"}]}
    elif method in ("session/load", "session/new"):
        assert session is None
        assert args["cwd"] == root and args["mcpServers"] == []
        assert str(Path.cwd()).lower() == root.lower()
        if method == "session/load":
            assert args["sessionId"] == "right" and mode != "basic"
            session = "right"
            result = {}
        else:
            session = "created"
            result = {"sessionId": session}
    elif method == "session/prompt":
        assert args["sessionId"] == session
        assert "quotedChat" in args["prompt"][0]["text"]
        if mode == "workbuddy-pending":
            send({"method": "session/update", "params": {"sessionId": session}})
            time.sleep(30)
            break
        if mode == "workbuddy-text":
            assert len(args["prompt"]) == 1
            quoted = json.loads(args["prompt"][0]["text"].splitlines()[-1])
            assert quoted["quotedChat"] == "text-" + session
        elif mode != "basic":
            assert args["prompt"][1]["type"] == "image"
        send({"method": "session/update", "params": {"sessionId": session}})
        send({"method": "session/request_permission", "id": 992, "params": {"sessionId": session}})
        denial = json.loads(sys.stdin.readline())
        assert denial["id"] == 992 and denial["result"]["outcome"]["outcome"] == "cancelled"
        result = {"stopReason": "cancelled" if mode == "cancel" else "end_turn"}
    else:
        raise ValueError(method)
    if mode == "workbuddy":
        send({"id": "0" + str(request["id"]), "error": {"code": -32600}})
        send({"id": str(request["id"]), "result": result})
        if method == "initialize":
            print("  Server ready", flush=True)
    else:
        send({"id": request["id"], "result": result})
    if mode == "workbuddy-block-write" and method == "session/new":
        # 完成建会后不再读取标准输入，模拟图片写满管道。
        time.sleep(30)
        break
