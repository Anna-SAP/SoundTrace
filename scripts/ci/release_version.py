"""Print the stable release version for a merged PR's final commit on main."""

import re
import subprocess
import sys


# A stable SemVer tag has three numeric components without leading zeroes.
VERSION_TAG = re.compile(r"tag: refs/tags/v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)")


def output(*args):
    # Inherit stderr so gh/git authentication and checkout errors reach the Actions log.
    return subprocess.check_output(args, encoding="utf-8").splitlines()


def find_anchor(target):
    if not re.fullmatch(r"(?:[0-9a-f]{40}|[0-9a-f]{64})", target):
        raise ValueError("Expected a full lowercase merge commit SHA.")
    history = output("git", "log", "--first-parent", "--decorate=full",
                     "--decorate-refs=refs/tags/v*", "--format=%H %D", "refs/remotes/origin/main")
    interval = []
    found = False
    for line in history:
        sha, _, decorations = line.partition(" ")
        if sha == target:
            found = True
        if not found:
            continue
        versions = []
        for decoration in decorations.split(", "):
            tag = VERSION_TAG.fullmatch(decoration)
            if tag:
                versions.append(tuple(map(int, tag.groups())))
        if versions:
            return max(versions), interval
        interval.append(sha)
    if not found:
        raise ValueError("Merge SHA is outside the first-parent history of origin/main.")
    raise ValueError("No stable vX.Y.Z anchor tag found. Fetch the full main history and tags.")


def merged_ends(sha):
    # The endpoint can associate every rebased commit with the same PR. Its
    # final merge_commit_sha is the single release boundary for all merge methods.
    return output("gh", "api", "--paginate", f"repos/{{owner}}/{{repo}}/commits/{sha}/pulls?per_page=100",
                  "--jq", '.[] | select(.merged_at != null and .base.ref == "main") | .merge_commit_sha')


def release_version(target):
    (major, minor, patch), interval = find_anchor(target)
    count = len(interval)
    if count > 1:
        ends = set()
        for sha in interval:
            ends.update(merged_ends(sha))
        if target not in ends:
            raise ValueError("GitHub has not reported this commit as the end of a merged PR into main.")
        count = len(ends.intersection(interval))
    # If the sole change follows the anchor directly, the caller already verified
    # that the event is a merged PR. No GitHub request is needed for this case.
    return f"{major}.{minor}.{patch + count}"


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit("Usage: python scripts/ci/release_version.py <merge_sha>")
    try:
        print(release_version(sys.argv[1]))
    except (OSError, subprocess.CalledProcessError, ValueError) as exc:
        sys.exit(str(exc))
