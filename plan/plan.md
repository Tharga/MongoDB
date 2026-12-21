# Plan: call step allocation (#186)

## Steps

- [~] 1. Tests (`CallStepRecordingTests`, Database): a counting command monitor proves whether steps were built;
       cases for each recording state, streaming, and the debug log. Red first
- [ ] 2. Gate step building, call events and the filter/explain closures per call; debug log only when enabled
- [ ] 3. Verify: full suite, CI set, build warnings, `dotnet outdated`
- [ ] 4. Docs: README note on what `OnDemand` / `WhenConsumed` cost while idle, if the README describes it
- [ ] 5. Close-out

## Notes
