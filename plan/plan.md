# Plan: a filtered monitor scan

## Branches

- `Tharga/MongoDB`: `fix/filtered-scan` (from `origin/master` `3388b8b`)

## Steps

- [~] 1. Tests first: the full scan with a filter that misses the database name, the dynamic collection with its own
      name surviving a filtered scan, and the normal-scan pin. See them fail for the right reason (red).
- [ ] 2. Fix: no database-name filter in `GetCollectionsFromAllDbs`; record the key before the filter in
      `GetCollectionsFromDb`. Tests green on net10.0 and net11.0.
- [ ] 3. Verify: each fix undone on its own turns its test red; Release build with 0 warnings; the full suite and the
      CI set.
- [ ] 4. Close out: archive `feature.md` with an Outcome to `done/filtered-scan.md`, add the Done entry, remove `plan/`,
      commit, then push and open the PR (with approval).

## Notes

- The second fault (a filtered scan forgets the collections it filtered out) is not in #236's text; the PR states it.
