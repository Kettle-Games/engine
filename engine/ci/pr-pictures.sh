#!/usr/bin/env bash
# Before-and-after pictures of every scene a pull request changes. Run by the `pictures` job in engine.yml:
#  - the pictures go to OUT (the job uploads that folder as the run's `scene-pictures` artifact);
#  - the job summary lists the changed scenes in plain words and points to the artifact;
#  - one comment on the pull request (updated on each push) says the same and links to the run.
# Nothing is pushed and no branch is made: the job needs pull-requests: write and contents: read only.
#   needs: GH_TOKEN, REPO (owner/name), PR (number), BASE (base branch), RUN_URL, OUT; run from the repository root.
set -euo pipefail
base=$(git merge-base "origin/$BASE" HEAD)
mkdir -p "$OUT"
words=$(mktemp)
shown=0
for project in engine/games/*/; do
  [ -f "$project/kettle.project.json" ] || continue
  name=$(basename "$project")
  # only projects whose files changed
  git diff --quiet "$base" HEAD -- "$project" && continue
  dotnet run --project engine/hosts/Editor --no-build -- pictures --project "$project" --from "$base" --to HEAD \
    --out "$OUT/$name" --markdown "$OUT/$name.md"
  grep -q '!\[' "$OUT/$name.md" && shown=1
  # the words only: the pictures themselves are in the artifact
  grep -v '^!\[' "$OUT/$name.md" >> "$words"
done
range="\`kettle pictures --from $(git rev-parse --short "$base") --to $(git rev-parse --short HEAD)\`"

if [ -n "${GITHUB_STEP_SUMMARY:-}" ]; then
  { echo "## Scene pictures"; cat "$words"
    if [ "$shown" = 1 ]; then echo; echo "Before, after and side-by-side pictures: the **scene-pictures** artifact of this run."
    else echo "No scene changed."; fi
    echo; echo "_Made with $range._"; } >> "$GITHUB_STEP_SUMMARY"
fi

existing=$(gh api "repos/$REPO/issues/$PR/comments?per_page=100" --jq '.[] | select(.body | startswith("<!-- kettle-pictures -->")) | .id' | head -1)
if [ "$shown" = 0 ] && [ -z "$existing" ]; then echo "no scene changed: no comment"; exit 0; fi
body=$(mktemp)
{ echo "<!-- kettle-pictures -->"; cat "$words"
  if [ "$shown" = 1 ]; then echo; echo "Pictures of each changed scene (before, after, side by side): [the run's scene-pictures artifact]($RUN_URL)."
  else echo "No scene changes any more."; fi
  echo; echo "_Made with $range._"; } > "$body"
if [ -n "$existing" ]; then gh api -X PATCH "repos/$REPO/issues/comments/$existing" -F body=@"$body" >/dev/null
else gh api "repos/$REPO/issues/$PR/comments" -F body=@"$body" >/dev/null; fi
echo "comment posted"
