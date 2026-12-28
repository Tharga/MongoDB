# Feature: the monitor loses a collection that is not in the default database (GitHub #231)

Branch: `fix/monitor-tenant-collection-lookup`, from `origin/master` (`f641cd2`). Version: a patch, from the tag (no
change to `MAJOR_MINOR`). No new public API.

## Goal

On the monitor's Collections tab, the Clean column of a collection in a tenant database (one named from a
`DatabasePart`) reads as never cleaned. Pressing Clean fills it in, and a page refresh empties it again. The `_clean`
marker is written correctly; two faults lose it on the way back to the page.

1. **The monitor checks the wrong database.** `DatabaseMonitor.GetInstanceAsync` (`DatabaseMonitor.cs:311`) checks
   that a cached collection still exists before reading its clean marker. The service comes from
   `GetMongoDbService(fingerprint)` (`:1979`), which builds a context from the configuration name only, and
   `DoesCollectionExist(fingerprint.CollectionName)` looks in that service's default database. For a collection in
   another database the check fails, so the monitor removes the entry from its cache and returns null. The next
   `GetInstancesAsync` then no longer scans that database, so the collection is missing until a restart reloads the
   persisted entries. The reverse also happens: if the default database has a collection of the same name, a
   collection dropped from the tenant database still reads as existing.
   The other per-collection calls (`RefreshStatsAsync`, `TouchAsync`, `LoadAndCacheAsync`, `UpdateIndexCacheAsync`)
   pass `DatabaseName` to `GetCollectionsWithMetaAsync` and are not affected.
2. **The page keeps its old copy.** `CollectionView` draws from the shared `CollectionInfoCache` first, then
   refreshes each row through `GetInstanceAsync`. `ApplyCollectionInfoAsync` (the change event, which is how the
   Clean result reaches the page) updates the row and the page's own snapshot but not that cache. So a refresh draws
   the copy from before the Clean. For a default-database collection the row refresh corrects it a moment later; for
   a tenant one it gets null (fault 1) and the row stays as it was.

Reproduced with a probe against the local MongoDB (not committed): after `CleanAsync` on a dynamic collection with
its part in the database name, `GetInstanceAsync` returned null, the entry was gone from the monitor's cache, and the
list no longer had the collection. After a restart it was listed with its Clean. Static and dynamic collections in
the default database kept their Clean throughout.

## Scope

1. **Monitor.** In `GetInstanceAsync`, check existence in `fingerprint.DatabaseName` with
   `GetCollectionsWithMetaAsync(fingerprint.DatabaseName, collectionNameFilter: fingerprint.CollectionName,
   includeDetails: false)`, which matches the name exactly and is what the other per-collection calls use. No change
   to the public `IMongoDbService` (a new member or parameter there would break implementers).
2. **Page.** `ApplyCollectionInfoAsync` also upserts the info into `CollectionInfoCache`, so a refresh draws the
   latest state.
3. **Tests** (local MongoDB, `Category=Database`, so CI skips them), written first:
   - A tenant-database collection, after `CleanAsync`: `GetInstanceAsync` returns it with its Clean, the monitor
     keeps its entry, and the next `GetInstancesAsync` lists it with its Clean.
   - A tenant-database collection dropped while a same-named collection exists in the default database:
     `GetInstanceAsync` returns null (the check now looks in the right database).
   - Pin: a default-database collection keeps its Clean, and one dropped from the default database returns null.
   - The page has no test project, so fault 2 is checked in the browser with the sample host: clean a tenant
     collection, refresh, the Clean column stays filled.

## Out of scope

- `GetCollectionsFromAllDbs` applies the text filter to database names as well as collection names, so a full scan
  with a filter skips every database whose name does not contain the filter. Odd, but separate; noted for an issue.
- `DoesCollectionExist(string)` on `IMongoDbService` keeps looking in the service's own database, as documented by
  its signature.
