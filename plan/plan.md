# Plan: the Calls tab's Last and Slow views show new calls

## Branches

- `Tharga/MongoDB`: `fix/calls-tab-refresh` (from `origin/master` `1c0732a`)

## Steps

- [~] 1. Tests first: a source-scan test that `CallView.OnCallChanged` reloads the rows for every call list, not only
      Ongoing. See it fail for the right reason (red).
- [ ] 2. Fix: reload the Last and Slow views on a call change, as Ongoing does (not Queue). Tests green on net10.0 and
      net11.0.
- [ ] 3. Verify: mutation (back to reloading Ongoing only) turns the test red; Release build with 0 warnings; the full
      suite and the CI set; browser check on the sample app (Last and Slow update live; filter, sort and page hold).
- [ ] 4. Close out: archive `feature.md` with an Outcome to `done/calls-tab-refresh.md`, add the Done entry, remove
      `plan/`, commit, then push and open the PR (with approval).

## Notes

- No throttle in the view: `CallLibrary.NotifyChanged` already limits the event to one every 500 ms.
