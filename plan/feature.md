# Feature: a release run publishes the version it packed, or fails

Branch: `fix/release-version-claim`. Workflow-only change, no package change. GitHub issue: not filed yet (draft
shown 2026-12-21, waiting on the user's OK to post).

## Goal

The build job packs the NuGet packages with a version taken from the tags at build time. The release job runs
later, after a manual approval, downloads those packages, computes the version again from the tags at that time,
pushes the packages with `--skip-duplicate` and creates the GitHub release under the version it computed.

When two pushes to master wait for approval together, both build the same version. Approving both publishes the
first; for the second, every package push is skipped as a duplicate without an error, and the GitHub release is
created under the next number with the earlier version's packages attached. The second merge's changes never reach
nuget.org and the next release skips a number. Seen on 2026-12-21: the master runs for #215 and #216 both built
2.23.0.

Two more faults in the same steps:

- `gh release create` without a target creates the tag at master's head **at approval time**, not at the commit
  that was built. With a later merge in between, the tag points at code the packages do not contain.
- The prerelease job has the same race: two pull requests (or two pushes to one) waiting for approval build the
  same `-pre.N`.
- "Comment released version on merged PR" runs `if: always()`, so a failed release still comments "Released as vX".

## Decision

The publishing job **claims** the version before it publishes anything: it pushes the tag, pointing at the commit
that was built (`GITHUB_SHA`). A tag push is atomic on the server and is rejected when the tag exists, so of two
runs that packed the same version exactly one gets it. Then:

- Packed version is the next free one: tag it and publish.
- Packed version is already tagged on **this** commit: a re-run of this run (e.g. after a NuGet or GitHub outage).
  Publish again; `--skip-duplicate` covers what is already up, and an existing release counts as done.
- Packed version is already tagged on **another** commit, or a later version exists: the run is stale. Fail before
  publishing, saying which commit has the version and what to do (approve the newest run, or "Re-run all jobs" to
  build the next version).

A `concurrency` group is not needed for correctness once the tag is the lock, and its interaction with
environment approvals (a newer queued job cancels an older pending one) would add surprises. Not added.

The version logic lives in one script, `.github/scripts/version.sh` (`next` for the build, `claim` for the
publishing jobs), replacing the three inline copies, with a test script run in the build job.

## Scope

- `.github/scripts/version.sh`: `next <release|prerelease>`, `claim <release|prerelease> <packed> [artifacts]`.
- `.github/scripts/version.test.sh`: scenarios against a throwaway origin repository.
- `build.yml`:
  - build job: one "Compute version" step through the script; `outputs.version`; runs the script test.
  - release and prerelease jobs: "Claim version" replaces "Compute version"; `gh release create --verify-tag`.
  - The PR comment runs only when the NuGet push succeeded.
- Not in scope: the other Toolkit repositories share the workflow. They get the same change once this one has
  shipped, as a cross-project request.

## Acceptance criteria

- `next`: same results as today's inline logic (first of a minor is `.0`, other minors' tags and pre-release tags
  ignored, `-pre.10` sorts after `-pre.9`).
- `claim`, fresh: the tag is created on origin at the given commit; outputs `version` and `previous_tag`.
- `claim`, the 2026-12-21 case: a second run that packed the same version from another commit fails, and the tag
  is left where it was.
- `claim`, re-run on the same commit: succeeds.
- `claim` refuses artifacts whose file names carry another version, and an empty artifacts folder.
- Same for pre-release versions.
- CI green on the pull request; the first master run after merging releases through the new step.
