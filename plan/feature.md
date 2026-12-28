# Feature: a filtered monitor scan (GitHub #236)

Branch: `fix/filtered-scan`, from `origin/master` (`3388b8b`). Version: a patch, from the tag. No new public API.

## Goal

`IDatabaseMonitor.GetInstancesAsync(fullDatabaseScan, filter)` takes a text filter; `CollectionView` passes its
`Filter` parameter. Two faults with a filter:

1. **A full scan filters on the database name too (#236).** `GetCollectionsFromAllDbs` skips every database whose name
   does not contain the filter, and `GetCollectionsFromDb` then filters collection names. A full scan returns only
   collections whose database name and collection name both contain the text; a normal scan filters collection names
   only.
2. **A filtered scan forgets every collection it filtered out.** `GetCollectionsFromDb` adds a collection's key to
   `currentDbKeys` only after the filter, and `GetInstancesAsync` ends by removing every cached key not in
   `currentDbKeys`. So a filtered scan removes the other collections from the monitor's in-memory cache, with what it
   had learned: a dynamic collection's entity type, stats, index state. A dynamic collection with a name other than
   its default one is then `NotInCode` on the next scan until the code uses it again (the persisted copy is read only
   at startup). Found while reading the code for this issue; not in #236's text.

## Scope

1. A full scan applies the filter to collection names only, as a normal scan does.
2. A collection that exists counts as present whether or not the filter matches it: record its key before the filter,
   so the end-of-scan cleanup removes only collections that are gone.
3. **Tests first** (local MongoDB through a real host with the monitor on, `Category=Database`):
   - A full scan with a filter that matches the collection name and not its database name returns the collection.
   - A dynamic collection with its own name, used by the code, is still `Dynamic` after a scan filtered on another
     collection's name, then an unfiltered scan.
   - Pin: a normal scan with a filter returns only collections whose name contains it.

## Out of scope

- A normal scan after a full scan still drops the entries for databases outside the configured contexts. That looks
  deliberate (a full scan is a wider view) and is not changed.
- Matching on the database name (#236 mentions it as an option). Not added; the filter means collection names in both
  scans.
