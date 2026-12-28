# Plan: the monitor loses a collection that is not in the default database

## Branches

- `Tharga/MongoDB`: `fix/monitor-tenant-collection-lookup` (from `origin/master` `f641cd2`)

## Steps

- [x] 1. Reproduce. A probe against the local MongoDB (not committed) showed `GetInstanceAsync` returning null for a
      tenant-database collection after a Clean, and the monitor dropping its entry. Filed as #231.
- [x] 2. Tests first: the tenant collection after a Clean, the tenant collection dropped while the default database
      has the same name, and the default-database pins. See the tenant cases fail for the right reason (red).
      `MonitorTenantCollectionLookupTests`, 5 tests, `Category=Database`. Red: the 3 tenant cases failed (null where
      the entry was expected, a stale entry where null was); the 2 pins passed. Probe deleted.
      Finding (separate issue): `GetLookups` resolves dynamic registrations only for configurations that have a
      static collection (`GetDynamicRegistrations(staticLookup.Select(...))`), so in a configuration with no static
      collection every dynamic collection is `NotInCode` and Clean refuses it. The tests register a static collection
      too, as a normal host has.
- [x] 3. Fix `GetInstanceAsync` to check the collection's own database. Tests green on net10.0 and net11.0.
      `GetCollectionsWithMetaAsync(fingerprint.DatabaseName, collectionNameFilter, includeDetails: false).AnyAsync()`.
      5 of 5 on both frameworks.
- [x] 4. Page: upsert `CollectionInfoCache` in `ApplyCollectionInfoAsync`. Check in the browser with the sample host
      (clean a tenant collection, refresh, the Clean column stays filled).
      Upsert only once the cache is in use (`!InfoCache.IsEmpty`), so a lone entry is never taken for the whole list.
      Browser check on `Tharga.TemplateBlazor.Web` with two temporary changes, reverted afterwards: `{part}` in the
      Core connection string, and `DatabasePart = "TenantA"` on the weather collections.
      - Original code: a tenant collection whose name also exists in the default database kept its Clean (the wrong
        check happened to pass). One whose name exists only in the tenant database had no document count, size or
        Clean on the page; opening it showed `NotInCode` with Clean disabled, because the row refresh had made the
        monitor forget it and the dialog rebuilt it without its type.
      - With both fixes: a fresh tenant collection, cleaned, then the page refreshed: the row showed its Clean at
        once and kept it after the row refresh; document count and size filled in.
      Other limits seen, not changed here: the page draws from the shared cache, so a collection created while no
      monitor page is open is not listed until a restart; and a `NotInCode` entry saved by the dialog stays so after a
      restart until the collection is used.
- [x] 5. Verify: mutations turn the tests red; Release build with 0 warnings; the full suite and the CI set
      (`--filter-not-trait "Category=Database"`) on both frameworks.
      First run: `Issue185SchemaDriftTests.GetInstanceAsync_EnrichesCachedEntry_WithCleanInfoFromDatabase` failed (also
      in the CI set). It mocked `DoesCollectionExist`; now it mocks `GetCollectionsWithMetaAsync` for `TestDb` only,
      which also pins the database. Mutation (check in the default database): that test and the 3 tenant tests fail,
      the 4 pins pass. Release build: 0 warnings. Full suite: 2,246 (both frameworks), 0 failed, 16 skipped. CI set:
      1,328, 0 failed.
- [~] 6. Close out: archive `feature.md` with an Outcome to `done/monitor-tenant-collection-lookup.md`, add the Done
      entry, remove `plan/`, commit, then push and open the PR (with approval).

## Notes

- The probe is `Tharga.MongoDB.Tests/ProbeCleanTests.cs`, untracked. Its tenant case becomes the first test in
  step 2; delete the probe then.
