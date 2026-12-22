# Plan: tolerate unknown fields on read (#221)

## Steps

- [x] 0. Confirm the plan with the user (confirmed 2026-12-22)
- [x] 1. Tests, red first: Database tests in the non-parallel "Sequential" collection (they flip a process-wide
       setting and restore it). Insert a raw document with an extra field, read it through the repository under
       `Throw` and `Warn`; count Warnings per type and field; check no write-back; write back a `with` copy and check
       the field survives
- [x] 2. `UnknownFieldHandling` enum, `DatabaseOptions.UnknownFieldHandling`, applied in `AddMongoDB`; logger set in
       `UseMongoDB`; `EndInit` tolerates and logs once; `NeedsCleaning()` false while tolerated fields are held
- [x] 3. Verify: full suite, CI set, build warnings, `dotnet outdated`
- [x] 4. Docs: README section on unknown fields and rolling deploys (near Configuration), `DatabaseOptions` XML doc;
       version bump to 2.25 only if 2.24.0 has shipped by then
- [~] 5. Close-out (waiting for the user's go-ahead to push)

## Notes

- Step 1: `UnknownFieldEntityTests` (8 cases, no server: the entity is built with its `CatchAll` directly) and
  `UnknownFieldHandlingTests` (7, Database: raw documents inserted as the newer version would write them). Shared
  `Support/ListLogger`. The public surface went in first with no behaviour, so red was a real failure: 10 of 15
  failed with "There are 1 unhandled fields for entity 'TestEntity'"; the five controls (default throws, handled
  fields need cleaning, no extra fields) passed.
- Step 2: `Internals/UnknownFields` holds `Handling` (set in `AddMongoDB`, next to the Guid serializer), `Logger`
  (set in `UseMongoDB`, category `Tharga.MongoDB.PersistableEntityBase`, like `FlexibleGuidSerializer.Logger`) and
  the logged set keyed by entity type and field. A field seen before there is a logger is not marked logged, so it is
  logged once the logger exists. `NeedsCleaning()` is computed (no new state on the record, so equality and `with`
  are unchanged): false while `CatchAll` still holds fields under `Warn`, otherwise as before. This also keeps them
  out of `GetDirtyAsync` (the monitor's clean status). Since `DatabaseOptions` binds the `MongoDB` section, the
  setting works from `appsettings.json` too.
- Sub-documents: the driver rejects an unknown field there with a `FormatException` unless the class has its own
  `[BsonIgnoreExtraElements]` or extra-elements dictionary; stated in the README, not changed (#179).
- Step 3: build 0 warnings; new tests 15/15 per framework; CI set 608 per framework (600 + 8 new); full suite 1020
  per framework (8 skipped); `dotnet outdated` unchanged (the 9 known lines). No Requests.md rows.
- Version: latest tag is 2.23.0, so 2.24.0 has not shipped and this rides in it; `MAJOR_MINOR` stays 2.24.
