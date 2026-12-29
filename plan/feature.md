# Feature: bound the monitor's per-collection state for dynamic collections (GitHub #238)

Branch: `feature/monitor-dynamic-state`, from `origin/master` (`1050eaf`). Version: a patch if the change is internal, a
minor if it adds an option. Decided in step 2.

## Goal

#184 (PR #228) drops a dynamic collection's cached state after `DynamicCollectionIdleTime` unused. The monitor's own
per-collection state is not covered. With the monitor on, a host with one database part per tenant or day keeps about
4.7 KB per part and collection type after an idle (0.5 KB with the monitor off): about 4 MB per 1,000 parts, with no
limit.

The stores, each keyed per collection:

- `ICollectionCache` (`MemoryCollectionCache`, or `MongoDbCollectionCache` when the monitor persists to `_monitor`): a
  `CollectionInfo` per collection, which the scans and the Collections tab start from.
- `CollectionInfoCache`: the Collections tab's shared list, filled once a monitor page has loaded.
- `DatabaseMonitor._collectionSources`: the sources that used each collection.
- `CallLibrary._callCounts` and `_callCountsBySuffix`: a call count per collection.

These entries are what the Collections tab lists, so dropping them can hide collections that still exist.

## Steps

1. **Measure first**, with a temporary probe that is not committed (as #184 did): a real `AddMongoDB` host against the
   local MongoDB, the monitor on, 1,000 parts of one dynamic collection type. Retained memory per part, per store,
   after use and after the idle time, with and without the Collections tab's cache in use.
2. **Choose with the numbers** (your decision). Options:
   - **A. Keep and document** the cost in the README, with the numbers. Right if most of it is what the tab needs.
   - **B. Slim an idle entry**: keep what the tab lists (names, configuration, registration) and drop the details
     (statistics, index information, entity types); the tab's revalidation reads them back. Smaller entries, but the
     count still grows.
   - **C. Drop an idle entry** from memory. Bounded, but the tab's normal load no longer lists the collection until a
     full scan finds it again (with `MongoDbCollectionCache`, it could be read back from `_monitor`).
   - **D. Cap** the number of entries, oldest unused first. Bounded, but the limit is arbitrary.
3. Then tests first, the change, verification and close-out, planned once the option is chosen.

## Out of scope

- The call history (Last, Slow, Ongoing): it is already capped (`LastCallsToKeep`, `SlowCallsToKeep`).
- Remote collections reported by agents (`_remoteCollections`): bounded by what the agents report; measured only.
