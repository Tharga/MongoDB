# Plan: Blazor follow-ups (#213, #178)

See `feature.md` for scope and acceptance criteria.

## Steps

- [x] 0. NuGet check: nothing new at the #195 close-out half an hour earlier (only the per-framework Microsoft.* split and the #158 driver hold). No commit.
- [x] 1. #213 guard test, shared `BlazorSourceFiles` helper
  - `BlazorDisplayTimeZoneTests`: no `ToLocalTime()`, `DateTime.Now`, `DateTime.Today` in Tharga.MongoDB.Blazor (comments ignored). Self-checks: reads `CollectionView.razor` / `CollectionDialog.razor` and finds the `ToLocal*` calls; rejects each pattern; accepts `DateTime.UtcNow`, `DisplayTimeZone.Now`, `ToLocalTimeString(` and commented-out code.
  - Red on real files: a planted `<span>@DateTime.Now</span>` in `QueueView.razor` failed it with "QueueView.razor: DateTime.Now shows the server's zone; use DisplayTimeZone.Now" (view restored).
  - Acceptance, run against Tharga.Toolkit.Standard 1.20.0 (scratch file-based app): 13:00Z shows 14:00 with Europe/Stockholm, 13:00 with UTC, and the server's zone when not set.
- [x] 2. #178 queue chart axis
  - Looked at in the Blazor sample (Queue tab, burst of 50 reads). With data both axes read well; idle, the queue axis read 0, 0.5, 1.
  - `QueueAxisStep`: 1 while the peak is under 5, else null (Radzen's own step). Verified in the sample: burst 0/20/40/60, idle 0/1. Wait-time axis unchanged.
  - Browser tooling was flaky ("Couldn't determine which page"); starting each batch with `tabs_context_mcp` and pinning the browser worked.
- [x] 3. Docs: one paragraph in README *Monitor* and a *Times in the Blazor views* section in `docs/articles/monitoring.md`.
- [x] 4. Full suite on net10.0 and net11.0, plus the CI set without a server
  - Full: 976 passed / 8 skipped per framework (master 966 + the 10 guard tests). CI set (Release, no server): 594 per framework. Build 0 warnings.
- [~] 5. Push branch, ask the user to test

## Notes

## Last session

2026-12-21: steps 0-4 done on `chore/blazor-follow-ups` (guard, axis, docs). Next: the user approves the push and tests from the branch; then close-out (re-run `dotnet outdated`, archive `feature.md` to the Plan directory `done/blazor-follow-ups.md`, `git rm -r plan`, `chore: blazor follow-ups complete`, PR with `Closes #213` and `Closes #178`).
