# Plan: clear the remaining ReSharper warnings (#187)

## Branches

- `Tharga/MongoDB`: `chore/resharper-warnings` (from `origin/master` `dcfb8e8`)

## Steps

- [~] 1. Inspection before: 398 warnings (178 shipping, 220 tests and samples). Mechanical groups, build, full suite.
- [ ] 2. Judgement groups: shipping code, then tests and samples. Real bugs become GitHub issues.
- [ ] 3. `UnusedAutoPropertyAccessor.Global` lowered to a hint in `Tharga.MongoDB.sln.DotSettings`.
- [ ] 4. Verify: inspection 0, Release build 0 warnings, full suite, CI set.
- [ ] 5. Close-out.

## Notes

- Tool: `jb` 2026.3.2.1, installed globally on Jupiter for this. Report in the session scratchpad (`r187/`).
