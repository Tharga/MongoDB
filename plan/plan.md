# Plan: clear the remaining ReSharper warnings (#187)

## Branches

- `Tharga/MongoDB`: `chore/resharper-warnings` (from `origin/master` `dcfb8e8`)

## Steps

- [x] 1. Inspection before: 398 warnings (178 shipping, 220 tests and samples). Mechanical groups by script from the
      report's offsets, each span's shape checked first: 67 using directives, 45 name qualifiers, 13 type arguments,
      12 casts, 4 default initializers, in 88 files. Two left for the second pass (an overlapping span, an `as` cast).
      Release build 0 warnings; full suite 2,370, 0 failed, 16 skipped.
- [x] 2. Judgement groups, every warning read. Shipping (53): dead code removed (an unused method, field, variable,
      constructor parameter, return values, an empty constructor, a redundant catch, an unread property);
      `CallLibrary` was in the global namespace, now `Tharga.MongoDB`; the server key sorts ordinal (it is compared
      with agents' keys, so a culture-sensitive sort could differ between machines); the rest suppressed with
      `// ReSharper disable once <Rule> -- <reason>`, including every case the issue had reviewed. A "left operand is
      always null" in `RepositoryConfiguration` was a false positive: a new test pins the loaded tree's own value.
      Tests and samples (about 135): `AccessToDisposedClosure` disabled per file (18), discards for unused lambda
      parameters, unused variables and default arguments removed, the rest suppressed with reasons; an unused sample
      type deleted (`HostEnvironment`). No real bug found, so no new issue.
- [x] 3. `UnusedAutoPropertyAccessor.Global` lowered to a hint in `Tharga.MongoDB.sln.DotSettings`.
- [x] 4. Inspection: 398 to 0. Release build 0 warnings; full suite 2,372, 0 failed, 16 skipped; CI set 1,430.
- [~] 5. Close-out.

## Notes

- Tool: `jb` 2026.3.2.1, installed globally on Jupiter for this. Report in the session scratchpad (`r187/`).
