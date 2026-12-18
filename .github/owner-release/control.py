"""Privileged release control. Never import or run application/build code here."""
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys

ENV = os.environ
OWNER = 33485438
SEMVER = r"(?:0|[1-9]\d{0,4})\.(?:0|[1-9]\d{0,4})\.(?:0|[1-9]\d{0,4})"
PROFILE = Path(__file__).with_name("profile.json")


def run(*args):
    return subprocess.check_output(args, encoding="utf-8").strip()


def api(path):
    return json.loads(run("gh", "api", "repos/" + ENV["GITHUB_REPOSITORY"] + "/" + path))


def command(event, pr):
    commit = event.get("head_commit") or {}
    repo = event["repository"]
    if (event.get("forced") or event.get("deleted") or event["sender"]["id"] != OWNER
            or event["ref"] != "refs/heads/" + repo["default_branch"]
            or not pr.get("merged") or (pr.get("merged_by") or {}).get("id") != OWNER
            or pr["base"]["repo"]["id"] != repo["id"] or pr["base"]["ref"] != repo["default_branch"]
            or pr["merge_commit_sha"] != event["after"] or commit["id"] != event["after"]):
        return None
    # The entire extended description must be the command. Ignore PR titles,
    # inherited PR descriptions and a contributor's commits or comments.
    message = commit["message"].replace("\r\n", "\n").rstrip()
    _, separator, body = message.partition("\n\n")
    if not separator or "/codex 发布" in (pr["title"] + "\n" + (pr["body"] or "")):
        return None
    match = re.fullmatch(r"/codex 发布(?: (" + SEMVER + r"))?", body.strip(), re.ASCII)
    return (match[1] or "auto") if match else None


def authorize(event, sha):
    commit = event.get("head_commit") or {}
    if (ENV["GITHUB_EVENT_NAME"] != "push" or ENV["GITHUB_ACTOR_ID"] != str(OWNER)
            or event.get("after") != sha or "/codex 发布" not in commit.get("message", "")):
        return None
    actual = api("git/commits/" + sha)
    if (len(actual["parents"]) != 2 or actual["parents"][0]["sha"] != event["before"]
            or actual["message"].strip() != commit["message"].strip()):
        return None
    for summary in api("commits/" + sha + "/pulls"):
        if summary["merge_commit_sha"] == sha:
            pr = api("pulls/" + str(summary["number"]))
            if pr["head"]["sha"] == actual["parents"][1]["sha"]:
                return command(event, pr)
    return None


def parse(value):
    if not re.fullmatch(SEMVER, value, re.ASCII):
        raise ValueError("版本必须是 X.Y.Z")
    return tuple(map(int, value.split(".")))


def next_version(request, tags, initial):
    versions = [parse(tag.removeprefix("v")) for tag in tags if re.fullmatch("v?" + SEMVER, tag, re.ASCII)]
    previous = max(versions, default=None)
    if request == "auto":
        target = (*previous[:2], previous[2] + 1) if previous else parse(initial)
    else:
        target = parse(request)
    if (previous and target <= previous) or max(target) > 65534:
        raise ValueError("版本须高于已有稳定标签，且符合应用版本范围")
    return ".".join(map(str, target))


def plan(preview=False):
    event = json.loads(Path(ENV["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
    sha = ENV["GITHUB_SHA"]
    if run("git", "rev-parse", "HEAD") != sha:
        raise ValueError("当前提交与事件不一致")
    request = "auto" if preview else authorize(event, sha)
    if request is None:
        print("没有有效的维护者发布指令，跳过。")
        return None
    profile = json.loads(PROFILE.read_text(encoding="utf-8"))
    if profile["repository"] != ENV["GITHUB_REPOSITORY"]:
        raise ValueError("仓库与配置不符")
    tags = run("git", "tag", "--list").splitlines()
    if not preview and any(re.fullmatch("v?" + SEMVER, tag, re.ASCII)
                           for tag in run("git", "tag", "--points-at", sha).splitlines()):
        print("该提交已有版本，跳过重复发布。")
        return None
    return next_version(request, tags, profile["initial"])


def clean(title):
    return re.sub(r"[\r\n\t]+", " ", title).translate(str.maketrans("@<>[]\x60", "＠＜＞［］｀"))[:200]


def notes(sha, version):
    # Include every merged PR on the first-parent path and direct commits since
    # the previous published stable release. Never interpolate prose into a shell.
    releases = json.loads(run("gh", "api", "--paginate", "--slurp",
        "repos/" + ENV["GITHUB_REPOSITORY"] + "/releases?per_page=100"))
    versions = [r["tag_name"] for page in releases for r in page if not r["draft"] and not r["prerelease"]
                and re.fullmatch("v?" + SEMVER, r["tag_name"], re.ASCII)]
    previous = max(versions, key=lambda t: parse(t.removeprefix("v")), default=None)
    if previous:
        run("git", "merge-base", "--is-ancestor", previous, sha)
    span = previous + ".." + sha if previous else sha
    commits = run("git", "log", "--first-parent", "--format=%H %s", span).splitlines()
    history = ENV["GITHUB_SERVER_URL"] + "/" + ENV["GITHUB_REPOSITORY"]
    link = history + ("/compare/" + previous + "..." + sha if previous else "/commits/" + sha)
    lines = ["## 更新内容", "", f"本次汇总自 {previous or '项目开始'} 以来的 {len(commits)} 次主线提交。[完整记录]({link})", ""]
    entries = []
    for row in commits:
        oid, _, subject = row.partition(" ")
        match = re.search(r"^Merge pull request #(\d+)\b|\(#(\d+)\)$", subject)
        if not match:
            entries.append(f"- {clean(subject)}（{oid[:8]}）")
            continue
        number = match[1] or match[2]
        pr = api("pulls/" + number)
        if pr["merge_commit_sha"] != oid:
            entries.append(f"- {clean(subject)}（{oid[:8]}）")
            continue
        issues = re.findall(r"(?i)\b(?:fix(?:es|ed)?|close[sd]?|resolve[sd]?)\s+#(\d+)", pr["body"] or "")
        branch = re.fullmatch("codex/issue-([0-9]+)", pr["head"]["ref"])
        if branch:
            issues.append(branch[1])
        refs = " ".join("#" + n for n in dict.fromkeys(issues))
        entries.append(f"- {clean(pr['title'])}（PR #{number}）" + (" 关联 " + refs if refs else ""))
    for entry in entries:
        if sum(map(len, lines)) + len(entry) > 55000:
            lines.append("- 其余变更见完整记录。")
            break
        lines.append(entry)
    return "\n".join(lines) + f"\n\n构建版本 v{version} · {sha[:12]}\n"


def assets(folder, profile):
    paths = {}
    for p in folder.rglob("*"):
        if p.is_symlink():
            raise ValueError("禁止链接")
        if not p.is_file():
            continue
        if (not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._+-]{0,200}", p.name)
                or p.name.startswith("SHA256SUMS") or p.name in paths or not 0 < p.stat().st_size < 2**31):
            raise ValueError("发布文件名、大小或唯一性校验失败")
        paths[p.name] = p
    for pattern in profile["required"]:
        if not any(re.fullmatch(pattern, name) for name in paths):
            raise ValueError("缺少交付文件 " + pattern)
    if not paths:
        raise ValueError("空发布")
    hashes = []
    for name, path in sorted(paths.items()):
        with path.open("rb") as stream:
            hashes.append(hashlib.file_digest(stream, "sha256").hexdigest() + "  " + name)
    checksum = folder / "SHA256SUMS.txt"
    checksum.write_bytes(("\n".join(hashes) + "\n").encode())
    return [*paths.values(), checksum]


def publish():
    version = ENV["VERSION"]
    if not version or plan() != version:
        raise ValueError("发布条件或版本已变化")
    tag = "v" + version
    sha = ENV["GITHUB_SHA"]
    profile = json.loads(PROFILE.read_text(encoding="utf-8"))
    files = assets(Path("packages"), profile)
    if profile.get("versioned_hash"):
        extra = Path("packages") / ("SHA256SUMS-" + version + ".txt")
        extra.write_bytes(files[-1].read_bytes())
        files.append(extra)
    Path("changes.md").write_text(notes(sha, version), encoding="utf-8")
    if any(ref["ref"] == "refs/tags/" + tag for ref in api("git/matching-refs/tags/" + tag)):
        raise ValueError("远端已有同名标签")
    # A draft keeps incomplete uploads out of the public release feed.
    run("gh", "release", "create", tag, "--draft", "--target", sha,
        "--title", profile["product"] + " " + version, "--notes-file", "changes.md")
    run("gh", "release", "upload", tag, *map(str, files))
    release = json.loads(run("gh", "release", "view", tag, "--json", "assets,isDraft,targetCommitish"))
    if (not release["isDraft"] or release["targetCommitish"] != sha or
            {a["name"]: a["size"] for a in release["assets"]} != {p.name: p.stat().st_size for p in files}):
        raise ValueError("草稿或上传内容校验失败")
    run("gh", "release", "edit", tag, "--draft=false", "--latest")
    print("已发布", tag, sha)


if __name__ == "__main__":
    if sys.argv[1] == "plan":
        value = plan(ENV["GITHUB_EVENT_NAME"] == "workflow_dispatch")
        if value:
            with open(ENV["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
                print("version=" + value, file=output)
    elif sys.argv[1] == "publish":
        publish()
