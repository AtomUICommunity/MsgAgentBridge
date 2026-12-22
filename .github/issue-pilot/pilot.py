"""GitHub event handling and isolated publication. Python 3.11+, Git and gh."""
import json
import os
from pathlib import Path
import re
import subprocess
import sys

env = os.environ
ROOT = Path(__file__).resolve().parents[2]
DATA = ROOT / "proposal"
SCOPE = {'roots': ['src', 'tests'], 'extensions': ['axaml', 'cs', 'js', 'md'], 'scripts': ['src/MsgAgentBridge/Capture/Native/toolbar.py', 'tests/acp_fixture.py', 'tests/loopback.py']}


def run(*args, data=None, cwd=ROOT):
    return subprocess.run(args, input=data, stdout=subprocess.PIPE,
                          check=True, cwd=cwd).stdout


def api(path, payload=None):
    cmd = ["gh", "api", f"repos/{env['GITHUB_REPOSITORY']}/{path}"]
    if payload is None:
        return json.loads(run(*cmd))
    return json.loads(run(*cmd, "--input", "-", data=json.dumps(payload).encode()))


def output(**values):
    with open(env["GITHUB_OUTPUT"], "a", encoding="utf-8") as stream:
        for key, value in values.items():
            if "\n" in str(value) or "\r" in str(value):
                raise ValueError(key)
            print(f"{key}={value}", file=stream)


def issue_ref(number):
    return f"codex/issue-{int(number)}"


def reviewer():
    return env.get("PILOT_REVIEWER") or env["GITHUB_REPOSITORY_OWNER"]


def managed(pr):
    return (pr["user"]["login"] in ("github-actions[bot]", reviewer())
            and pr["state"] == "open" and pr["base"]["ref"] == env["BASE"]
            and (pr["head"].get("repo") or {}).get("full_name") == env["GITHUB_REPOSITORY"])


def target(event, owner, repo):
    """Only the owner may start revisions. Never follow a contributor's PR head."""
    issue = event["issue"]
    comment = event.get("comment")
    if not comment:
        if event["action"] != "opened" or "pull_request" in issue:
            raise ValueError("Unexpected event")
        return issue["number"], ""
    text = comment["body"].strip()
    if (comment["user"]["login"] != owner or comment["user"]["type"] != "User"
            or not re.match(r"^/codex(?:\s|$)", text)):
        raise ValueError("Only owner commands are accepted")
    number = issue["number"]
    if "pull_request" in issue:
        pr = api(f"pulls/{number}")
        branch = re.fullmatch(r"codex/issue-([1-9]\d*)", pr["head"]["ref"])
        if not branch or not managed(pr) or pr["head"]["repo"]["full_name"] != repo:
            raise ValueError("Not a managed pull request")
        number = int(branch[1])
    return number, text[6:].strip()


def discussion(number, prs, event):
    """Collect authenticated decisions across the issue and its managed PR."""
    current = event.get("comment")
    records = {}
    for thread in [number] + [pr["number"] for pr in prs if managed(pr)]:
        page = 1
        while True:
            comments = api(f"issues/{thread}/comments?per_page=100&page={page}")
            for c in comments:
                if current and c["id"] >= current["id"]:
                    continue
                user = c["user"]
                body = (c["body"] or "").strip()
                if user["type"] == "User" and user["login"] == reviewer() and re.match(r"^/codex(?:\s|$)", body):
                    records[c["id"]] = dict(thread=thread, decision=body[6:].strip())
                elif user["type"] == "Bot" and user["login"] == "github-actions[bot]":
                    records[c["id"]] = dict(thread=thread, reference=body[:3500])
            if len(comments) < 100:
                break
            page += 1
    return [records[key] for key in sorted(records)]


def requirements(body, history, request):
    # Preserve the original numbered scope even when later replies concern one detail.
    for text in [body] + [c["decision"] for c in history if "decision" in c] + [request]:
        ids = re.findall(r"(?m)^[ \t]*(?:[-*][ \t]+)?([1-9]\d{0,2})(?:[、）)]|\.(?!\d))\s*\S", text)
        if ids:
            return list(dict.fromkeys(ids))
    return ["1"]


def prepare():
    event = json.loads(Path(env["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
    owner = env["GITHUB_REPOSITORY_OWNER"]
    number, request = target(event, reviewer(), env["GITHUB_REPOSITORY"])
    issue = api(f"issues/{number}")
    if issue["state"] != "open" or "pull_request" in issue:
        raise ValueError("Expected an open issue")
    branch = issue_ref(number)
    refs = api(f"git/matching-refs/heads/{branch}")
    head = next((r["object"]["sha"] for r in refs if r["ref"] == "refs/heads/" + branch), "")
    prs = []
    if head:
        if not event.get("comment"):
            return  # Do not replay an already-published initial delivery.
        prs = api(f"pulls?state=all&head={owner}:{branch}")
        if prs and not any(managed(p) for p in prs):
            raise ValueError("Closed or unmanaged pull request")
        if not prs and api(f"commits/{head}")["commit"]["message"].splitlines()[0] != subject(number):
            raise ValueError("Branch collision")
    history = discussion(number, prs, event)
    body = issue["body"] or ""
    context = dict(title=issue["title"], body=body, history=history, owner_request=request,
                   required_ids=requirements(body, history, request))
    (ROOT / "request.json").write_text(json.dumps(context, ensure_ascii=False), encoding="utf-8")
    output(number=number, sha=head or env["GITHUB_SHA"], previous=head or "new")


def subject(number):
    return f"Codex update for issue #{int(number)}"


def collect():
    project = ROOT / "project"
    (project / ".issue-request.json").unlink(missing_ok=True)
    result = decision()
    if result["decision"] == "change":
        run("git", "add", "-A", cwd=project)
        context = json.loads((ROOT / "request.json").read_text(encoding="utf-8"))
        changed = set(run("git", "diff", "--cached", "--name-only", "-z", env["SOURCE"],
                          cwd=project).decode().split("\0"))
        validate_coverage(context["required_ids"], result["items"], changed)
        patch = run("git", "diff", "--cached", "--binary", env["SOURCE"], cwd=project)
        if not 0 < len(patch) <= 300000:
            raise ValueError("Empty or oversized change")
        (DATA / "change.patch").write_bytes(patch)
    output(decision=result["decision"])


def validate_coverage(required, items, changed):
    ids = [item["id"] for item in items]
    if len(set(ids)) != len(ids) or not set(required).issubset(ids):
        raise ValueError("Missing or duplicate acceptance items")
    for item in items:
        if not all(item[k].strip() for k in ("id", "evidence", "check")):
            raise ValueError("Missing evidence or verification steps")
        if item["state"] == "implemented":
            if not any(path and path in changed and not path.endswith(".md") for path in item["files"]):
                raise ValueError("Implementation has no matching source change")
        elif item["state"] not in ("existing", "withdrawn"):
            raise ValueError("Unresolved requirement")
    if not any(i["state"] == "implemented" for i in items):
        raise ValueError("No implemented requirement")


def decision():
    raw = (DATA / "result.json").read_bytes()
    if len(raw) > 24000:
        raise ValueError("Oversized result")
    result = json.loads(raw)
    if result["decision"] not in ("ask", "change", "skip"):
        raise ValueError("Bad decision")
    for key in ("summary", "details"):
        if not isinstance(result[key], str) or not result[key].strip():
            raise ValueError(key)
    return result


REASONS = {
    "mode": "仅允许普通文件，禁止可执行位、链接或特殊模式",
    "path": "目录或文件名不在许可范围内",
    "protected": "隐藏、生成、敏感或构建相关文件受保护",
    "type": "该扩展名或脚本路径未获本仓库许可",
    "edit": "该脚本只能原地修改，不可新增、删除或移动",
}


def blocked(path, old, new, status):
    if (old not in (b":000000", b":100644") or new not in (b"000000", b"100644")
            or status not in (b"A", b"M", b"D")):
        return "mode"
    parts = path.split("/")
    if (any(not p or p.startswith(".") or p.endswith((" ", ".")) for p in parts)
            or path.lower().endswith((".g.cs", ".designer.cs", ".generated.cs"))
            or any(p.lower() in ("bin", "obj", "node_modules", "secrets", "credentials") for p in parts)
            or re.fullmatch(r"(?i)(?:secrets?|credentials?|private[-_]?key|appsettings|nuget|package(?:-lock)?)(?:\..*)?", parts[-1])):
        return "protected"
    if not (any(path.startswith(root + "/") for root in SCOPE["roots"])
            and re.fullmatch(r"[\w -][\w ./\-]*\.\w+", path)):
        return "path"
    if path in SCOPE["scripts"]:
        return None if status == b"M" and old == b":100644" and new == b"100644" else "edit"
    if path.rsplit(".", 1)[1] not in SCOPE["extensions"]:
        return "type"
    return None


class ScopeError(ValueError):
    def __init__(self, violations):
        self.violations = violations
        super().__init__("Changes outside allowed source and test files: " + json.dumps(violations))


def stage(project, build=False):
    """Apply to a fresh checkout. The write-enabled job never checks out the patch."""
    if run("git", "rev-parse", "HEAD", cwd=project).decode().strip() != env["SOURCE"]:
        raise ValueError("Source changed")
    patch = (DATA / "change.patch").read_bytes()
    if not 0 < len(patch) <= 300000:
        raise ValueError("Invalid patch size")
    run("git", "apply", "--index" if build else "--cached", "-", data=patch, cwd=project)
    changes = run("git", "diff", "--cached", "--raw", "-z", "--no-renames", cwd=project)
    parts = changes.split(b"\0")[:-1]
    if not 0 < len(parts) <= 60:
        raise ValueError("Expected 1–30 files")
    violations = []
    for metadata, name in zip(parts[::2], parts[1::2]):
        path = name.decode("utf-8", errors="replace")
        old, new, _, _, status = metadata.split()
        reason = blocked(path, old, new, status)
        if reason:
            violations.append([reason, path[:240]])
    if violations:
        raise ScopeError(violations)
    return run("git", "write-tree", cwd=project).decode().strip()


def verify():
    try:
        output(tree=stage(ROOT / "project", build=True))
    except ScopeError as exc:
        output(blocked=json.dumps(exc.violations, ensure_ascii=True))
        raise


def message(result):
    # Keep generated prose inert. Only deterministic text contains mentions or links.
    def quote(value):
        text = re.sub(r"[\x00-\x08\x0b-\x1f\x7f]", "", value[:2200])
        return "    " + text.replace("@", "＠").replace("\n", "\n    ")
    sections = [quote(result["summary"]), quote(result["details"])]
    labels = dict(implemented="已修改，待验收", existing="已有，待核验", withdrawn="维护者已撤回", blocked="待决定")
    for item in result["items"]:
        sections.append(quote(f"{item['id']}. {labels[item['state']]} · {item['evidence']}\n"
                              f"核验方法　{item['check']}"))
    return "\n\n".join(sections)


def publish():
    number = int(env["NUMBER"])
    branch = issue_ref(number)
    owner = env["GITHUB_REPOSITORY_OWNER"]
    result = decision()
    if result["decision"] != env["DECISION"]:
        raise ValueError("Inconsistent decision")
    note = message(result)
    if result["decision"] != "change":
        title = "需要你决定" if result["decision"] == "ask" else "建议暂不修改"
        api(f"issues/{number}/comments", {"body": f"@{reviewer()} **{title}**\n\n{note}\n\n继续请回复 `/codex 你的决定`。"})
        return
    if (env["BUILD"] != "success" or not env["ARTIFACT"]
            or api(f"issues/{number}")["state"] != "open"):
        raise ValueError("No verified build or issue has closed")
    project = ROOT / "project"
    tree = stage(project)
    if tree != env["TREE"]:
        raise ValueError("Build tree mismatch")
    source = env["SOURCE"]
    commit = run("git", "-c", "user.name=github-actions[bot]", "-c",
                 "user.email=41898282+github-actions[bot]@users.noreply.github.com",
                 "commit-tree", tree, "-p", source, "-m", subject(number), cwd=project).decode().strip()
    ref = "refs/heads/" + branch
    previous = env["PREVIOUS"]
    if previous != "new" and previous != source:
        raise ValueError("Revision is not based on branch tip")
    expected = "" if previous == "new" else previous
    # The lease prevents overwriting a simultaneous human or bot update.
    run("git", "-c", "credential.helper=", "-c", "credential.helper=!gh auth git-credential",
        "push", f"--force-with-lease={ref}:{expected}", "origin", f"{commit}:{ref}", cwd=project)
    prs = api(f"pulls?state=open&head={owner}:{branch}")
    if prs:
        pr = prs[0]
        if not managed(pr):
            raise ValueError("Unexpected pull request")
    else:
        try:
            pr = api("pulls", {"title": f"处理 Issue #{number}", "head": branch, "base": env["BASE"],
                               "body": f"Closes #{number}\n\n{note}\n\n各轮测试包见下方评论，请人工验收后合并。"})
        except subprocess.CalledProcessError:
            # A timed-out request may have created a PR. Check before offering manual creation.
            existing = api(f"pulls?state=open&head={owner}:{branch}")
            pr = next((p for p in existing if managed(p)), None)
            if pr is None:
                compare = f"https://github.com/{env['GITHUB_REPOSITORY']}/compare/{env['BASE']}...{branch}?expand=1"
                api(f"issues/{number}/comments", {"body": f"@{reviewer()} 已推送 {commit[:10]}，未能自动创建 PR。"
                    f"请[手动创建 PR]({compare})。\n\n{note}\n\n[下载测试包]({env['ARTIFACT']}) · "
                    f"[查看构建记录]({env['RUN_URL']})"})
                return
    version = f"issue-{number}.{env['GITHUB_RUN_NUMBER']}.{env['GITHUB_RUN_ATTEMPT']}"
    status = "测试已通过" if env.get("TESTS") == "测试已通过" else "仅验证编译和打包，未确认自动化测试"
    platform = "iOS 模拟器" if env.get("PLATFORM") == "ios" else "Windows x64"
    body = (f"@{reviewer()} **请验收 {version}** · {commit[:10]} · {status}\n\n{note}\n\n"
            f"[下载 {platform} 测试包]({env['ARTIFACT']}) · [查看构建记录]({env['RUN_URL']})\n\n"
            "需要调整请回复 `/codex 修改意见`，将继续更新本 PR。")
    api(f"issues/{pr['number']}/comments", {"body": body})


def failure_reason():
    # Never forward runner logs, tool output or free-form model text to a public thread.
    if env.get("VERIFY") == "failure":
        try:
            rows = json.loads(env.get("BLOCKED", "[]"))
            details = []
            for code, path in rows[:30]:
                safe = re.sub(r"[^\w ./\-]", "?", path[:240])
                details.append(f"- {REASONS[code]}　" + chr(96) + safe + chr(96))
            if details:
                return "补丁文件校验未通过，未执行编译。拦截明细如下。\n\n" + "\n".join(details)
        except (KeyError, TypeError, ValueError):
            pass
        return "补丁应用或校验失败，请核对基准提交、文件数量和补丁大小。"
    if env.get("PROPOSE") == "failure":
        if env.get("COLLECT") == "failure":
            return "补丁收集失败，请检查需求覆盖、修改证据和补丁大小。"
        if env.get("MODEL") == "failure":
            return "AI 生成步骤失败，未获得可用方案。"
        return "读取需求、准备项目或保存方案时失败。"
    if env.get("BUILD") == "failure":
        if env.get("TEST") == "failure":
            return "项目编译、测试或打包命令失败，请查看构建步骤中的第一条错误。"
        if env.get("PACKAGE") == "failure":
            return "测试包上传失败。"
        return "准备构建环境、检出源码或下载补丁时失败。"
    return "提交分支、创建 PR 或通知时失败，请先检查分支和 PR 状态。"


def failed():
    event = json.loads(Path(env["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
    number = int(event["issue"]["number"])
    api(f"issues/{number}/comments", {"body": f"@{reviewer()} 本轮未能完成交付。{failure_reason()}\n\n"
        f"[查看失败步骤]({env['RUN_URL']})。排除问题后可用 /codex 重试。"})


if __name__ == "__main__":
    commands = (prepare, collect, verify, publish, failed)
    {command.__name__: command for command in commands}[sys.argv[1]]()
