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
- [~] 3. Verify: mutations, Release build 0 warnings, inspection 0, full suite, CI set.
- [ ] 4. README section; close-out.

## Notes

- Driver finding (spike in the session scratchpad, `spike180/`): `OfType<TDerived>()` caches its discriminator list
  at the first call, so the library builds its own `_t` filter from the registered class maps at call time.
