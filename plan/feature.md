# Feature: unknown fields in sub-documents (GitHub #179)

Branch: `feature/sub-document-unknown-fields`. Additive API (a new public base type), so `MAJOR_MINOR` 2.25 -> **2.26**.

## Goal

Unknown fields are handled only on the root document. `PersistableEntityBase` has the `[BsonExtraElements] CatchAll`
and the `EndInit` hook, and `NeedsCleaning()` looks only at that. An embedded object (`Address Address`) or a list of
them (`Line[] Lines`) has neither:

- A field removed from or renamed in a sub-document cannot be migrated by the clean feature (`AutoClean`,
  `CleanOnStartup`, `CleanAsync`, `CleanCollectionAsync`, `GetDirtyAsync`).
- A field added inside a sub-document by a newer version breaks every read on older instances with a driver
  `FormatException`, even with `UnknownFieldHandling.Warn` (2.24). So the rolling-deploy fix only covers half the
  document.

Nothing in the library sets a convention for nested classes (no `ConventionRegistry`, no `IgnoreExtraElements`), so
today the driver's default applies: an unknown element in a sub-document throws.

## Decision (to confirm)

- **Opt in with a base type.** New public `abstract record SubDocumentBase : ISupportInitialize` with its own
  `[BsonExtraElements] CatchAll` and a virtual `BeginInit`/`EndInit`, like `PersistableEntityBase`.
  - Why not automatic for every nested type: an unknown field can only be kept if the class has somewhere to put it.
    Without a catch-all member the library could only make the driver skip the field, and the next write-back from
    the older instance would delete the newer version's data. That is worse than the exception it replaces.
  - Record only, like `PersistableEntityBase` (a class cannot derive from a record). A sub-document that is a class
    stays as today; it can add its own `[BsonExtraElements]` dictionary, but the clean feature does not see it.
- **`EndInit` follows `UnknownFieldHandling`**, as the root does: `Throw` (default) throws naming the sub-document type
  and a field (the driver wraps it in a `FormatException` naming the property and the entity); `Warn` logs each field
  once per sub-document type and field, at Warning, and keeps it in `CatchAll`, so a write-back keeps it.
- **`NeedsCleaning()` on the root walks the tree.** It finds sub-documents through the BSON class map's member maps
  (stored members only, so computed properties are never called), cached per type: members typed as a
  `SubDocumentBase`, and collections of them (arrays, lists, any `IEnumerable<T>`), recursively. The rule is the
  root's rule applied to the whole document:
  - needs cleaning when any node (root or sub-document) read unknown fields, and
  - under `Warn`, not while any node still holds one: writing the document back from an instance that does not know
    the field could overwrite a newer writer's change, wherever in the document it sits.
- **Write-back unchanged.** The clean paths replace the whole document, and each sub-document's `CatchAll` is
  serialized with it, so handled fields are gone and held ones stay. No change in `DiskRepositoryCollectionBase`.
- A sub-document inside a sub-document is a node like any other. Null members, null lists and null elements are
  skipped.

## Out of scope

- Sub-documents that are classes, or that do not derive from `SubDocumentBase`: unchanged.
- Members typed `object` or an interface that hold a sub-document at runtime (the walk goes by the declared type), and
  dictionaries of sub-documents.
- Positional records as sub-documents: checked in a test and documented as found, not designed for.

## Acceptance criteria

- A sub-document class deriving from `SubDocumentBase`, as a single member and as an array or list, read from a raw
  document with an unknown field inside it:
  - default `Throw`: the read fails, and the message names the sub-document type and the field;
  - `Warn`: the document is returned, the field is logged once per sub-document type and field, `AutoClean` does not
    write it back, and writing the entity back keeps the field inside the sub-document.
- An `EndInit` override on the sub-document that takes an old field out: with `AutoClean` on, the read writes the
  document back without it (single member and array element), and `GetDirtyAsync` lists it.
- A held field in one sub-document and a handled one in another, under `Warn`: not cleaned.
- Nested sub-document inside a sub-document: found.
- Control: a sub-document class that does not opt in still fails with the driver's `FormatException`.
- Root behaviour from #221 unchanged; full suite and CI set green.
