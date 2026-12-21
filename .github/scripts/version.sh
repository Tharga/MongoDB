#!/usr/bin/env bash
# The package version for CI, from the repository's tags. MAJOR_MINOR (e.g. 2.23) comes from the workflow.
#
#   version.sh next <release|prerelease>
#     Prints the version a build packs now: MAJOR_MINOR.<patch>, one above the newest MAJOR_MINOR.<patch> tag
#     (.0 when there is none); for a pre-release, that version with -pre.<n>, one above the newest such tag.
#
#   version.sh claim <release|prerelease> <packed> [artifacts-folder]
#     Run by a publishing job before it publishes anything. A build packs its version when it runs, but the
#     publishing job runs later, after an approval, and another run may have published that version in between.
#     Its packages would then be skipped on nuget.org as duplicates, and its changes would never ship. So the job
#     claims the version by pushing its tag, at the commit that was built (GITHUB_SHA). The server refuses a tag
#     that already exists, so of two runs that packed the same version only one gets it.
#       - <packed> is the next version: tag it and push the tag.
#       - <packed> is already tagged on this commit: a re-run of this run. Go on; publishing again is safe.
#       - otherwise the run is stale: fail, before anything is published.
#     With an artifacts folder, every *.nupkg in it must carry <packed>.
#     Writes version= and previous_tag= (where the release notes start) to GITHUB_OUTPUT.
set -euo pipefail

: "${MAJOR_MINOR:?MAJOR_MINOR is not set}"

usage() {
  echo "usage: version.sh next <release|prerelease>" >&2
  echo "       version.sh claim <release|prerelease> <packed> [artifacts-folder]" >&2
  exit 2
}

fail() {
  echo "::error::$*"
  exit 1
}

escape() { # a literal for use in a regular expression
  printf '%s' "$1" | sed 's/[.[\*^$+?(){}|]/\\&/g'
}

# The newest MAJOR_MINOR.<patch> tag, or with a patch number, the newest one below it.
latest_release_tag() {
  local below="${1:-}" tag pattern
  pattern="^$(escape "$MAJOR_MINOR")\.([0-9]+)$"
  while IFS= read -r tag; do
    [[ "$tag" =~ $pattern ]] || continue
    if [ -z "$below" ] || [ "${BASH_REMATCH[1]}" -lt "$below" ]; then
      echo "$tag"
      return
    fi
  done < <(git tag -l "${MAJOR_MINOR}.*" --sort=-v:refname)
}

next_release() {
  local latest
  latest="$(latest_release_tag)"
  if [ -z "$latest" ]; then
    echo "${MAJOR_MINOR}.0"
  else
    echo "${MAJOR_MINOR}.$((${latest##*.} + 1))"
  fi
}

next_prerelease() {
  local base tag pattern counter=0
  base="$(next_release)-pre"
  pattern="^$(escape "$base")\.([0-9]+)$"
  while IFS= read -r tag; do
    if [[ "$tag" =~ $pattern ]]; then
      counter="${BASH_REMATCH[1]}"
      break
    fi
  done < <(git tag -l "${base}.*" --sort=-v:refname)
  echo "${base}.$((counter + 1))"
}

tag_commit() { # the commit a tag points at, or nothing
  git rev-parse -q --verify "refs/tags/$1^{commit}" 2> /dev/null || true
}

stale() { # stale <packed> <commit that has it> <next version>
  fail "This run built $1, but $1 was already published from commit ${2:0:7}. Publishing these packages would" \
    "skip every one as a duplicate on nuget.org, so the changes in this run would never ship. Approve a newer" \
    "run instead, or use \"Re-run all jobs\" on this run to build the next version ($3)."
}

check_artifacts() { # check_artifacts <folder> <packed>
  local pkg name found=0
  for pkg in "$1"/*.nupkg; do
    [ -e "$pkg" ] || continue
    found=1
    name="$(basename "$pkg")"
    # The version follows the package id after a dot, so a different version that merely ends the same way
    # (12.23.2 for 2.23.2) has a digit, not a dot, in front of it.
    case "$name" in
      *".$2.nupkg") ;;
      *) fail "$name does not carry $2, the version this run built." ;;
    esac
  done
  [ "$found" = 1 ] || fail "There are no packages in $1."
}

claim() {
  local kind="$1" packed="$2" artifacts="${3:-}" sha next tagged previous=""
  sha="${GITHUB_SHA:?GITHUB_SHA is not set}"
  : "${GITHUB_OUTPUT:?GITHUB_OUTPUT is not set}"

  [ -z "$artifacts" ] || check_artifacts "$artifacts" "$packed"

  git fetch --quiet --force --tags origin
  next="$("next_$kind")"
  tagged="$(tag_commit "$packed")"

  if [ -n "$tagged" ]; then
    [ "$tagged" = "$sha" ] || stale "$packed" "$tagged" "$next"
    echo "::notice::$packed is already tagged on this commit, so this is a re-run of this run. Publishing again;" \
      "packages already on nuget.org are skipped."
  elif [ "$packed" = "$next" ]; then
    git tag "$packed" "$sha"
    if ! git push --quiet origin "refs/tags/$packed"; then
      # Another run pushed the same tag after our fetch, or the push itself failed.
      git tag -d "$packed" > /dev/null
      git fetch --quiet --force --tags origin
      tagged="$(tag_commit "$packed")"
      [ -n "$tagged" ] || fail "Could not push the tag $packed."
      [ "$tagged" = "$sha" ] || stale "$packed" "$tagged" "$("next_$kind")"
    fi
    echo "Claimed $packed for commit $sha."
  else
    fail "This run built $packed, but the next version is $next. Use \"Re-run all jobs\" to build it again."
  fi

  if [ "$kind" = release ]; then
    previous="$(latest_release_tag "${packed##*.}")"
  fi
  echo "version=$packed" >> "$GITHUB_OUTPUT"
  echo "previous_tag=$previous" >> "$GITHUB_OUTPUT"
}

case "${1:-}" in
  next)
    [ "$#" -eq 2 ] || usage
    case "$2" in release | prerelease) "next_$2" ;; *) usage ;; esac
    ;;
  claim)
    [ "$#" -eq 3 ] || [ "$#" -eq 4 ] || usage
    case "$2" in release | prerelease) claim "$2" "$3" "${4:-}" ;; *) usage ;; esac
    ;;
  *) usage ;;
esac
