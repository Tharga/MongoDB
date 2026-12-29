# Plan: bound the monitor's per-collection state for dynamic collections

## Branches

- `Tharga/MongoDB`: `feature/monitor-dynamic-state` (from `origin/master` `1050eaf`, after #244)

## Steps

- [x] 1. Measure: temporary probe (not committed; copy in the session scratchpad), real host, local MongoDB, monitor on,
      1,000 parts of one dynamic type (200 real collections for the details run). Each store freed in turn after the
      idle time and the memory it gave back measured. Per collection, repeated within about 10 % across runs:
      sources set 1.1 KB (a `ConcurrentDictionary` per collection, its lock array sized to the core count, 16 here),
      collection cache 0.5 to 0.7 KB, the two call-count maps 0.35 KB, the tab's cache 0.1 KB when in use. Statistics
      and index details only 0.1 KB. About 2.2 KB per collection in all, none of it freed. The whole-heap totals
      were not usable (shared buffer pools moved the baseline), so only the per-store numbers count.
- [x] 2. Choose: E plus A. E: a smaller source list (one map of copy-on-write arrays instead of a dictionary per
      collection), internal, a patch. A: the README states the rest. B saves 0.1 KB; C and D change what the tab shows.
- [x] 3. Tests first, seen red: today's handling moved unchanged into `Internals/CollectionSources` (the 43 existing
      monitor-source tests still green), then `CollectionSourcesTests` (17, CI). Red: 1,302 B allocated per new
      collection, and 173 sources lost under 8 threads; the 15 behaviour pins green.
- [x] 4. `CollectionSources` is one `ConcurrentDictionary<string, string[]>`, arrays copied on write; the last
      removal through `TryRemove(KeyValuePair)`; an existing name costs one lookup and no allocation. An empty source
      name is now ignored (it used to throw from the dictionary). 17 of 17 green; 40 runs over both frameworks, none
      failed.
- [x] 5. Mutations, each confirmed applied: nested dictionary (2 red), no last-source removal (3), removal without
      the value check (1, the concurrency test), no duplicate check (2), no local tag (2 existing). A remote drop that
      ignored the other sources survived: added
      `IngestCollectionDropped_DoesNotDropTheCollection_WhenAnotherSourceStillReportsIt`, red against it. Release
      build 0 warnings; full suite 2,370 (0 failed, 16 skipped); CI set 1,428. Probe again: the sources list 1.1 KB to
      0.1 KB per collection; the monitor now keeps about 1.1 KB per collection.
- [x] 6. README "State kept per tenant": about 1 KB per collection the monitor has seen, about 1 MB per 1,000; the
      call history is capped.
- [~] 7. Close-out.

## Notes

- #244 also changed `DatabaseMonitor.cs` (`GetInstancesAsync`). It merged first; the branch had no commits and was
  moved up to `origin/master` `1050eaf` before any code.
