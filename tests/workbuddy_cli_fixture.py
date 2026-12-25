"""模拟独立 CodeBuddy 单轮输入、启动与完成事件。只接受测试创建的目录。"""
import base64
import json
import os
from pathlib import Path
import sys
import time

mode, root, session, *args = sys.argv[1:]
if "--acp" in args:
    # 登录检测只接受两条只读请求，严禁通过建立对话或模型调用猜测账号状态。
    assert os.environ["CODEBUDDY_CONFIG_DIR"] == root
    assert "-p" not in args and "--resume" not in args
    assert args[args.index("--tools") + 1] == ""
    for method in ("initialize", "_codebuddy.ai/getUserInfo"):
        req = json.loads(sys.stdin.buffer.readline())
        assert req["method"] == method
        if method == "initialize":
            result = {"protocolVersion": 1, "agentCapabilities": {}}
        elif mode == "broken":
            sys.exit(2)
        elif mode == "signed-out":
            result = {}
        else:
            result = {"userInfo": {"userId": "PRIVATE"}}
        print(json.dumps({"jsonrpc": "2.0", "id": req["id"], "result": result}), flush=True)
    sys.exit(0)

assert Path.cwd() == Path(root)
assert os.environ["CODEBUDDY_CONFIG_DIR"] == root
if mode.startswith("new-"):
    import uuid
    assert "--resume" not in args
    session = args[args.index("--session-id") + 1]
    assert str(uuid.UUID(session)) == session
else:
    assert "--session-id" not in args
    assert args[args.index("--resume") + 1] == session
assert "--resume-create-missing" not in args and "--dangerously-skip-permissions" not in args
assert "-p" in args and "--verbose" in args and "--include-partial-messages" in args
for key in ("--input-format", "--output-format"):
    assert args[args.index(key) + 1] == "stream-json"

with Path(root, "started").open("a") as log:
    log.write("1\n")


def emit(kind, **fields):
    print(json.dumps(dict(type=kind, session_id=session, **fields)), flush=True)


if mode == "blocked":
    emit("system", subtype="init")
    time.sleep(30)
    sys.exit(1)

payload = json.loads(sys.stdin.buffer.read().decode("utf-8"))
assert payload["type"] == "user" and payload["message"]["role"] == "user"
blocks = payload["message"]["content"]
assert "样例" in blocks[0]["text"] and "整理" in blocks[0]["text"]
if mode == "image":
    assert [base64.b64decode(block["source"]["data"]) for block in blocks[1:]] == [b"first", b"second"]
    assert all(b["type"] == "image" and b["source"]["media_type"] == "image/png" for b in blocks[1:])
if mode.startswith("new-") and mode != "new-missing":
    dest = Path(root, "projects", "demo", session + ".jsonl")
    with dest.open("x", encoding="utf-8") as transcript:
        # 大图或长文本位于标识之前，只有完整解析首行才能核实目录。
        transcript.write(json.dumps(dict(content="x" * 130000, sessionId=session,
                                         cwd=root if mode != "new-wrong" else str(Path(root).parent))) + "\n")
if mode in ("mismatch", "new-mismatch"):
    session = "another-session"
emit("system", subtype="init")
if mode in ("new-long", "new-stop"):
    emit("stream_event", event={"type": "content_block_delta", "delta": {"type": "text_delta", "text": "PRIVATE"}})
    deadline = time.monotonic() + 20
    while not Path(root, "allow-finish").exists():
        if time.monotonic() > deadline:
            sys.exit(3)
        time.sleep(0.05)
if mode == "auth":
    emit("assistant", message={"content": "Authentication required. Please use /login. PRIVATE"})
    emit("result", subtype="error_during_execution", is_error=True)
elif mode == "partial":
    emit("assistant", message={"content": "PRIVATE"})
elif mode == "pending":
    time.sleep(30)
else:
    emit("result", subtype="success", is_error=False, result="PRIVATE")
    if mode == "exit":
        sys.exit(1)
