"""Resolve a push to main, or an explicit PR number, to merged release commits."""

import json
import os
import re
import subprocess
import sys
import time


SHA = re.compile(r"(?:[0-9a-f]{40}|[0-9a-f]{64})")
MAIN = "refs/remotes/origin/main"
# A push can be delivered before GitHub indexes its merged PR association.
DELAYS = (0, 2, 5)


def git(*args):
    return subprocess.check_output(["git", *args], encoding="utf-8").splitlines()


def github(path, query, paginate=False):
    cmd = ["gh", "api", path, "--jq", query]
    if paginate:
        cmd.append("--paginate")
    for delay in DELAYS:
        time.sleep(delay)
        result = subprocess.run(cmd, encoding="utf-8", capture_output=True)
        if result.returncode == 0:
            return result.stdout
        if not re.search(r"HTTP (404|408|429|5\d\d)\b", result.stderr):
            break
    raise RuntimeError(result.stderr.strip() or f"GitHub request failed: {path}")


def pr_end(repo, number):
    record = json.loads(github(f"repos/{repo}/pulls/{number}",
                               "{merged: .merged, base: .base.ref, repo: .base.repo.full_name, sha: .merge_commit_sha}"))
    if (record["merged"] is True and record["base"] == "main"
            and (record["repo"] or "").lower() == repo.lower() and SHA.fullmatch(record["sha"] or "")):
        return record["sha"]
    return None


def associated(repo, sha):
    text = github(f"repos/{repo}/commits/{sha}/pulls?per_page=100", ".[].number", paginate=True)
    return [int(number) for number in text.splitlines()]


def push_targets(repo, commits):
    eligible = set(commits)
    pending = list(commits)
    found = set()
    for delay in DELAYS:
        if not pending:
            break
        time.sleep(delay)
        records = {}
        unresolved = []
        for sha in pending:
            matches = set()
            for number in associated(repo, sha):
                if number not in records:
                    records[number] = pr_end(repo, number)
                if records[number] in eligible:
                    matches.add(records[number])
            found.update(matches)
            if not matches:
                unresolved.append(sha)
        pending = unresolved
    # Every commit in a rebased PR can point to one PR record. Emit only its
    # verified final SHA, once, in first-parent order.
    return [sha for sha in commits if sha in found]


def resolve(repo, before, after, number):
    if not re.fullmatch(r"[\w.-]+/[\w.-]+", repo, re.ASCII):
        raise ValueError("Set GH_REPO to the base owner/repository.")
    history = git("rev-list", "--first-parent", MAIN)
    if number:
        if not re.fullmatch(r"[1-9][0-9]*", number):
            raise ValueError("PR_NUMBER must be a positive integer.")
        end = pr_end(repo, int(number))
        if not end or end not in history:
            raise ValueError("This PR must be merged into main and its final commit present on main's first-parent chain.")
        return [end]
    if not SHA.fullmatch(before) or not SHA.fullmatch(after) or after not in history:
        raise ValueError("Expected valid BEFORE and AFTER hashes with AFTER on origin/main's first-parent chain.")
    if set(before) == {"0"}:
        # A branch creation has no prior tip. Use the most recent stable release
        # on this first-parent chain as the boundary if the repository has one.
        after_history = history[history.index(after):]
        stable_tags = git("tag", "--list", "v*")
        stable_tags = [t for t in stable_tags if re.fullmatch(r"v(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)", t)]
        anchors = {git("rev-parse", "--verify", f"refs/tags/{tag}^{{commit}}")[0] for tag in stable_tags}
        boundary = next((i for i, sha in enumerate(after_history) if sha in anchors), len(after_history))
        commits = list(reversed(after_history[:boundary]))
    else:
        commits = git("rev-list", "--first-parent", "--reverse", f"{before}..{after}")
    return push_targets(repo, commits)


if __name__ == "__main__":
    try:
        print(json.dumps(resolve(*(os.environ.get(key, "") for key in ("GH_REPO", "BEFORE", "AFTER", "PR_NUMBER"))),
                         separators=(",", ":")))
    except (OSError, ValueError, RuntimeError, subprocess.CalledProcessError) as error:
        sys.exit(str(error))
