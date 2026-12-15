"""用独立的 Codex 数据目录和回环 Responses 服务跑两条投递路径。仅使用合成数据。"""
import http.server
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import time

requests = []


class Model(http.server.BaseHTTPRequestHandler):
    def do_POST(self):
        body = self.rfile.read(int(self.headers["Content-Length"]))
        requests.append(body)
        number = str(len(requests))
        # 首次请求不返回回答，直到测试确认已收到回执、提交令牌已取消且同对话防重发有效。
        if len(requests) == 1:
            deadline = time.monotonic() + 35
            while not Path(home, "allow-answer").exists():
                if time.monotonic() > deadline:
                    self.send_error(408, "Submission did not return before completion")
                    return
                time.sleep(0.05)
        if b"bridge-simulated-failure" in body:
            self.send_error(400, "Fixture rejected")
            return
        self.send_response(200)
        self.send_header("Content-Type", "text/event-stream")
        self.end_headers()
        events = [
            ("response.created", {"response": {"id": "r" + number}}),
            ("response.output_item.done", {"item": {
                "id": "m" + number, "type": "message", "role": "assistant",
                "content": [{"type": "output_text", "text": "OK"}]}}),
            ("response.completed", {"response": {"id": "r" + number, "status": "completed"}})
        ]
        for name, data in events:
            payload = json.dumps(dict(type=name, **data))
            self.wfile.write(f"event: {name}\ndata: {payload}\n\n".encode())


with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as home, \
        http.server.ThreadingHTTPServer(("127.0.0.1", 0), Model) as server:
    threading.Thread(target=server.serve_forever, daemon=True).start()
    Path(home, "config.toml").write_text(f"""
model_provider = "mock"
model = "gpt-5.4"
[model_providers.mock]
name = "Loopback"
base_url = "http://127.0.0.1:{server.server_port}/v1"
wire_api = "responses"
request_max_retries = 0
stream_max_retries = 0
""", encoding="utf-8")
    env = {k: v for k, v in os.environ.items() if not k.startswith(("CODEX_", "OPENAI_"))}
    env.update(CODEX_HOME=home, BRIDGE_TEST_HOME=home, NO_PROXY="127.0.0.1,localhost")
    env.update(BRIDGE_PYTHON=sys.executable, BRIDGE_ACP_FIXTURE=str(Path(__file__).resolve().with_name("acp_fixture.py")))
    try:
        subprocess.run(["dotnet", "test", "MsgAgentBridge.slnx", "-c", "Release", "--no-restore", "-m:1"],
                       cwd=Path(__file__).resolve().parents[1], env=env, check=True)
    finally:
        # Windows 上先结束 select 等待，再由上下文管理器关闭套接字。
        server.shutdown()
    assert len(requests) == 5, f"Expected five requests, got {len(requests)}"
    assert b"bridge-fixture-A" in requests[0] and b"data:image/png;base64," in requests[0]
    assert b"bridge-fixture-B" in requests[1]
    assert b"bridge-legacy" in requests[2] and b"bridge-fixture-A" not in requests[2]
    assert b"bridge-resume-legacy" in requests[3] and b"bridge-fixture-A" not in requests[3]
    assert b"bridge-simulated-failure" in requests[4]
    print("Early acceptance, busy thread, new, resumed, isolated directory, image and rejected turns verified against loopback.")
