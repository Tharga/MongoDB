# Plan: polymorphic queries (#180)

## Branches

- `Tharga/MongoDB`: `feature/polymorphic-queries` (from `origin/master` `18e8b01`)

## Steps

- [~] 1. Decided: A, generic overloads (`GetAsync<TDerived>`, `GetManyAsync<TDerived>`, `GetOneAsync<TDerived>`,
      `CountAsync<TDerived>`); per-derived-type indexes and an abstract generic collection left out. Tests first, seen
      red.
- [ ] 2. Type filter helper; derived reads in `DiskRepositoryCollectionBase`; interface, abstract members, lockable.
- [ ] 3. Verify: mutations, Release build 0 warnings, inspection 0, full suite, CI set.
- [ ] 4. README section; close-out.

## Notes

- Driver finding (spike in the session scratchpad, `spike180/`): `OfType<TDerived>()` caches its discriminator list
  at the first call, so the library builds its own `_t` filter from the registered class maps at call time.
