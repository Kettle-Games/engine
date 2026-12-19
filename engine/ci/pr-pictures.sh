#!/usr/bin/env bash
# Before-and-after pictures of every scene a pull request changes, posted as one comment on it (updated on each push).
# Run by the `pictures` job in engine.yml. The pictures go to the `kettle-pictures` branch (one folder per pull request)
# so the comment can show them; that branch holds nothing else.
#   needs: GH_TOKEN, REPO (owner/name), PR (number), BASE (base branch); run from the repository root.
set -euo pipefail
base=$(git merge-base "origin/$BASE" HEAD)
out=$(mktemp -d)
url="https://github.com/$REPO/raw/kettle-pictures/pr-$PR"
body="$out/comment.md"
echo "<!-- kettle-pictures -->" > "$body"
shown=0
for project in engine/games/*/; do
  [ -f "$project/kettle.project.json" ] || continue
  name=$(basename "$project")
  # only projects whose files changed
  git diff --quiet "$base" HEAD -- "$project" && continue
  dotnet run --project engine/hosts/Editor --no-build -- pictures --project "$project" --from "$base" --to HEAD \
    --out "$out/pictures/$name" --markdown "$out/$name.md" --image-url "$url/$name"
  cat "$out/$name.md" >> "$body"
  grep -q '!\[' "$out/$name.md" && shown=1
done
echo "_Pictures: \`kettle pictures --from $(git rev-parse --short "$base") --to $(git rev-parse --short HEAD)\`._" >> "$body"

existing=$(gh api "repos/$REPO/issues/$PR/comments?per_page=100" --jq '.[] | select(.body | startswith("<!-- kettle-pictures -->")) | .id' | head -1)
if [ "$shown" = 0 ] && [ -z "$existing" ]; then echo "no scene changed: no comment"; exit 0; fi

if [ "$shown" = 1 ]; then
  # the pictures, on their own branch (made empty the first time)
  work=$(mktemp -d)
  if git ls-remote --exit-code origin kettle-pictures >/dev/null 2>&1; then
    git clone -q --depth 1 --branch kettle-pictures "https://x-access-token:$GH_TOKEN@github.com/$REPO.git" "$work"
  else
    git init -q -b kettle-pictures "$work"
    git -C "$work" remote add origin "https://x-access-token:$GH_TOKEN@github.com/$REPO.git"
  fi
  rm -rf "$work/pr-$PR" && mkdir -p "$work/pr-$PR" && cp -r "$out/pictures/." "$work/pr-$PR/"
  git -C "$work" add -A
  git -C "$work" -c user.name="kettle pictures" -c user.email="actions@users.noreply.github.com" commit -q -m "pictures for #$PR" || true
  git -C "$work" push -q origin kettle-pictures
fi

if [ -n "$existing" ]; then gh api -X PATCH "repos/$REPO/issues/comments/$existing" -F body=@"$body" >/dev/null
else gh api "repos/$REPO/issues/$PR/comments" -F body=@"$body" >/dev/null; fi
echo "comment posted"
