#!/usr/bin/env bash
# Brings upstream Nearside (ramiejleh/Nearside) into the linux branch, then shows what to port.
#
#   linux/scripts/sync-upstream.sh            merge upstream/main, build, test, report
#   linux/scripts/sync-upstream.sh --report   only report what changed since the last sync
#
# The last merged upstream commit is the merge base of HEAD and upstream/main. The report lists
# upstream's commits since then that touch the Windows or Mac interface (features to port to
# linux/App, see linux/PORTING.md) and the bridge or engine (picked up automatically, but worth a
# look for new hooks or commands).
set -euo pipefail

root=$(git rev-parse --show-toplevel)
cd "$root"

git remote get-url upstream >/dev/null 2>&1 || git remote add upstream https://github.com/ramiejleh/Nearside.git
git fetch --quiet upstream

base=$(git merge-base HEAD upstream/main)
report() {
    local from=$1
    echo
    echo "== Upstream commits since $(git log -1 --format='%h %ad' --date=short "$from") =="
    git log --oneline --no-merges "$from"..upstream/main | cat
    for part in "windows/App:Windows interface (port to linux/App)" \
                "mac/Sources:Mac interface (features may need a Linux twin)" \
                "windows/Sources:the bridge and WindowsPlatform (check new hooks)" \
                "core:the engine (comes in by itself)" \
                "android:the phone app (comes in with the next release APK)"; do
        local path=${part%%:*} what=${part#*:}
        local commits
        commits=$(git log --oneline --no-merges "$from"..upstream/main -- "$path")
        [ -z "$commits" ] && continue
        echo
        echo "-- $what: $path --"
        echo "$commits"
        git diff --stat "$from" upstream/main -- "$path" | tail -n 30
    done
}

if [ "${1:-}" = "--report" ]; then
    report "$base"
    exit 0
fi

if [ -n "$(git status --porcelain --untracked-files=no)" ]; then
    echo "Commit or stash your changes first." >&2
    exit 1
fi

if [ "$base" = "$(git rev-parse upstream/main)" ]; then
    echo "Already up to date with upstream/main."
    exit 0
fi

report "$base"
echo
echo "== Merging upstream/main =="
if ! git merge --no-edit -m "Merge upstream/main into linux" upstream/main; then
    echo
    echo "Conflicts: resolve them (linux/PORTING.md lists the few upstream files the port edits)," >&2
    echo "then 'git commit' and run linux/scripts/build.sh." >&2
    exit 1
fi

echo
echo "== Building and testing =="
"$root/linux/scripts/build.sh"
(cd "$root/core" && swift test)
echo
echo "Merged and built. Port the interface changes listed above, then push: git push origin linux"
