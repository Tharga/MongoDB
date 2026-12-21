# Plan: call step allocation (#186)

## Steps

- [x] 1. Tests (`CallStepRecordingTests`, Database): a counting command monitor proves whether steps were built;
       cases for each recording state, streaming, and the debug log. Red first
- [x] 2. Gate step building, call events and the filter/explain closures per call; debug log only when enabled
- [x] 3. Verify: full suite, CI set, build warnings, `dotnet outdated`
- [x] 4. Docs: README and monitoring.md already described the intended behaviour ("builds the step timeline only
       while consumed"); added one sentence on the debug-log case to monitoring.md
- [~] 5. Close-out (waiting for the user's go-ahead to push)

## Notes

- Step 1: 7 tests. `TakeSince` runs once per step while the timeline is built, so counting it on a stand-in
  `ICommandMonitorService` shows whether the timeline was built, not just delivered. Red: 8 takes (write 3, count 3,
  streamed read 2) in both idle cases; the five guard cases (consumed under both levels, `Full`, no state, debug
  log) passed before and after.
- Step 2: `GetCallRecording(debugLog)` once per call: no state -> everything; else `(ShouldRecord,
  ShouldRecordSteps || debugLog)`. Steps list, stage steps, `FormatDriverCommands` and the `CallStepInfo` projection
  only when steps are on; start/end events and the filter/explain closures only when the call is recorded (the
  limiter's queued-filter provider is unchanged). `OperationIndexManagement` returns `Task`; `FireCallStartEvent`
  returns nothing. Debug line built only when `IsEnabled(Debug)`; its constant JSON is a static field. Streaming
  path writes no debug line, so it never builds steps for one.
- Edge, accepted and in feature.md: under `WhenConsumed`, a call already running when consumption starts fires no
  end (before, the factory passed it on, but `CallLibrary` ignored an end without a start).
- Step 3: build 0 warnings; recording tests 32/32; CI set 600 per framework (unchanged, new tests are Database);
  full suite 1005 per framework (8 skipped). `dotnet outdated` unchanged. No Requests.md rows.
- Patch release (no API change): stays on `MAJOR_MINOR` 2.24.
