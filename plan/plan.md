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
- [~] 3. Tests first, seen red: `CollectionSourcesTests` (CI): behaviour, allocated bytes per new collection under
      300 B, concurrent add and remove.
- [ ] 4. `Internals/CollectionSources`; `DatabaseMonitor` uses it at every call site; `GetCollectionSources` unchanged.
- [ ] 5. Verify: mutations (nested dictionary, no last-source removal, removal without the value check, no duplicate
      check), Release build 0 warnings, full suite, CI set, existing monitor classes, probe again for the README number.
- [ ] 6. README "State kept per tenant": the monitor's measured cost per collection; the call history is capped.
- [ ] 7. Close-out.

## Notes

- #244 also changed `DatabaseMonitor.cs` (`GetInstancesAsync`). It merged first; the branch had no commits and was
  moved up to `origin/master` `1050eaf` before any code.
