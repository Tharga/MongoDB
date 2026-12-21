# Feature: calls build their step timeline only when something reads it (GitHub #186)

Branch: `fix/call-step-allocation`. No API change: a 2.24 patch.

## Goal

`DiskRepositoryCollectionBase.ExecuteAsync` (every awaited call) and the streaming cursor (`GetAsync`,
`GetProjectionAsync`) build a step timeline on every call: a `List<StepResponse>`, a step object per stage, the
driver-command text (`FormatDriverCommands`, whose `TakeSince` drains and re-queues the whole command buffer), and the
projection to `CallStepInfo`. With `CallRecordingLevel.OnDemand` (the default) and nobody watching, the factory then
throws the steps away; with `WhenConsumed` and nobody watching it throws away the whole call. On top of that the
debug log line is built (a `string.Join` over the steps and a JSON serialization) whether or not debug logging is on.

## Decision

Decide once per call, at its start, from `MongoDbServiceFactory.RecordingState`:

| State | Call events | Step timeline |
|---|---|---|
| No `RecordingState` (no monitor wiring) | yes | yes, as before |
| `ShouldRecord` false (`WhenConsumed`, idle) | no (no start or end event, no filter/explain closures) | only for the debug log |
| `ShouldRecord`, not `ShouldRecordSteps` (`OnDemand`, idle) | yes, with an empty timeline | only for the debug log |
| `ShouldRecordSteps` (consumed, or `Full`) | yes | yes |

"Only for the debug log": steps are built when `ILogger.IsEnabled(Debug)`, so the debug line of step timings keeps
working; the line itself is built only then. The factory gate stays as it is (it still strips steps when consumption
stops mid-call, and the #205 rule that a recorded start always gets its end is unchanged: a call whose start was
recorded always fires its end).

Edge, accepted: under `WhenConsumed`, a call already running when consumption starts fires no end. Before, the factory
let that end through, but `CallLibrary` ignores an end whose start it never saw, so the monitor showed nothing either.

## Scope

- `ExecuteAsync` and the streaming path (`StreamCursorAsync` / `OpenCursorWithinLimiterAsync`).
- `OperationIndexManagement` returns `Task` instead of `Task<StepResponse>` (the step is built by the caller, only
  when needed).
- Debug log built only when enabled.

## Acceptance criteria

- With `OnDemand` idle and `WhenConsumed` idle, a write, a read and a streamed read call the command monitor's
  `TakeSince` zero times (red before: three per awaited call). `OnDemand` idle still fires start and end, with an
  empty timeline; `WhenConsumed` idle fires neither.
- Consumed, `Full`, and no `RecordingState`: the timeline is delivered as before (Queue, Action / OpenCursor,
  Finalize, ...).
- Debug logging on while idle: the debug line still lists the steps.
- Existing #205 tests and the full suite stay green.
