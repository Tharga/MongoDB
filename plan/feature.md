# Feature: Blazor follow-ups — display time zone guard and queue chart axis (GitHub #213, #178)

Branch: `chore/blazor-follow-ups` (one PR for both). Patch release: no API change.

## Goal

Both issues were half done by #214, which moved Tharga.MongoDB.Blazor to Tharga.Blazor 3.0.0 (Radzen 13,
Tharga.Toolkit 1.20.0, no `ILocalStorageService`). Finish what is left of each.

## Scope

### #213: follow the Toolkit display time zone
- Already true: the package builds against Tharga.Toolkit.Standard 1.20.0 (via Tharga.Blazor 3.0.0), whose
  `ToLocal*String` extensions convert to `DisplayTimeZone.Current`. The collection stats and cleaning times use them;
  every other time goes through Tharga.Blazor's `DateTimeView`. No view calls `ToLocalTime()`, `DateTime.Now` or
  `DateTime.Today`.
- Left: a guard test that fails when view code does. Source scan, like `BlazorAsyncVoidHandlerTests`; the file finding
  moves to a shared `Support/BlazorSourceFiles` helper.
- Acceptance check: 2026-11-17T13:00:00Z with the zone set to Europe/Stockholm shows 14:00; without the setting
  nothing changes.

### #178: Radzen chart defaults in `QueueView`
- `ILocalStorageService` half: done by #214 (the package no longer uses it; the sample references Blazored.LocalStorage).
- Charts: both value axes have `Min="0"` and no `Max`. Looked at under Radzen 13 in the Blazor sample (Queue tab, burst
  of 50 reads): with data both read well (queue 0/20/40/60 for a peak of ~45, wait 0/0.2/0.4/0.6 s). Idle, the queue
  axis reads 0, 0.5, 1: half a queued operation. Wait time in seconds may be fractional.
- Change: the queue-depth axis steps by 1 while its peak is under 5; from 5 up Radzen's own step stays.

## Acceptance criteria
- Guard test fails on a planted `DateTime.Now` in a view and passes on the current views; self-checks prove it reads
  the view files and recognises each pattern.
- Idle queue-depth axis reads 0, 1; during a burst it still uses Radzen's step.
- Full suite passes on net10.0 and net11.0; the CI set (`--filter-not-trait "Category=Database"`) passes too.
- README *Monitor* and `docs/articles/monitoring.md` say the views follow `DisplayTimeZone`.
- #213 and #178 closed through the PR.

## Done condition
All acceptance criteria met, user has tested from the pushed branch and said it is done.
