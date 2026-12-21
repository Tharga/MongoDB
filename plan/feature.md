# Feature: Options<TEntity> carries a Collation (GitHub #196)

Branch: `feature/options-collation`. Additive public API, so **2.24**.

## Goal

`Options<TEntity>` has `Projection`, `Sort`, `Limit`, `Skip` and `FetchSize` but no `Collation`, so every sort runs
in binary order. In Swedish the alphabet ends `X Y Z Å Ä Ö`, but binary order puts `Ä` (U+00C4) before `Å` (U+00C5)
and accented letters after `z`. With `Skip`/`Limit` the server has already picked the rows of a page in the wrong
order, so the caller cannot fix it by re-sorting.

## Scope

- `Options<TEntity>.Collation` (`MongoDB.Driver.Collation`), passed to every `FindOptions` built from it:
  `GetAsync`, `GetProjectionAsync`, `GetManyAsync` (`BuildOptions`), `GetManyProjectionAsync`.
- The `TotalCount` count in `GetManyAsync` and `GetManyProjectionAsync` uses the same collation. A collation also
  changes how the filter compares strings (strength 1 or 2 is case-insensitive), so without it the count and the
  page disagree.
- The implicit conversion from `FindOptions<TEntity>` carries `Collation` (it already carries Sort/Limit/Skip).
- README: how to use it, and that an index serves a collated sort only when it was built with the same collation
  (`CreateIndexOptions.Collation` in `Indices`).
- Not in scope, noted as follow-ups: `OneOption` (sorted `GetOneAsync`, `UpdateOneAsync`, `DeleteOneAsync`),
  `PickOptions` (lockable), and keyset `GetPageAsync` / `CursorPager`, where the `$gt` cursor comparisons would need
  the collation too. Also the issue's optional per-collection default collation.

## Acceptance criteria

- With `new Collation("sv")`, `GetManyAsync`, `GetAsync`, `GetProjectionAsync` and `GetManyProjectionAsync` return
  Adams, Émile, Eriksson, Zander, Åberg, Ärlig, Öberg. Without it, binary order (control).
- Paged with `Skip`/`Limit` and the collation, a page holds the rows that belong on it.
- Filter `Value == "anna"` with `Collation("sv", strength: Secondary)` and `Limit = 2` over anna/Anna/ANNA/Bo:
  two items, `TotalCount` 3 (red before: the count ignores the collation and says 1).
- `(Options<T>)findOptions` keeps the collation (unit test, no server).
