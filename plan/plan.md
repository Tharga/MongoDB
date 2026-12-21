# Plan: reported issues, December 2026

See `feature.md` for scope and acceptance criteria.

## Steps

- [x] 0. NuGet update — all packages except the held `MongoDB.Driver`; Tharga.Blazor 3.0.0 migration; build + full suite; commit `chore(deps): nuget update`
  - `96fe1d0`. Microsoft.* by framework (10.0.16 / 11.0.1), Tharga.Blazor 3.0.0, Communication 1.4.3, Mcp 2.1.3, Runtime 1.2.3, test packages; samples stay on 10.x. Driver held at 3.9.0 (#158).
  - Blazor 3.0.0: dropped the unused `@using Blazored.LocalStorage`; the sample references Blazored.LocalStorage 4.5.0 itself.
  - Radzen 13 brings the net11.0 Components analyzers: three new warnings (BL0012 x2, BL0016) fixed. `CallView.ReloadDataAsync` no longer renders itself; the public `RefreshAsync` does (the other callers are events or already render). `CallDialog` clipboard copy catches `JSException`.
  - Also clears master's NU1903 warning (Microsoft.Extensions.Validation 10.0.14, GHSA-rqwp-67g9-2w53).
  - Build 0 warnings; 933 passed / 8 skipped on each of net10.0 and net11.0.
- [x] 1. #206 — `CollectionView` handlers through `InvokeAsync` with a catch; test
  - `OnCollectionInfoChanged` / `OnCollectionDropped` are now thin `async void` shells: `InvokeAsync` into `ApplyCollectionInfoAsync` / `ApplyCollectionDroppedAsync`, catch `ObjectDisposedException`, log any other exception as a Warning (new `ILogger<CollectionView>`). Lookups use `FirstOrDefault`, so a duplicate key can no longer throw.
  - Same defect found in `CollectionDialog.OnCollectionInfoChanged` (state assigned off the dispatcher, `ToIndexModel`/`CanExecuteActions` outside the try): fixed the same way.
  - Decision: guard by source scan (`BlazorAsyncVoidHandlerTests`), not bUnit — the test project has no component-test infrastructure. Rule: only early-return guards, then one `try` that calls `InvokeAsync`, then catches. Self-checks: finds the #206 handlers, no file scanned twice, rejects the pre-fix shape, accepts the fixed one. Run against the pre-fix sources it reports exactly the three handlers.
  - 936 passed / 8 skipped per framework.
- [~] 2. #212 — per-context failure handling in `GetInstancesAsync`; remove the bad context from cache and `_monitor`; test
- [ ] 3. #205 — always deliver the end of a recorded call; test
- [ ] 4. #211 — URL and configuration caches per service provider; test
- [ ] 5. Full suite on net10.0 and net11.0
- [ ] 6. Docs check (README, `docs/`)
- [ ] 7. Push branch, ask the user to test

## Notes

## Last session
