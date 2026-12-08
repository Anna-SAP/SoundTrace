import importlib.util
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch


SCRIPT = Path(__file__).resolve().parents[2] / "scripts" / "ci" / "release_targets.py"
spec = importlib.util.spec_from_file_location("release_targets", SCRIPT)
targets = importlib.util.module_from_spec(spec)
spec.loader.exec_module(targets)
REPO = "example/SoundTrace"


class TargetTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        previous = os.getcwd()
        os.chdir(temp.name)
        self.addCleanup(os.chdir, previous)
        self.git("init", "-b", "main")
        self.git("config", "user.email", "test@example.invalid")
        self.git("config", "user.name", "Release test")
        self.git("config", "commit.gpgsign", "false")
        self.git("config", "tag.gpgSign", "false")
        self.base = self.commit("baseline")
        self.git("tag", "-a", "v1.0.0", "-m", "baseline")
        self.start_patch(patch.object(targets.time, "sleep"))

    def start_patch(self, patcher):
        self.addCleanup(patcher.stop)
        return patcher.start()

    def git(self, *args):
        return subprocess.check_output(["git", *args], encoding="utf-8", stderr=subprocess.PIPE).strip()

    def commit(self, title):
        self.git("commit", "--allow-empty", "-m", title)
        sha = self.git("rev-parse", "HEAD")
        self.git("update-ref", "refs/remotes/origin/main", sha)
        return sha

    def stub(self, associations, records):
        def api(path, query, paginate=False):
            if "/commits/" in path:
                self.assertTrue(paginate)
                sha = path.split("/")[-2]
                return "\n".join(map(str, associations.get(sha, [])))
            number = int(path.split("/")[-1])
            return json.dumps(records[number])
        self.start_patch(patch.object(targets, "github", side_effect=api))

    def record(self, sha, **changes):
        return {"sha": sha, "merged": True, "base": "main", "repo": REPO, **changes}

    def test_direct_only_and_empty_push(self):
        direct = self.commit("direct")
        self.stub({direct: [2, 3]}, {2: self.record(direct, merged=False), 3: self.record(direct, base="feature")})
        self.assertEqual(targets.resolve(REPO, self.base, direct, ""), [])
        self.assertEqual(targets.resolve(REPO, direct, direct, ""), [])

    def test_multiple_merges_and_manual(self):
        first = self.commit("squashed")
        rebased = self.commit("rebased commit 1")
        end = self.commit("rebased commit 2")
        direct = self.commit("direct commit")
        self.stub({first: [1], rebased: [2], end: [2], direct: [1, 3]},
                  {1: self.record(first), 2: self.record(end), 3: self.record(direct, repo="fork/SoundTrace")})
        self.assertEqual(targets.resolve(REPO, self.base, direct, ""), [first, end])
        self.assertEqual(targets.resolve(REPO, "0" * 40, direct, ""), [first, end])
        self.assertEqual(targets.resolve(REPO, "", "", "2"), [end])
        self.assertEqual(targets.resolve(REPO, end, direct, ""), [])
        with self.assertRaisesRegex(ValueError, "merged into main"):
            targets.resolve(REPO, "", "", "3")

    def test_manual_rejects_sha_off_main(self):
        other = self.commit("side branch only")
        self.git("update-ref", "refs/remotes/origin/main", self.base)
        self.stub({}, {1: self.record(other)})
        with self.assertRaisesRegex(ValueError, "first-parent"):
            targets.resolve(REPO, "", "", "1")

    def test_retries_delayed_association(self):
        merged = self.commit("normal merge")
        self.start_patch(patch.object(targets, "associated", side_effect=[[], [1]]))
        self.start_patch(patch.object(targets, "pr_end", return_value=merged))
        self.assertEqual(targets.resolve(REPO, self.base, merged, ""), [merged])

    def test_retries_api_404(self):
        missing = subprocess.CompletedProcess([], 1, "", "gh: Not Found (HTTP 404)")
        ready = subprocess.CompletedProcess([], 0, "ok", "")
        with patch.object(targets.subprocess, "run", side_effect=[missing, ready]):
            self.assertEqual(targets.github("repos/example/test/pulls/1", ".number"), "ok")


if __name__ == "__main__":
    unittest.main()
