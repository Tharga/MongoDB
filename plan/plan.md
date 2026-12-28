# Plan: the Collections tab's shared cache follows the monitor without a page open

## Branches

- `Tharga/MongoDB`: `fix/collection-cache-without-page` (from `origin/master` `d1affda`)

## Steps

- [~] 1. Tests first: CI-level (access adds, drop removes, empty cache stays empty) and one real-host test (a new
      collection used with no page open is in the cache). See them fail for the right reason (red).
- [ ] 2. Fix: the monitor subscribes to its own change and drop events at start and keeps `CollectionInfoCache` in step
      while it is in use; remove the page's duplicate upsert and remove. Tests green on net10.0 and net11.0.
- [ ] 3. Verify: mutations (no subscription; no in-use guard) turn the tests red; Release build with 0 warnings; the
      full suite and the CI set; browser check on the sample app.
- [ ] 4. Close out: archive `feature.md` with an Outcome to `done/collection-cache-without-page.md`, add the Done entry,
      remove `plan/`, commit, then push and open the PR (with approval).

## Notes

- Chosen over a background rescan on every visit (#235's first option): no extra scans, which matters on a host with
  many tenant databases.
