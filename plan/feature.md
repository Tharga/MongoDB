# Feature: clear the remaining ReSharper warnings (GitHub #187)

Branch: `chore/resharper-warnings`, from `origin/master` (`dcfb8e8`). No behaviour or public API change.

## Goal

`jb inspectcode` (JetBrains.ReSharper.GlobalTools 2026.3.2.1, severity warning and above) reports 398 warnings on
`master` (counted once across the two target frameworks): 178 in the five packages, 220 in the tests and samples.
Clear them, or suppress them with a reason, so that a new warning stands out. The issue's 2.19 count (443, 226
shipping) has moved: `InconsistentNaming` is gone, the rest is about the same mix.

## Groups

- **Mechanical** (shipping 59, tests and samples about 80): redundant using directives, name qualifiers, type
  arguments, casts, default initializers and default argument values. Removed by a script working from the report's
  file and offset (not committed), then reviewed in the diff.
- **`UnusedAutoPropertyAccessor.Global`** (67 shipping, 16 tests): public DTO and options setters, set by consumers or
  serializers. The rule is noise for a published library's surface: lowered to a hint in the shared
  `Tharga.MongoDB.sln.DotSettings`, once, not 83 comments.
- **Judgement** (shipping, about 50): each read. Fixed when it is plain dead code (an unused method, variable, field
  or parameter on a private member, an empty constructor, a redundant catch). Otherwise suppressed with
  `// ReSharper disable once <Rule> -- <reason>`, the style already used, including the cases the issue already
  reviewed (null references in the Blazor `CellRender` handlers, `ExecuteLimiter`'s exact float compare, the record
  members, the deliberate empty catches, `MonitorForwarder` and `AtlasTokenService` conditions).
- **Tests and samples, judgement**: `AccessToDisposedClosure` (44, lambdas used inside the `await using` scope),
  unused members, variables and parameters. Suppressed per file with a reason, or removed when unused.

Anything that turns out to be a real bug is not fixed here: it becomes its own GitHub issue.

## Steps

1. The inspection before (398) is the red. Then the mechanical groups, a build and the full suite.
2. The judgement groups, shipping code, then tests and samples.
3. The shared setting for `UnusedAutoPropertyAccessor.Global`.
4. Verify: the inspection again (target 0), Release build 0 warnings, full suite, CI set. No new tests: nothing
   behaves differently, and the suite is the guard; mutations do not apply.
5. Close-out.

## Out of scope

- A CI inspection step (the issue's optional step 4): the tool is a 190 MB download per run. A follow-up issue if
  wanted.
- Suggestions and hints (below warning).
