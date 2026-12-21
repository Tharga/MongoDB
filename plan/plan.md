# Plan: Options collation (#196)

## Steps

- [x] 1. Tests: database tests for the four read paths, paging and the count; unit test for the conversion. Red
       first with the property added but not wired
- [x] 2. Wire the collation through the four read paths, the two counts and the conversion
- [x] 3. Version 2.24, README section (usage, index collation, what does not take it yet)
- [x] 4. Verify: full suite, CI filter set, build warnings, `dotnet outdated`
- [~] 5. Close-out (waiting for the user's go-ahead to push)

## Notes

- Step 1: `OptionsCollationTests` (8, Database; own DB per run) and `OptionsConversionTests` (1, no server, kept
  apart because the other class drops a database in cleanup). Red with the property unwired: 8 failed per framework,
  the code-point control passed (Ä before Å, É after Z; page 2 held "Ärlig" for "Zander"; the case-insensitive filter
  found one "anna"; the conversion dropped the collation).
- Step 2: the four `FindOptions` get `Collation = options.Collation`. Run in between with the finds wired but not
  the counts: the two count tests failed on `TotalCount` 1 vs 3, so the count change is needed and tested.
  `BuildCountOptions` passes `CountOptions { Collation }` only when one is set (null otherwise, as before). The
  conversion from `FindOptions<TEntity>` keeps `Collation`. One commit (`5d780cb`); the red runs are recorded here.
- Step 3: `MAJOR_MINOR` 2.24 (additive API, as for earlier additive features). README section "Sorting in a
  language's alphabet (collation)" after "MongoDB Result Limit": usage, the collation also widens the filter, index
  collation in `Indices` (verified: the declared `CreateIndexModel` goes to `Indexes.CreateOneAsync` as is), what
  does not take it yet. `server-compatibility.md`: Microsoft's 4.2 RU feature list does not mention collation and
  lists case-insensitive indexes as unsupported (read 2026-12-22); worded as "not documented, try it", not "fails".
- Step 4: build 0 warnings; CI set 600/600 per framework; full suite 998 per framework (8 skipped), all green.
  `dotnet outdated`: only the per-framework Microsoft.* and the #158 driver hold. Requests.md: no collation rows.
- Not done, for follow-up: `OneOption`, `PickOptions` and keyset `GetPageAsync` / `CursorPager` still sort by
  code point (the keyset `$gt` filter would need the collation too); the issue's optional per-collection default.
