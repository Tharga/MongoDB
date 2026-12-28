# Plan: the Calls tab's Last and Slow views show new calls

## Branches

- `Tharga/MongoDB`: `fix/calls-tab-refresh` (from `origin/master` `1c0732a`)

## Steps

- [x] 1. Tests first: a source-scan test that `CallView.OnCallChanged` reloads the rows for every call list, not only
      Ongoing. See it fail for the right reason (red).
      Done: `BlazorCallViewRefreshTests` (1 test). Red: the handler names "Ongoing".
- [x] 2. Fix: reload the Last and Slow views on a call change, as Ongoing does (not Queue). Tests green on net10.0 and
      net11.0.
      Done, in two rounds. The first (reload on every call change, as Ongoing did) made Last and Slow live, but the
      browser check showed every reload sent the grid to page 1 and wiped a typed column filter: given a new `Data`
      list, `RadzenDataGrid.OnDataChanged` calls `Reset` (filters, sort) and sets the page to 0 (read in the decompiled
      13.8.1). The Ongoing view had the same fault already. So a call change now refills the grid's own list and calls
      `_grid.Reload()` (`RefreshRowsAsync`); the grid recounts and keeps the page in range itself. A view switch, a
      drop-down change and the call dialog still give a new list, so the grid starts over there, as before. Second test
      added: the refresh must not assign `_model`.
- [x] 3. Verify: mutation (back to reloading Ongoing only) turns the test red; Release build with 0 warnings; the full
      suite and the CI set; browser check on the sample app (Last and Slow update live; filter, sort and page hold).
      Done. Mutations, each confirmed applied with `git diff`: Ongoing only, no reload, Last and Ongoing only (first
      test red); a new list in the refresh, no grid reload (second test red). Release build 0 warnings. Full suite
      2,294 (0 failed, 16 skipped); CI set 1,358. Browser, sample app: Last went 0 → 10 → 20 → 30 calls live; with the
      Function filter "Get", sort by Elapsed and page 2 set, a burst took it to "30 calls, page 2 of 4" with filter,
      sort and page kept (before the second round: page 1 and the filter wiped). Slow went 30 → 40 live.
- [~] 4. Close out: archive `feature.md` with an Outcome to `done/calls-tab-refresh.md`, add the Done entry, remove
      `plan/`, commit, then push and open the PR (with approval).

## Notes

- No throttle in the view: `CallLibrary.NotifyChanged` already limits the event to one every 500 ms.
