# Plan: the monitor loses a collection that is not in the default database

## Branches

- `Tharga/MongoDB`: `fix/monitor-tenant-collection-lookup` (from `origin/master` `f641cd2`)

## Steps

- [x] 1. Reproduce. A probe against the local MongoDB (not committed) showed `GetInstanceAsync` returning null for a
      tenant-database collection after a Clean, and the monitor dropping its entry. Filed as #231.
- [ ] 2. Tests first: the tenant collection after a Clean, the tenant collection dropped while the default database
      has the same name, and the default-database pins. See the tenant cases fail for the right reason (red).
- [ ] 3. Fix `GetInstanceAsync` to check the collection's own database. Tests green on net10.0 and net11.0.
- [ ] 4. Page: upsert `CollectionInfoCache` in `ApplyCollectionInfoAsync`. Check in the browser with the sample host
      (clean a tenant collection, refresh, the Clean column stays filled).
- [ ] 5. Verify: mutations turn the tests red; Release build with 0 warnings; the full suite and the CI set
      (`--filter-not-trait "Category=Database"`) on both frameworks.
- [ ] 6. Close out: archive `feature.md` with an Outcome to `done/monitor-tenant-collection-lookup.md`, add the Done
      entry, remove `plan/`, commit, then push and open the PR (with approval).

## Notes

- The probe is `Tharga.MongoDB.Tests/ProbeCleanTests.cs`, untracked. Its tenant case becomes the first test in
  step 2; delete the probe then.
