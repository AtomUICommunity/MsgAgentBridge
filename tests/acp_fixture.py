"""无网络、无凭据的 ACP v1 协议替身，模拟翻页、越界、拒绝权限与终态。"""
import json
from pathlib import Path
import sys

root, mode = sys.argv[1:]
session = None


def send(payload):
    print(json.dumps({"jsonrpc": "2.0", **payload}), flush=True)


for message in sys.stdin:
    request = json.loads(message)
    args = request["params"]
    method = request["method"]
    if method == "initialize":
        assert args["protocolVersion"] == 1 and args["clientCapabilities"] == {}
        caps = {} if mode == "basic" else {"loadSession": True, "promptCapabilities": {"image": True},
                                           "sessionCapabilities": {"list": {}}}
        if mode == "workbuddy":
            print("  WorkBuddy HTTP Server", flush=True)
            del caps["sessionCapabilities"]
        result = {"protocolVersion": 1, "agentCapabilities": caps}
    elif method == "session/list":
        assert mode != "basic"
        if not args.get("cursor"):
            result = {"sessions": [{"sessionId": "wrong", "cwd": str(Path(root) / "foreign")}],
                      "nextCursor": "second"}
        else:
            assert args["cursor"] == "second"
            result = {"sessions": [{"sessionId": "right", "cwd": root, "title": "Mock"}]}
    elif method in ("session/load", "session/new"):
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
        if mode != "basic":
            assert args["prompt"][1]["type"] == "image"
        send({"method": "session/update", "params": {"sessionId": session}})
        send({"method": "session/request_permission", "id": 992, "params": {"sessionId": session}})
        denial = json.loads(sys.stdin.readline())
        assert denial["id"] == 992 and denial["result"]["outcome"]["outcome"] == "cancelled"
        result = {"stopReason": "cancelled" if mode == "cancel" else "end_turn"}
    else:
        raise ValueError(method)
    send({"id": request["id"], "result": result})
