# Feature: tolerate unknown fields on read (GitHub #221)

Branch: `feature/tolerate-unknown-fields`. Additive API: rides in 2.24.0 if that has not shipped when this merges,
otherwise bump `MAJOR_MINOR` to 2.25.

## Goal

`PersistableEntityBase.EndInit` throws `InvalidOperationException` ("There are N unhandled fields...") when a document
holds a field the entity class does not know. In a rolling deploy the new version adds and writes a field, and every
older instance still serving throws on each document it reads until it is replaced: bursts of hundreds of exceptions
per release. Some entities live in other packages, so the application cannot override `EndInit` on them.

## Decision

- New `DatabaseOptions.UnknownFieldHandling` (enum `UnknownFieldHandling`): `Throw` (default, today's behaviour) or
  `Warn`.
- **Process-wide, not per connection.** `EndInit` runs inside the BSON deserializer, which has no connection or
  collection context; the setting is applied in `AddMongoDB` like `GuidStorageFormat`, which is process-wide for the
  same reason.
- `Warn`: `EndInit` does not throw. Each unknown field is logged once per entity type and field name, at Warning, with
  both names. The logger is set in `UseMongoDB`, as `FlexibleGuidSerializer.Logger` is; before that the field is
  still tolerated, just not logged.
- **The fields are kept.** They stay in `CatchAll` (`[BsonExtraElements]`), so a later write of that entity by the
  older instance writes them back instead of dropping the newer version's data.
- **No auto-clean write-back for a tolerated entity.** `NeedsCleaning()` is false while the entity holds tolerated
  fields. Otherwise `AutoClean` (default on) would replace the document on every read by an instance that does not
  understand it, overwriting any change the newer instance made in between. `CleanOnStartup` skips it the same way.

## Out of scope

- Unknown fields in sub-documents (#179).
- A per-connection or per-collection setting (no context in the deserializer, see above).

## Acceptance criteria

- A document with a field the entity lacks: with the default, reading throws as today (control); with `Warn`, it is
  returned, through `GetOneAsync`, `GetManyAsync` and streaming `GetAsync`.
- Several reads of such documents log one Warning per entity type and field, naming both.
- With `Warn` and `AutoClean` on, the read does not write the document back (it is unchanged, no "cleaned" event).
- Reading the entity and writing it back (`ReplaceAsync` with a `with` copy) keeps the unknown field in the document.
- Full suite and CI set stay green.
