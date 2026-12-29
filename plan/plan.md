# Plan: polymorphic queries (#180)

## Branches

- `Tharga/MongoDB`: `feature/polymorphic-queries` (from `origin/master` `18e8b01`)

## Steps

- [x] 1. Decided: A, generic overloads (`GetAsync<TDerived>`, `GetManyAsync<TDerived>`, `GetOneAsync<TDerived>`,
      `CountAsync<TDerived>`); per-derived-type indexes and an abstract generic collection left out. Tests first, with
      stub methods so they compile: `DerivedTypesTests` (7, CI), `PolymorphicQueryTests` (17, database), the two
      skipped `GetOneAsyncTest` cases enabled. All red on `NotImplementedException`.
- [x] 2. `Internals/DerivedTypes` (type filter from the registered class maps at each call, the derived filter, sort and
      projection rendered for the base collection); the reads in `DiskRepositoryCollectionBase`; the interface, the
      abstract members, the lockable pass-through. Found on the way: the collection registers its `Types` only when it
      is initiated, after a first read has built its filter, so each derived read calls `RegisterTypes()` first
      (test `TheFirstDerivedRead_FindsASubtypeListedInTypes`). 30 of 30 green on both frameworks.
- [x] 3. Mutations, each confirmed applied in the diff, each red: the driver's `OfType` (3), own discriminator only (9),
      the collection's own type filtered (1), the derived filter dropped (9), no `RegisterTypes` (1), no sort (2), total
      counted without the type filter (2), no cleaning (1), no filter for the monitor (1), no projection (1), the
      lockable count passing the wrong filter (1). The inspection found 3 redundant casts and explicit type arguments in
      the tests: removed or suppressed with a reason, back to 0. Release build 0 warnings; full suite 2,418, 0 failed,
      12 skipped (the two enabled `GetOneAsyncTest` cases no longer skip); CI set 1,444.
- [x] 4. README "Type hierarchies in one collection", under Customize collections.
- [~] 5. Close-out.

## Notes

- Driver finding (spike in the session scratchpad, `spike180/`): `OfType<TDerived>()` caches its discriminator list
  at the first call, so the library builds its own `_t` filter from the registered class maps at call time.
