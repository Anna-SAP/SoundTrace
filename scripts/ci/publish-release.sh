#!/usr/bin/env bash
# Runs in the serialized publish job with contents:write. Upload before making the release visible.
set -euo pipefail

repo="repos/${GH_REPO:?}"
tag="v${VERSION:?}"
zip=dist/SoundTrace-win-x64.zip
asset=${zip##*/}
printf '%s  %s\n' "${DIGEST:?}" "$zip" | sha256sum --check -
[[ "$(git rev-parse HEAD)" == "${MERGE_SHA:?}" ]]
if git show-ref --verify --quiet "refs/tags/$tag"; then
  if [[ "$(git rev-parse "refs/tags/$tag^{commit}")" != "$MERGE_SHA" ]]; then
    echo "Tag $tag already identifies a different commit." >&2
    exit 1
  fi
fi

# Listing includes drafts. A failed upload/publish can resume the same draft on a rerun.
releases=$(gh api --paginate "$repo/releases?per_page=100" | jq -cs 'add // []')
release=$(jq -c --arg tag "$tag" '.[] | select(.tag_name == $tag)' <<< "$releases")
if [[ -n "$release" ]]; then
  if [[ "$(jq -r .draft <<< "$release")" == false ]]; then
    git rev-parse --verify "refs/tags/$tag^{commit}" >/dev/null
    # Rebuilt ZIP timestamps can differ. Check the checksum recorded at first publication.
    jq -e --arg name "$asset" '
      (.body // "") as $notes | any(.assets[];
        .name == $name and .state == "uploaded" and .size > 0 and
        (.digest | test("^sha256:[a-f0-9]{64}$")) and
        (.digest as $digest | ($notes | contains("sha256:") | not) or ($notes | contains($digest))))
    ' <<< "$release" >/dev/null
    echo "$tag already has a published installer for $MERGE_SHA."
    exit 0
  fi
  [[ "$(jq -r .target_commitish <<< "$release")" == "$MERGE_SHA" ]]
else
  release=$(gh api --method POST "$repo/releases" -f tag_name="$tag" -f target_commitish="$MERGE_SHA" \
    -f name="SoundTrace $VERSION" -F draft=true \
    -f body='下载下方的 SoundTrace-win-x64.zip，完整解压后双击 Install.cmd。安装包适用于 Windows 11 x64，包含 .NET 桌面运行时。')
fi
id=$(jq -er .id <<< "$release")
gh release upload "$tag" "$zip" --repo "$GH_REPO" --clobber
gh api "$repo/releases/$id/assets" | jq -e --arg name "$asset" --arg digest "sha256:$DIGEST" \
  --argjson size "$(stat -c %s "$zip")" \
  'any(.[]; .name == $name and .state == "uploaded" and .size == $size and .digest == $digest)' >/dev/null

# An older merge can finish its build later. Keep the higher version as Latest.
latest=$(jq -r '.[] | select(.draft == false and .prerelease == false) | .tag_name' <<< "$releases" |
  sed -nE '/^v[0-9]+\.[0-9]+\.[0-9]+$/p' | sort -V | tail -1)
make_latest=false
if [[ "$(printf '%s\n' "$latest" "$tag" | sort -V | tail -1)" == "$tag" ]]; then
  make_latest=true
fi
body=$(jq -r '.body // ""' <<< "$release")
notes=$(printf '%s\n\n%s\n' "$body" "$asset · sha256:$DIGEST")
gh api --method PATCH "$repo/releases/$id" -F draft=false -f make_latest="$make_latest" -f body="$notes" --jq '.html_url'
