import os
import unittest
import tempfile
from pathlib import Path
from unittest.mock import patch
import control as c


class ReleaseTests(unittest.TestCase):
    def setUp(self):
        self.event = dict(repository=dict(id=17, default_branch="main"), sender=dict(id=c.OWNER),
                          ref="refs/heads/main", before="old", after="new",
                          head_commit=dict(id="new", message="Merge pull request #2 from org/work\n\n/codex 发布"))
        self.pr = dict(merged=True, merged_by=dict(id=c.OWNER), base=dict(repo=dict(id=17), ref="main"),
                       merge_commit_sha="new", number=2, title="Fix", body="Closes #1", head=dict(sha="head", ref="work"))

    def test_commands(self):
        for body, expected in [("/codex 发布", "auto"), ("/codex 发布 2.0.0", "2.0.0"),
                               ("/codex 发布 1.0.4\n", "1.0.4"), ("", None), ("其他内容\n/codex 发布", None),
                               ("/codex 发布 1.0.01", None), ("/codex 发布 1.2.3;echo hi", None),
                               ("请 /codex 发布", None), ("/codex 发布\n/codex 发布", None)]:
            self.event["head_commit"]["message"] = "Merge\n\n" + body
            self.assertEqual(c.command(self.event, self.pr), expected)

    def test_actor_and_origin(self):
        for event in [dict(forced=True), dict(ref="refs/heads/dev"), dict(sender=dict(id=1)), dict(after="old")]:
            self.assertIsNone(c.command(self.event | event, self.pr))
        for pr in [dict(merged=False), dict(merged_by=dict(id=2)), dict(body="/codex 发布"),
                   dict(title="/codex 发布"), dict(merge_commit_sha="evil")]:
            self.assertIsNone(c.command(self.event, self.pr | pr))

    def test_actual_merge(self):
        commit = dict(message=self.event["head_commit"]["message"], parents=[dict(sha="old"), dict(sha="head")])
        api = {"git/commits/new": commit, "commits/new/pulls": [self.pr], "pulls/2": self.pr}
        with patch.dict(os.environ, GITHUB_EVENT_NAME="push", GITHUB_ACTOR_ID=str(c.OWNER)), \
                patch.object(c, "api", side_effect=api.__getitem__):
            self.assertEqual(c.authorize(self.event, "new"), "auto")
            commit["parents"].pop()
            self.assertIsNone(c.authorize(self.event, "new"))
            os.environ["GITHUB_EVENT_NAME"] = "workflow_dispatch"
            self.assertIsNone(c.authorize(self.event, "new"))

    def test_versions(self):
        tags = ["v1.0.9", "v1.0.10", "v2.0.0-beta", "unrelated"]
        self.assertEqual(c.next_version("auto", tags, "1.0.0"), "1.0.11")
        self.assertEqual(c.next_version("auto", [], "0.1.0"), "0.1.0")
        self.assertEqual(c.next_version("2.0.0", tags, "1.0.0"), "2.0.0")
        for request in ["1.0.10", "1.0.0", "2.0", "01.2.3", "1.2.99999"]:
            with self.assertRaises(ValueError):
                c.next_version(request, tags, "1.0.0")

    def test_assets(self):
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp)
            required = {"required": [r"app\.zip", r"test\.msi"]}
            (folder / "app.zip").write_bytes(b"zip")
            with self.assertRaises(ValueError):
                c.assets(folder, required)
            (folder / "test.msi").write_bytes(b"msi")
            self.assertEqual(len(c.assets(folder, required)), 3)
            self.assertIn("app.zip", (folder / "SHA256SUMS.txt").read_text())

    def test_notes(self):
        with patch.dict(os.environ, GITHUB_REPOSITORY="org/repo", GITHUB_SERVER_URL="https://github.com"), \
                patch.object(c, "run", side_effect=['[[{"draft":false,"prerelease":false,"tag_name":"v1.0.3"}]]',
                                                    "", "new Merge pull request #2 from org/work\nabc 修复 @test"]), \
                patch.object(c, "api", return_value=self.pr):
            result = c.notes("new", "1.0.4")
            self.assertIn("v1.0.3...new", result)
            self.assertIn("#1", result)
            self.assertIn("#2", result)
            self.assertNotIn("@test", result)


if __name__ == "__main__":
    unittest.main()
