# Feature: the Calls tab's Last and Slow views show new calls (GitHub #237)

Branch: `fix/calls-tab-refresh`, from `origin/master` (`1c0732a`). Version: a patch, from the tag. UI only; no public
API change.

## Goal

On the monitor's Calls tab, the Last and Slow views read their rows when the view is opened or a drop-down changes.
`CallView.OnCallChanged` runs on every call change: it updates the Sources and Databases options and re-renders, but
reloads the rows only for the Ongoing view. So a call that ends after the view was opened is not listed until the view
is switched or the page is reloaded, and the tab looks as if calls are not being recorded.

## Scope

1. **Reload every call list on a call change.** `OnCallChanged` reloads the rows of the Last and Slow views as it does
   for Ongoing; not the Queue view, which reads its own data. `CallLibrary` already throttles the event to at most one
   every 500 ms (trailing; immediate only on a reset), so the view adds no throttle of its own. Last and Slow then
   refresh at the rate Ongoing does now.
2. **The grid keeps its state across a reload**: column filters, sort, page and page size. Checked in the browser. If a
   reload sends the grid back to the first page, keep the page, so someone reading page three is not thrown back twice
   a second.
   Found: a new `Data` list makes the Radzen grid clear its column filters and sort and go to the first page
   (`RadzenDataGrid.OnDataChanged` → `Reset`), and the Ongoing view already did this on every call change. So a call
   change refills the grid's own list and reloads the grid; a view or drop-down change still starts over.
3. **Tests first.** A source-scan test, like `BlazorMonitorGridFilterTests` (the test project has no component-test
   infrastructure): `OnCallChanged` reloads the rows whatever call list is shown, not only for Ongoing. Red now.
4. **Browser check** on the sample app: with Last open, calls made in another tab appear without switching views; the
   same for Slow; a column filter, the sort and the page hold across the refresh.

## Options considered

- **A refresh button with a "new calls" hint**, keeping the rows still while someone reads them (#237's second
  option). Not chosen: the Ongoing view and the drop-downs are already live, and a snapshot among live views is what
  made the tab look broken. Trade-off: on a busy host the rows move down while someone reads a later page, as the
  Ongoing view's rows do now.
- **Component tests (bUnit)** for the view. Not chosen for a change of a few lines; the existing Blazor tests scan the
  source. Could be its own issue.

## Out of scope

- `UpdateFilterOptions` reads all three lists on every change, as it does now.
