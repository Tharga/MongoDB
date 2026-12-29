# Feature: polymorphic queries, reading derived types from a base-type collection (GitHub #180)

Branch: `feature/polymorphic-queries`, from `origin/master` (`18e8b01`). Version: minor (new public API), 2.28.0.

## Goal

A collection typed on a base type can hold a hierarchy: `EntityBase<TKey>` is `[BsonDiscriminator(Required = true)]`,
so every document carries `_t` (the actual type's name), and the collection's `Types` property registers the subtypes
so that base reads deserialize them. What is missing is a typed read of one branch: "only the documents that are
`TDerived`, returned as `TDerived`", with a filter, sort and paging on `TDerived`'s own fields, going through the
library's monitoring, limiter, fetch size and cleaning like every other read. Today it takes a hand-written `_t` filter
and a cast.

## Findings (checked on driver 3.9.0, local MongoDB)

- **The driver's `OfType<TDerived>()` cannot be used.** Its `_t` filter is built from the subtypes registered at the
  first call for that type, and cached for the life of the process. Called before `Dog` was registered it rendered
  `{_t: {$in: []}}` and matched nothing; with `Dog` registered but `Puppy` later it stayed `{_t: "Dog"}`, so puppies
  were never found.
- **A filter built at call time works:** `_t $in` the discriminators of the registered class maps that are `TDerived`
  or a subtype of it, combined with the rendered `TDerived` filter. `FindAsync<TDerived>` on the base collection
  returns typed `TDerived` instances, subtypes included. A `TDerived` sort renders to the base collection's sort.
- A subtype that is not registered is not matched (it could not be deserialized anyway). The collection's existing
  `Types` property is what registers them, as base reads need today.

## API (decided: A)

- **A. Generic overloads of the existing reads** (recommended): `GetAsync<TDerived>`, `GetManyAsync<TDerived>`,
  `GetOneAsync<TDerived>` (by id, predicate, filter) and `CountAsync<TDerived>`, each with an
  `Expression<Func<TDerived, bool>>` and a `FilterDefinition<TDerived>` form, and `Options<TDerived>` /
  `OneOption<TDerived>`, `where TDerived : TEntity`. This is the shape the skipped `GetOneAsyncTest` cases already
  sketch (`GetOneAsync<TestSubEntity>()`). Existing calls keep resolving to today's methods (a non-generic method wins
  a tie).
- B. An `OfType<TDerived>()` view returning a read-only collection of `TDerived`: the whole read interface, so about
  20 members to route, and the name suggests the driver's cached behaviour.
- C. New names (`GetDerivedAsync`, `GetManyDerivedAsync`, ...), as the issue first proposed.

## Scope

- On `IReadOnlyRepositoryCollection<TEntity, TKey>`, `RepositoryCollectionBase`, `DiskRepositoryCollectionBase`
  (the work) and `LockableRepositoryCollectionBase` (passes to its inner disk collection, as its other reads do).
- The monitor records each call under its usual name, with the combined filter (the `_t` part visible).
- Cleaning applies to derived items as to base items.
- README: a section on type hierarchies in one collection (`Types`, the derived reads, indexing a derived field).

## Out of scope (confirmed)

- Index definitions per derived type: a derived field can already be indexed by name in `Indices`
  (`Builders<TEntity>.IndexKeys.Ascending("Field")`); the README shows it.
- An abstract base through `GetGenericDiskCollection`: a generic collection has no `Types`, so its subtypes would not
  be registered. A hand-written collection with `Types` is needed, as today.
- Derived projections, aggregates (sum, min, ...), and writes or deletes by a derived filter.

## Steps

1. Tests first, seen red: a new test hierarchy (a base, two derived types, one of them with a subtype of its own) in a
   dedicated collection with `Types`. Database tests: each read returns only the branch, typed, subtypes included;
   predicates and sorts on derived fields; paging and `TotalCount` counted on the branch; `GetOneAsync<TDerived>(id)`
   of a base document is null; the lockable collection; the monitor records the call. A subtype registered after the
   first derived read is still found. A CI test (no database) on the rendered type filter. Enable the two skipped
   `GetOneAsyncTest` cases.
2. The type filter helper and the reads in the disk base; the interface, the abstract members, the lockable pass-through.
3. Verify: mutations, Release build 0 warnings, the ReSharper inspection still 0, full suite, CI set.
4. README, then close-out.
