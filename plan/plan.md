# Plan: dynamic registrations are resolved only for configurations with a static collection

## Branches

- `Tharga/MongoDB`: `fix/dynamic-registration-lookup` (from `origin/master` `5bb2745`)

## Steps

- [~] 1. Tests first: case 1 (no static collection), case 2 (a scanned collection in a configuration without a static
      collection), the non-MongoDB connection string pin, and the CI-level context test. See them fail for the right
      reason (red).
- [ ] 2. Fix the contexts in `GetLookups` and skip a configuration that cannot build a collection. Tests green on
      net10.0 and net11.0.
- [ ] 3. Verify: mutations (contexts back to static-only; no skip) turn the tests red; Release build with 0 warnings;
      the full suite and the CI set on both frameworks.
- [ ] 4. Close out: archive `feature.md` with an Outcome to `done/dynamic-registration-lookup.md`, add the Done entry,
      remove `plan/`, commit, then push and open the PR (with approval).

## Notes

- #234's text is broader than the bug: in a configuration without a static collection, a used dynamic collection is
  classified through its entity type; only scanned ones are not. A host with no static collection at all is where
  everything is `NotInCode`.
