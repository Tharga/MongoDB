# Feature: the Collections tab's shared cache follows the monitor without a page open (GitHub #235)

Branch: `fix/collection-cache-without-page`, from `origin/master` (`d1affda`). Version: a patch, from the tag. No new
public API.

## Goal

`CollectionView` draws from `CollectionInfoCache` (a singleton in the core package) when it is not empty, then
revalidates only the rows it has. Only an open page writes the monitor's changes into that cache
(`ApplyCollectionInfoAsync` upserts, `ApplyCollectionDroppedAsync` removes). So:

- A collection that first appears while no monitor page is open (the code uses a new tenant's collection, an agent
  reports one) reaches neither the cache nor a page. It is not listed until the process restarts or the collection
  cache is reset.
- Likewise, a collection dropped through the code while no page is open stays in the cache and is listed again.

## Scope

1. **The monitor keeps the cache in step.** In `DatabaseMonitor.Start`, resolve `CollectionInfoCache` and subscribe to
   the monitor's own `CollectionInfoChangedEvent` (upsert) and `CollectionDroppedEvent` (remove the matching entries,
   by database, collection and configuration as the page matches them). Only while the cache is in use (not empty),
   as the page does now, so a lone entry is never taken for the whole list. Subscribed at start, so the cache is
   updated before any page's handler runs. No extra database scans.
2. **One owner.** Remove the page's own upsert on change and remove on drop (the monitor does both now); the page keeps
   filling the cache from its full load and its revalidation.
3. **Tests first.**
   - CI level (mocked factory, as `DatabaseMonitorInvalidContextTests` builds the monitor): with the cache in use, a
     collection access adds the collection to the cache; a drop removes it; with the cache empty, an access leaves it
     empty.
   - Database level (real host): with the cache in use and no page, using a new collection through the code puts it in
     the cache.
4. **Browser check** on the sample app: a collection created while no monitor page is open is listed when the
   Collections tab is opened.

## Out of scope

- A collection created or dropped **outside the code** (another tool) while no page is open raises no event. It is
  listed or removed on the next full load (restart, or reset of the collection cache). A dropped one also lingers on an
  open page: revalidation ignores a `null` from `GetInstanceAsync`. Noted; could be its own issue.
- `CollectionInfoCache` is not filter-aware: a page with a `Filter` and one without share it, and new collections are
  added whatever the page's filter. Unchanged here.
