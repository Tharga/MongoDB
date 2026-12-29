# Plan: bound the monitor's per-collection state for dynamic collections

## Branches

- `Tharga/MongoDB`: `feature/monitor-dynamic-state` (from `origin/master` `1050eaf`, after #244)

## Steps

- [~] 1. Measure: temporary probe (not committed), real host, local MongoDB, monitor on, 1,000 parts of one dynamic
      type. Retained KB per part and store (`ICollectionCache`, `CollectionInfoCache`, `_collectionSources`, the two
      call-count maps), after use and after the idle time.
- [ ] 2. Choose an option with the numbers (keep and document, slim idle entries, drop idle entries, or cap).
- [ ] 3. Plan the chosen change: tests first, fix, verify, close out.

## Notes

- #244 also changed `DatabaseMonitor.cs` (`GetInstancesAsync`). It merged first; the branch had no commits and was
  moved up to `origin/master` `1050eaf` before any code.
