# Feature: bound the monitor's per-collection state for dynamic collections (GitHub #238)

Branch: `feature/monitor-dynamic-state`, from `origin/master` (`1050eaf`). Version: a patch (internal change).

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

## Measured (step 1)

Per collection, freed store by store after the idle time: the sources list 1.1 KB (a `ConcurrentDictionary` per
collection, its lock array sized to the core count), the collection cache 0.5 to 0.7 KB, the two call-count maps
0.35 KB, the tab's cache 0.1 KB when in use; statistics and index details 0.1 KB. About 2.2 KB in all, none freed.

## Chosen: E plus A (patch)

- **E.** New internal `CollectionSources`: one `ConcurrentDictionary<string, string[]>`, each array copied on write.
  `Add`, `Remove` (drops the key with its last source, through `TryRemove(KeyValuePair)` so a concurrent add is not
  lost), `RemoveSource` (one agent, every key), `Get` (a copy), `KeysFor`, `Clear`. `DatabaseMonitor` uses it at
  every call site; `GetCollectionSources` and what the Collections tab shows stay the same.
- **A.** README "State kept per tenant" states the monitor's remaining cost per collection, measured again after E.

## Acceptance criteria

- Allocated bytes per new collection's source entry under 300 B (about 1 KB today).
- Sources behave as before: one name per source, the last removal drops the collection, an agent's disconnect
  removes its names everywhere, the client detail lists its collections.
- Concurrent adds and removes lose no source.
- Existing monitor tests pass; Release build 0 warnings.

## Out of scope

- The call history (Last, Slow, Ongoing): it is already capped (`LastCallsToKeep`, `SlowCallsToKeep`).
- Remote collections reported by agents (`_remoteCollections`): bounded by what the agents report; measured only.
