# Plan: a filtered monitor scan

## Branches

- `Tharga/MongoDB`: `fix/filtered-scan` (from `origin/master` `3388b8b`)

## Steps

- [x] 1. Tests first: the full scan with a filter that misses the database name, the dynamic collection with its own
      name surviving a filtered scan, and the normal-scan pin. See them fail for the right reason (red).
      - `MonitorFilteredScanTests` (3, `Category=Database`, real host, monitor on, database `Tharga_FScan_<tag>` holds
        neither collection name). Red: the full scan returned nothing; the own-named dynamic collection was `Dynamic`
        before the filtered scan and `NotInCode` after it (the second fault confirmed by running); the pin passed.
- [x] 2. Fix: no database-name filter in `GetCollectionsFromAllDbs`; record the key before the filter in
      `GetCollectionsFromDb`. Tests green on net10.0 and net11.0.
      - 13 of 13 on both frameworks with the two other monitor test classes (`MonitorDynamicRegistrationLookupTests`,
        `MonitorTenantCollectionLookupTests`).
- [x] 3. Verify: each fix undone on its own turns its test red; Release build with 0 warnings; the full suite and the
      CI set.
      - Database-name filter back: only the full scan test failed. Key recorded after the filter: only the own-named
        collection test failed. Release build 0 warnings.
      - Full suite 2,278 (both frameworks): 0 failed, 16 skipped. CI set 1,344: 0 failed.
- [~] 4. Close out: archive `feature.md` with an Outcome to `done/filtered-scan.md`, add the Done entry, remove `plan/`,
      commit, then push and open the PR (with approval).

## Notes

- The second fault (a filtered scan forgets the collections it filtered out) is not in #236's text; commented on the
  issue, and the PR states it.
- `DatabaseMonitor.cs` is CRLF in the working copy, though Git Bash's `grep -c $'\r$'` reports 0: byte patterns for
  mutations need `\r\n`.
