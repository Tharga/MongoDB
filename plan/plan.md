# Plan: unknown fields in sub-documents (#179)

## Steps

- [x] 0. Confirm this plan with the user (the issue exists: #179); no code before this
- [x] 1. NuGet pass: `dotnet outdated`, expect only the known baseline (driver held for #158)
- [x] 2. Tests, red first:
       - `SubDocumentUnknownFieldTests` (no server): deserialize `BsonDocument`s in process with
         `BsonSerializer.Deserialize`, so the driver's real behaviour (extra elements, `EndInit`, the wrapping
         exception) is exercised without MongoDB. `EndInit` under both settings, logging once per type and field,
         and the `NeedsCleaning()` tree rules (single, array, list, nested, nulls, held plus handled under `Warn`,
         a sub-document that does not opt in). Positional record checked here.
       - `SubDocumentUnknownFieldHandlingTests` (Database): raw documents as a newer version would write them; read
         through the collection under `Throw` and `Warn`, `AutoClean` write-back or not, write-back keeps a held
         field, `GetDirtyAsync`.
- [x] 3. `SubDocumentBase`; the shared `EndInit` logic moved into `Internals/UnknownFields`; the cached member walk;
       `PersistableEntityBase.NeedsCleaning()` over the tree; XML docs
- [x] 4. Validate: make the walk return no sub-documents temporarily; every tree-dependent test must fail
- [x] 5. Verify: full suite, CI set, build warnings, samples compile, `dotnet outdated`
- [x] 6. Docs: README "Fields the entity does not know" (replace the "not covered" paragraph with a sub-document
       section); bump `MAJOR_MINOR` to 2.26
- [~] 7. Close-out: archive to `done/sub-document-unknown-fields.md` with an Outcome, Done entry in
       `planned/README.md`, `git rm -r plan`, push and open the PR (after the user's go-ahead)

## Notes

- Step 0: plan written and confirmed 2026-12-23, including the opt-in base record (not automatic) and the name
  `SubDocumentBase`.
- Step 1: `dotnet outdated` shows the known baseline only (driver held for #158, the per-framework Microsoft.* lines).
- Step 2: `SubDocumentUnknownFieldTests` (19, no server) and `SubDocumentUnknownFieldHandlingTests` (8, Database), with
  the entities in `Support/SubDocumentEntities.cs`. The types went in as a stub (`SubDocumentBase` with its catch-all
  but an empty `EndInit`), so red was real: 17 of 26 failed. The 9 that passed check that something does not happen
  (no write-back, a held field kept, the class that does not opt in still failing).
- Step 3: `SubDocumentBase` (abstract record, `[BsonExtraElements] CatchAll`, `EndInit`). `UnknownFields.HandleRemaining`
  is the shared `EndInit` rule for entity and sub-document; the log line now says "Type" rather than "Entity" and the
  exception text's "fo" typo is fixed. `Internals/SubDocuments.Walk` takes the members from the driver's class map
  (only stored members, no computed getters), cached per type; a type with no class map registered is skipped and not
  looked up, since that would register one. `NeedsCleaning()` = read anywhere and not (held anywhere under `Warn`).
  No change in `DiskRepositoryCollectionBase`. A positional record works the same way (probed, then kept as a test).
- Step 4: with the walk returning nothing, exactly the 10 tests that need a sub-document read failed; with the walk
  ignoring held fields, the 6 that guard the write-back block failed. Both reverted, no marker left.
- Step 5: build 0 warnings, samples included (rebuilt after the last XML doc change); CI set 632 per framework
  (613 + 19); full suite 1078 per framework, 1070 passed, 8 skipped (1051 + 27); `dotnet outdated` unchanged.
- Step 6: README "Inside sub-documents" under "Fields the entity does not know"; `UnknownFieldHandling` XML docs name
  sub-documents; `MAJOR_MINOR` 2.26.
