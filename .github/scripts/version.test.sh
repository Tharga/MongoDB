#!/usr/bin/env bash
# Tests for version.sh, run by the build job. Works in throwaway repositories under a temp folder and touches
# nothing else. Usage: bash .github/scripts/version.test.sh
set -uo pipefail

SCRIPT="$(dirname "$(readlink -f "${BASH_SOURCE[0]}")")/version.sh"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

export GIT_AUTHOR_NAME=test GIT_AUTHOR_EMAIL=test@example.invalid
export GIT_COMMITTER_NAME=test GIT_COMMITTER_EMAIL=test@example.invalid
export GIT_CONFIG_NOSYSTEM=1 HOME="$TMP"
export MAJOR_MINOR=2.23

fails=0
check() { # check <name> <expected> <actual>
  if [ "$2" = "$3" ]; then echo "ok    $1"; else echo "FAIL  $1: expected '$2', got '$3'"; fails=$((fails + 1)); fi
}

in_repo() { # in_repo <repo> <command...>: runs a command with git pointed at the repo
  local repo="$1"; shift
  GIT_DIR="$repo/.git" GIT_WORK_TREE="$repo" "$@"
}

# claim <repo> <sha> <kind> <packed> [artifacts]: sets STATUS, LOG and OUT (what was written to GITHUB_OUTPUT)
claim() {
  local repo="$1" sha="$2"; shift 2
  local out="$TMP/output"
  : > "$out"
  LOG=$(GITHUB_SHA="$sha" GITHUB_OUTPUT="$out" in_repo "$repo" bash "$SCRIPT" claim "$@" 2>&1)
  STATUS=$?
  OUT=$(tr '\n' ' ' < "$out")
}

origin_tag() { # the commit a tag points at on origin, or "none"
  git --git-dir="$TMP/origin.git" rev-parse -q --verify "refs/tags/$1^{commit}" 2>/dev/null || echo none
}

# --- next ------------------------------------------------------------------------------------------------------

N="$TMP/next"
git init -q "$N"
in_repo "$N" git commit -q --allow-empty -m one
next() { in_repo "$N" bash "$SCRIPT" next "$1" 2>&1; }
tag() { in_repo "$N" git tag "$1"; }

check "next release, no tags: first of the minor" "2.23.0" "$(next release)"
tag 2.22.0; tag 2.22.7; tag 2.23.0-pre.1; tag 2.230.4
check "next release ignores other minors and pre-release tags" "2.23.0" "$(next release)"
tag 2.23.0
check "next release after 2.23.0" "2.23.1" "$(next release)"
tag 2.23.9; tag 2.23.10
check "next release sorts patch numbers as numbers" "2.23.11" "$(next release)"
check "next prerelease, none of the base yet" "2.23.11-pre.1" "$(next prerelease)"
for n in 1 2 3 4 5 6 7 8 9 10; do tag "2.23.11-pre.$n"; done
tag 2.23.10-pre.40
check "next prerelease sorts counters as numbers, ignores other bases" "2.23.11-pre.11" "$(next prerelease)"
next nonsense > /dev/null; check "next refuses an unknown kind" "2" "$?"

# --- claim -----------------------------------------------------------------------------------------------------

# origin with 2.22.0 on the first commit and two later merges, A then B, the way master looked on 2026-12-21
# when the runs for both merges had built 2.23.0 and were waiting for approval.
git init -q --bare "$TMP/origin.git"
W="$TMP/work"
git clone -q "$TMP/origin.git" "$W" 2> /dev/null
in_repo "$W" git commit -q --allow-empty -m base
in_repo "$W" git tag 2.22.0
in_repo "$W" git commit -q --allow-empty -m "merge A"
A=$(in_repo "$W" git rev-parse HEAD)
in_repo "$W" git commit -q --allow-empty -m "merge B"
B=$(in_repo "$W" git rev-parse HEAD)
in_repo "$W" git push -q origin HEAD:refs/heads/master refs/tags/2.22.0 2> /dev/null

# Each run has its own checkout, taken before the other published anything.
git clone -q "$TMP/origin.git" "$TMP/run-a" 2> /dev/null
git clone -q "$TMP/origin.git" "$TMP/run-b" 2> /dev/null

claim "$TMP/run-a" "$A" release 2.23.0
check "claim: the next version is claimed" "0" "$STATUS"
check "claim: the tag is on the commit that was built" "$A" "$(origin_tag 2.23.0)"
check "claim: outputs, previous tag empty for the first of a minor" "version=2.23.0 previous_tag= " "$OUT"

claim "$TMP/run-b" "$B" release 2.23.0
check "claim: a stale run that built the same version fails" "1" "$STATUS"
check "claim: the stale run leaves the tag where it was" "$A" "$(origin_tag 2.23.0)"
check "claim: the stale run writes no outputs" "" "$OUT"
case "$LOG" in *"Re-run all jobs"*2.23.1*) said=yes ;; *) said=no ;; esac
check "claim: the stale run says what to do and which version a rebuild gets" "yes" "$said"

claim "$TMP/run-a" "$A" release 2.23.0
check "claim: a re-run of the run that claimed it goes on" "0" "$STATUS"
check "claim: re-run outputs" "version=2.23.0 previous_tag= " "$OUT"

claim "$TMP/run-b" "$B" release 2.23.1
check "claim: run B rebuilt as 2.23.1 claims it" "0" "$STATUS"
check "claim: 2.23.1 is on B" "$B" "$(origin_tag 2.23.1)"
check "claim: previous tag for the release notes" "version=2.23.1 previous_tag=2.23.0 " "$OUT"

claim "$TMP/run-b" "$B" release 2.23.1
check "claim: re-run keeps the previous tag below its own version" "version=2.23.1 previous_tag=2.23.0 " "$OUT"

claim "$TMP/run-b" "$B" release 2.23.5
check "claim: a version that is neither next nor tagged fails" "1" "$STATUS"
check "claim: and creates no tag" "none" "$(origin_tag 2.23.5)"

claim "$TMP/run-a" "$A" release 2.23.1
check "claim: an older run that built a version since published elsewhere fails" "1" "$STATUS"

# Artifacts: every package must carry the version this run built; checked before anything is claimed.
P="$TMP/packages"
mkdir -p "$P"
claim "$TMP/run-b" "$B" release 2.23.2 "$P"
check "claim: an empty artifacts folder fails" "1" "$STATUS"
touch "$P/Tharga.MongoDB.2.23.2.nupkg" "$P/Tharga.MongoDB.2.23.2.snupkg" "$P/Tharga.MongoDB.Blazor.2.23.1.nupkg"
claim "$TMP/run-b" "$B" release 2.23.2 "$P"
check "claim: a package with another version fails" "1" "$STATUS"
check "claim: and claims nothing" "none" "$(origin_tag 2.23.2)"
mv "$P/Tharga.MongoDB.Blazor.2.23.1.nupkg" "$P/Tharga.MongoDB.Blazor.2.23.2.nupkg"
touch "$P/Tharga.MongoDB.Mcp.12.23.2.nupkg"
claim "$TMP/run-b" "$B" release 2.23.2 "$P"
check "claim: a version that only ends the same way is not a match" "1" "$STATUS"
rm "$P/Tharga.MongoDB.Mcp.12.23.2.nupkg"
claim "$TMP/run-b" "$B" release 2.23.2 "$P"
check "claim: matching packages pass" "0" "$STATUS"
check "claim: 2.23.2 claimed" "$B" "$(origin_tag 2.23.2)"

# Pre-releases: two pull request runs that built the same -pre.N.
claim "$TMP/run-a" "$A" prerelease 2.23.3-pre.1
check "claim prerelease: the next one is claimed" "0" "$STATUS"
check "claim prerelease: tag on the commit that was built" "$A" "$(origin_tag 2.23.3-pre.1)"
claim "$TMP/run-b" "$B" prerelease 2.23.3-pre.1
check "claim prerelease: a stale run fails" "1" "$STATUS"
claim "$TMP/run-a" "$A" prerelease 2.23.3-pre.1
check "claim prerelease: a re-run goes on" "0" "$STATUS"
check "claim prerelease: outputs" "version=2.23.3-pre.1 previous_tag= " "$OUT"

# Two runs approved at the same moment: the other run's tag lands between this run's fetch and its push. A
# pre-receive hook on origin plays the other run: it creates the tag on A, then refuses this push. (Git keeps a
# pre-receive hook from updating refs while the pushed objects are in quarantine; A is already on origin, so the
# hook can step out of it.)
HOOK="$TMP/origin.git/hooks/pre-receive"
printf '#!/bin/sh\nenv -u GIT_QUARANTINE_PATH git update-ref refs/tags/2.23.3 %s\nexit 1\n' "$A" > "$HOOK"
chmod +x "$HOOK"
claim "$TMP/run-b" "$B" release 2.23.3
check "claim race: the run whose push lost fails" "1" "$STATUS"
check "claim race: the winner's tag stays" "$A" "$(origin_tag 2.23.3)"
case "$LOG" in *"already published from commit ${A:0:7}"*) said=yes ;; *) said=no ;; esac
check "claim race: it says which commit has the version" "yes" "$said"
check "claim race: no outputs" "" "$OUT"

printf '#!/bin/sh\nexit 1\n' > "$HOOK"
claim "$TMP/run-b" "$B" release 2.23.4
check "claim: a push refused for another reason fails" "1" "$STATUS"
case "$LOG" in *"Could not push the tag 2.23.4"*) said=yes ;; *) said=no ;; esac
check "claim: and says the tag could not be pushed" "yes" "$said"
check "claim: and leaves no tag" "none" "$(origin_tag 2.23.4)"
rm "$HOOK"

claim "$TMP/run-a" "$A" nonsense 2.23.3
check "claim refuses an unknown kind" "2" "$STATUS"

echo
if [ "$fails" -gt 0 ]; then echo "$fails failed"; exit 1; fi
echo "all passed"
