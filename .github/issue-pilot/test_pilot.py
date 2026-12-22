import json
import subprocess
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import pilot as p


class PilotTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        root = Path(temp.name).resolve()
        p.ROOT = root
        self.scope = p.SCOPE
        override = patch.object(p, "SCOPE", dict(roots=["src", "tests"], extensions=["cs"], scripts=[]))
        override.start()
        self.addCleanup(override.stop)
        p.DATA = root / "proposal"
        p.DATA.mkdir()
        self.project = root / "project"
        self.remote = root / "test.git"
        self.requests = []
        self.prs = []
        self.git = lambda *args: p.run("git", *args, cwd=self.project).decode().strip()
        env = patch.object(p, "env", dict(GITHUB_OUTPUT=str(root / "outputs"),
                         GITHUB_REPOSITORY="owner/repo", GITHUB_REPOSITORY_OWNER="owner",
                         BASE="main", GITHUB_RUN_NUMBER="2", GITHUB_RUN_ATTEMPT="1",
                         RUN_URL="https://example.org/run", PREVIOUS="new",
                         ARTIFACT="https://example.org/build", BUILD="success",
                         DECISION="change", NUMBER="7"))
        env.start()
        self.addCleanup(env.stop)
        mock = patch.object(p, "api", side_effect=self.api)
        mock.start()
        self.addCleanup(mock.stop)
        p.run("git", "init", "-q", "--bare", str(self.remote))
        p.run("git", "init", "-q", "-b", "main", str(self.project))
        self.git("config", "core.autocrlf", "false")
        self.git("remote", "add", "origin", str(self.remote))
        (self.project / "src").mkdir()
        self.source = self.project / "src" / "Sample.cs"
        self.source.write_bytes(b"// before\n")
        self.git("add", ".")
        self.git("-c", "user.name=Test", "-c", "user.email=t@example.org", "commit", "-qm", "base")
        p.env["SOURCE"] = self.git("rev-parse", "HEAD")
        (root / "request.json").write_text('{"required_ids":["1"]}', encoding="utf-8")
        self.result("change")

    def api(self, path, payload=None):
        if path == "issues/7":
            return {"state": "open", "title": "Bug", "body": "test"}
        if path.startswith("pulls?"):
            return self.prs
        if path == "pulls/8":
            return self.prs[0]
        if path == "pulls":
            self.prs.append(dict(number=8, user=dict(login="github-actions[bot]"),
                                 base=dict(ref="main"), state="open",
                                 head=dict(ref=payload["head"], repo=dict(full_name="owner/repo"))))
            return self.prs[0]
        if path.endswith("/comments"):
            self.requests.append((path, payload["body"]))
            return {}
        raise AssertionError(path)

    def result(self, choice):
        (p.DATA / "result.json").write_text(json.dumps(dict(
            decision=choice, summary="change @other", details="try this",
            items=[dict(id="1", state="implemented", files=["src/Sample.cs"],
                        evidence="entry", check="verify")] if choice == "change" else [])), encoding="utf-8")

    def test_preserve_decisions(self):
        def comment(i, login="owner", body="/codex keep", kind="User"):
            return dict(id=i, body=body, user=dict(login=login, type=kind))
        pages = {
            "issues/7/comments?per_page=100&page=1": [comment(1, body="/codex 1. one\n2. two")] +
                [comment(i, "other") for i in range(2, 101)],
            "issues/7/comments?per_page=100&page=2": [comment(101, "github-actions[bot]", "question", "Bot"),
                comment(104), comment(105)],
            "issues/8/comments?per_page=100&page=1": [comment(102), comment(103, body="untrusted")]}
        pr = self.api("pulls", {"head": "codex/issue-7"})
        with patch.object(p, "api", side_effect=pages.__getitem__):
            history = p.discussion(7, [pr], dict(comment=comment(104)))
        self.assertEqual([x["thread"] for x in history], [7, 7, 8])
        self.assertIn("reference", history[1])
        self.assertEqual(p.requirements("issue", history, "retry"), ["1", "2"])
        self.assertEqual(p.requirements("1、A\n2、B\n3、C\n4、D", history, "retry"), list("1234"))

    def test_partial_delivery(self):
        item = p.decision()["items"][0]
        for items in ([item], [item, item], [item, dict(item, id="2", state="blocked")],
                      [item, dict(item, id="2", files=["tests/manual.md"])],
                      [item, dict(item, id="2", files=["src/missing.cs"])]):
            with self.assertRaises(ValueError):
                p.validate_coverage(["1", "2"], items, {"src/Sample.cs", "tests/manual.md"})

    def build(self):
        p.collect()
        # Use independent fresh checkouts for testing and publishing.
        fresh = p.ROOT / "fresh"
        p.run("git", "clone", "-c", "core.autocrlf=false", "-q", "--no-local",
              str(self.project), str(fresh))
        self.project.rename(p.ROOT / ("proposal-source-" + p.env["SOURCE"]))
        fresh.rename(self.project)
        self.git("remote", "set-url", "origin", str(self.remote))
        self.git("config", "core.autocrlf", "false")
        p.verify()
        p.env["TREE"] = self.git("write-tree")
        self.git("read-tree", "HEAD")

    def test_revision(self):
        for change in (b"// first\n", b"// revised\n"):
            self.source.write_bytes(change)
            self.build()
            p.publish()
            sha = p.run("git", "rev-parse", "refs/heads/codex/issue-7", cwd=self.remote).decode().strip()
            self.assertEqual(p.run("git", "show", sha + ":src/Sample.cs", cwd=self.remote), change)
            self.assertEqual(self.git("rev-parse", sha + "^"), p.env["SOURCE"])
            self.git("checkout", "-q", "-B", "main", sha)
            p.env.update(SOURCE=sha, PREVIOUS=sha)
        self.assertEqual(len(self.prs), 1)
        self.assertEqual(len(self.requests), 2)
        self.assertIn("https://example.org/build", self.requests[-1][1])
        self.assertNotIn("@other", self.requests[-1][1])
        event = dict(issue=dict(number=8, pull_request={}),
                     comment=dict(body="/codex 调整", user=dict(login="owner", type="User")))
        self.assertEqual(p.target(event, "owner", "owner/repo"), (7, "调整"))
        self.prs[0]["head"]["repo"]["full_name"] = "other/fork"
        with self.assertRaises(ValueError):
            p.target(event, "owner", "owner/repo")

    def test_owner_only(self):
        for login, body in [("other", "/codex run"), ("owner", "/codexx"), ("owner", "test")]:
            with self.assertRaises(ValueError):
                p.target(dict(issue=dict(number=7), comment=dict(
                    body=body, user=dict(login=login, type="User"))), "owner", "owner/repo")

    def test_org_reviewer_and_restricted_pr_creation(self):
        p.env["PILOT_REVIEWER"] = "reviewer"
        event = dict(issue=dict(number=7), comment=dict(body="/codex 调整",
                     user=dict(login="reviewer", type="User")))
        self.assertEqual(p.target(event, p.reviewer(), "owner/repo"), (7, "调整"))
        event["comment"]["user"]["login"] = "owner"
        with self.assertRaises(ValueError):
            p.target(event, p.reviewer(), "owner/repo")
        self.source.write_bytes(b"// reviewed\n")
        self.build()

        def restricted(path, payload=None):
            if path == "pulls":
                raise subprocess.CalledProcessError(1, "gh")
            if path.startswith("pulls?"):
                self.assertIn("head=owner:codex/issue-7", path)
            return self.api(path, payload)

        with patch.object(p, "api", side_effect=restricted):
            p.publish()
        self.assertFalse(self.prs)
        path, body = self.requests[-1]
        self.assertEqual(path, "issues/7/comments")
        self.assertIn("@reviewer", body)
        self.assertIn("/owner/repo/compare/main...codex/issue-7", body)
        self.assertIn(p.env["ARTIFACT"], body)

    def test_no_changes(self):
        for choice in ("ask", "skip"):
            self.result(choice)
            p.env["DECISION"] = choice
            p.publish()
            self.assertEqual(self.requests[-1][0], "issues/7/comments")
        self.assertFalse(self.prs)

    def test_protected_paths(self):
        self.source.write_bytes(b"// change\n")
        folder = self.project / ".github"
        folder.mkdir()
        (folder / "inject.yml").write_bytes(b"unsafe")
        with self.assertRaisesRegex(ValueError, "outside allowed"):
            self.build()
        lines = Path(p.env["GITHUB_OUTPUT"]).read_text(encoding="utf-8").splitlines()
        value = next(line.split("=", 1)[1] for line in lines if line.startswith("blocked="))
        p.env.update(VERIFY="failure", BLOCKED=value, GITHUB_EVENT_PATH=str(p.ROOT / "event.json"))
        Path(p.env["GITHUB_EVENT_PATH"]).write_text('{"issue":{"number":7}}')
        p.failed()
        self.assertIn(".github/inject.yml", self.requests[0][1])
        self.assertIn("未执行编译", self.requests[0][1])

    def test_script_edit_in_both_checkouts(self):
        fixture = self.project / "tests" / "acp_fixture.py"
        fixture.parent.mkdir()
        fixture.write_bytes(b"# before\n")
        self.git("add", ".")
        self.git("-c", "user.name=Test", "-c", "user.email=t@example.org", "commit", "-qm", "fixture")
        p.env["SOURCE"] = self.git("rev-parse", "HEAD")
        p.SCOPE["scripts"] = ["tests/acp_fixture.py"]
        fixture.write_bytes(b"# after\n")
        self.source.write_bytes(b"// change\n")
        self.build()
        p.publish()
        self.assertEqual(len(self.prs), 1)

    def test_installed_scope(self):
        with patch.object(p, "SCOPE", self.scope):
            def check(name, old=b":100644", new=b"100644", status=b"M"):
                return p.blocked(name, old, new, status)
            for ext in self.scope["extensions"]:
                self.assertIsNone(check(self.scope["roots"][0] + "/Example." + ext))
            for path in self.scope["scripts"]:
                self.assertIsNone(check(path))
                self.assertTrue(check(path, b":000000", b"100644", b"A"))
                self.assertTrue(check(path, b":100644", b"000000", b"D"))
                self.assertTrue(check(path, new=b"120000"))
                self.assertTrue(check(path, new=b"100755"))
            for path in ("tests/other.py", "tests/new.ps1", "src/x.csproj", "src/a/../b.cs",
                         "src/.env.cs", "src/x.g.cs", "src/a.Designer.cs", "src/secret.js",
                         "src/appsettings.json", "src/secrets/x.cs", ".github/workflows/a.yml",
                         "tests/.git/config", "src/build.targets", "tests/token.key", "src/key.pem"):
                self.assertTrue(check(path), path)
            self.assertEqual(check("tests/acp_fixture.py") is None, "tests/acp_fixture.py" in self.scope["scripts"])

    def test_failure_comment_is_inert(self):
        p.env.update(VERIFY="failure", BLOCKED=json.dumps([["type", "tests/@user\n[link](url)" + chr(96)]]))
        reason = p.failure_reason()
        self.assertNotIn("@user", reason)
        self.assertNotIn("[link]", reason)
        self.assertEqual(reason.count(chr(96)), 2)
        p.env.update(BLOCKED="not json")
        self.assertIn("校验失败", p.failure_reason())
        p.env.update(VERIFY="success", BUILD="failure", TEST="failure")
        self.assertIn("编译", p.failure_reason())
        p.env.update(PROPOSE="failure", MODEL="failure")
        self.assertIn("AI", p.failure_reason())

    def test_no_delivery_after_failure(self):
        self.source.write_bytes(b"// change\n")
        self.build()
        p.env["BUILD"] = "failure"
        with self.assertRaises(ValueError):
            p.publish()
        p.env.update(BUILD="success", TREE="wrong")
        with self.assertRaisesRegex(ValueError, "mismatch"):
            p.publish()
        self.assertFalse(self.prs)
        self.assertEqual(p.run("git", "branch", cwd=self.remote), b"")


if __name__ == "__main__":
    unittest.main()
