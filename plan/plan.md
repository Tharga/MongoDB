# Plan: the Collections tab's shared cache follows the monitor without a page open

## Branches

- `Tharga/MongoDB`: `fix/collection-cache-without-page` (from `origin/master` `d1affda`)

## Steps

- [x] 1. Tests first: CI-level (access adds, drop removes, empty cache stays empty) and one real-host test (a new
      collection used with no page open is in the cache). See them fail for the right reason (red).
      - `MonitorCollectionInfoCacheTests` (5, CI level, factory events raised by hand on a mocked factory): access adds;
        empty cache stays empty (pin); drop removes only that collection (not the same name in another database); a
        remote report adds; a remote drop removes. `MonitorCollectionInfoCacheHostTests` (1, `Category=Database`):
        with the cache in use and no page, using a new collection puts it in the cache as `Dynamic`.
      - Red: 5 failed (cache not updated), the pin passed.
- [x] 2. Fix: the monitor subscribes to its own change and drop events at start and keeps `CollectionInfoCache` in step
      while it is in use; remove the page's duplicate upsert and remove. Tests green on net10.0 and net11.0.
      - `DatabaseMonitor.KeepCollectionInfoCacheInStep`, called from `Start` before the factory subscriptions;
        `IsDropped` (internal static) matches as the page does. `CollectionView` no longer writes on change or drop.
      - 16 of 16 on both frameworks with `CollectionInfoCacheTests` and `MonitorTenantCollectionLookupTests`.
- [x] 3. Verify: mutations (no subscription; no in-use guard) turn the tests red; Release build with 0 warnings; the
      full suite and the CI set; browser check on the sample app.
      - Mutations (each confirmed applied in the diff): no subscription, 5 failed and the pin passed; no in-use guard,
        only the pin failed; drop not matching on the database, only the drop test failed.
      - Release build 0 warnings (a first run hit a transient file lock on the sample's webcil step; the rebuild was
        clean). Full suite 2,290 (both frameworks): 0 failed, 16 skipped. CI set 1,354: 0 failed.
      - Browser check, `Tharga.TemplateBlazor.Web` on Jupiter: Collections tab opened (14 collections), then on Local
        Weather a new city was created and populated (its `<city>_Weather` collection created with no monitor page
        open). Back on the tab: 15 collections, the new one listed as `Dynamic` with 3 calls. Deleting the city (drop
        with no page open) took it back to 14. Documents and size of the new collection stay empty until its stats are
        refreshed, the same as when it appears with the page open.
- [~] 4. Close out: archive `feature.md` with an Outcome to `done/collection-cache-without-page.md`, add the Done entry,
      remove `plan/`, commit, then push and open the PR (with approval).

## Notes

- Chosen over a background rescan on every visit (#235's first option): no extra scans, which matters on a host with
  many tenant databases.
