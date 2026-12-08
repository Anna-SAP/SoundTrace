import importlib.util
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

SCRIPT = Path(__file__).resolve().parents[2] / "scripts" / "ci" / "release_version.py"
spec = importlib.util.spec_from_file_location("release_version", SCRIPT)
release = importlib.util.module_from_spec(spec)
spec.loader.exec_module(release)


class VersionTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        previous = os.getcwd()
        os.chdir(tmp.name)
        self.addCleanup(os.chdir, previous)
        self.git("init", "-b", "main")
        self.git("config", "user.email", "test@example.invalid")
        self.git("config", "user.name", "Release test")
        self.git("config", "commit.gpgsign", "false")
        self.git("config", "tag.gpgSign", "false")
        self.base = self.commit("baseline")
        self.git("tag", "-a", "v1.0.0", "-m", "baseline")

    def git(self, *args):
        return subprocess.check_output(["git", *args], encoding="utf-8", stderr=subprocess.PIPE).strip()

    def commit(self, name):
        self.git("commit", "--allow-empty", "-m", name)
        return self.git("rev-parse", "HEAD")

    def track_main(self):
        self.git("update-ref", "refs/remotes/origin/main", "main")

    def test_out_of_order_and_retries(self):
        # One squashed PR, direct work, a two-commit rebased PR, a regular merge.
        squash = self.commit("squash")
        self.commit("direct")
        rebase_first = self.commit("rebase first")
        rebase_end = self.commit("rebase last")
        self.git("tag", "v7.0.0-rc.1")
        self.git("tag", "v01.0.8")
        self.git("checkout", "-b", "feature")
        side = self.commit("feature work")
        self.git("tag", "v9.9.9")
        self.git("checkout", "main")
        self.commit("other direct work")
        self.git("merge", "--no-ff", "feature", "-m", "merge feature")
        merge = self.git("rev-parse", "HEAD")
        self.track_main()

        associations = {squash: [squash], rebase_first: [rebase_end],
                        rebase_end: [rebase_end], merge: [merge], side: [side]}
        with patch.object(release, "merged_ends", side_effect=lambda sha: associations.get(sha, [])):
            self.assertEqual(release.release_version(merge), "1.0.3")
            self.git("tag", "v1.0.3", merge)
            self.assertEqual(release.release_version(rebase_end), "1.0.2")
            self.git("tag", "v1.0.1", squash)
            self.assertEqual(release.release_version(rebase_end), "1.0.2")
            self.assertEqual(release.release_version(merge), "1.0.3")
            with self.assertRaisesRegex(ValueError, "outside"):
                release.release_version(side)

    def test_exact_tag_and_single_merge_need_no_api(self):
        next_sha = self.commit("the merged PR")
        self.track_main()
        with patch.object(release, "merged_ends", side_effect=AssertionError("Unexpected API call")):
            self.assertEqual(release.release_version(self.base), "1.0.0")
            self.assertEqual(release.release_version(next_sha), "1.0.1")

    def test_missing_merge_boundary_fails(self):
        self.commit("direct")
        target = self.commit("no PR found yet")
        self.track_main()
        with patch.object(release, "merged_ends", return_value=[]):
            with self.assertRaisesRegex(ValueError, "end of a merged PR"):
                release.release_version(target)


if __name__ == "__main__":
    unittest.main()
