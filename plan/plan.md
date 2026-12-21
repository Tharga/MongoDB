# Plan: release version claim

## Steps

- [x] 1. Script `.github/scripts/version.sh` and its test `.github/scripts/version.test.sh`; test red first
       against a stub, then green
- [x] 2. Wire `build.yml`: build job computes through the script and exposes `outputs.version`; release and
       prerelease jobs claim; `--verify-tag`; PR comment only after a successful push; run the script test in CI
- [~] 3. Verify: script test locally, YAML parses, CI on the pull request
- [ ] 4. Docs: nothing in the repo or in shared-instructions describes the release steps, so no doc change.
       Requests.md cross-project row for the other Toolkit repositories (with the user's OK)
- [ ] 5. Close-out. Correct the Done entries in `planned/README.md` and the `done/` archives: 2.22.1 was not
       released (unless the user approves the #214 run after all); 2.23.0 carries #214, #215 and #216

## Notes

- Step 1: red with the script missing (32 failed), then 35 green. Added two race cases afterwards: a pre-receive
  hook on the test origin creates the tag on the other commit and refuses the push (the "approved at the same
  moment" case, which a fetch-first check alone would miss), and a push refused for another reason. 42 green.
  Usage errors exit 2.
- Step 2: build job: one "Compute version" step (`version.sh next`), `outputs.version`, "Test the version script"
  right after checkout. Release and prerelease: "Claim version" (`version.sh claim <kind> <packed> ./artifacts`)
  replaces the inline copies; `gh release create --verify-tag`; release error text now says re-run the job (the
  tag is already in place). PR comment `if: always() && steps.push.outcome == 'success'`.
- No `concurrency` group: the tag push is the lock, and a concurrency group with approvals cancels an older
  pending job when a newer one queues.
- Repo has one ruleset (branch, master); no tag rules, so the tag push with `contents: write` is allowed.
- `next` against the real tags matches the old inline logic: 2.22 -> 2.22.1, 2.21 -> 2.21.2, 2.23 -> 2.23.1
  (2.23.0 had just been released).
- 2026-12-21, during the work: the user approved the #216 master run, so **2.23.0 shipped from 5f5b979 with #214,
  #215 and #216**. The #215 run (built 2.23.0) still waits: approving it under the old workflow creates a "2.23.1"
  release holding 2.23.0 packages, the flaw itself, so it must be cancelled. The #214 run (2.22.1) would publish
  correctly but tag master's head; recommended cancelled too.
- Old prerelease tags were created at master's head by `gh release create`; from now on they sit on the PR merge
  commit that was built.
