# Feature: dynamic registrations are resolved only for configurations with a static collection (GitHub #234)

Branch: `fix/dynamic-registration-lookup`, from `origin/master` (`5bb2745`). Version: a patch, from the tag. No new
public API.

## Goal

`DatabaseMonitor.GetLookups` builds its lookups once per process:

- `_staticLookup`, keyed by (configuration, collection name), from the registered static collections;
- `_dynamicLookup`, keyed by entity type name, and `_dynamicByNameLookup`, keyed by (configuration, collection name),
  both from `GetDynamicRegistrations(contexts)`, which builds each registered dynamic collection once per context.

The contexts are `staticLookup.Select(x => new DatabaseContext { ConfigurationName = x.Key.Item1 })`: only the
configurations that have a static collection. So:

1. **A host with no static collection at all** gets no dynamic registrations. Every collection is `NotInCode`, even one
   the code uses: Clean refuses it ("CleanAsync does not support Registration NotInCode"), and the Collections tab shows
   no entity type, collection type or declared indexes. Seen while reproducing #231.
2. **In a configuration without a static collection** (while another configuration has one), a used dynamic collection
   is still classified, through the entity type name in `_dynamicLookup`. But the name-keyed lookup has no entry for
   that configuration, so a default-named dynamic collection seen only by a database scan (never used in this process)
   is `NotInCode`.

The issue's text says "in a configuration without one, every dynamic collection is `NotInCode`"; case 2 shows that is
only so for collections seen by a scan. The PR states the exact scope.

## Scope

1. **Contexts.** Resolve dynamic registrations for every configuration the host has: the configurations of the static
   collections and `IRepositoryConfiguration.GetDatabaseConfigurationNames()` (connection strings, the configuration
   loader, and the default unless `ReadyCallback` is set), distinct. Read the names directly, not through
   `GetConfigurations()`, which throws before the monitor has started.
2. **Skip a configuration that cannot build a collection.** `ConnectionStrings` can hold strings that are not
   MongoDB's (SQL, Redis). Building a collection for such a configuration throws; skip that configuration for that
   collection type (log at Debug), so the lookup still completes and is cached.
3. **Tests first** (local MongoDB through a real host with the monitor on, `Category=Database`, so CI skips them):
   - Case 1: a host that registers only a dynamic collection. After the code uses it, `GetInstanceAsync` returns it as
     `Dynamic` with its collection type, and `CleanAsync` succeeds.
   - Case 2: a host with a static collection in the default configuration and a second configuration with only a
     dynamic collection. A collection with the dynamic type's default name, created directly in the second
     configuration's database and never used in the process, is returned by `GetInstanceAsync` as `Dynamic`.
   - Pin: a non-MongoDB connection string among the connection strings does not stop case 1 from working.
   - A CI-level test, if the context selection is pulled into an internal static helper: with no static collection,
     the contexts are the configured names.

## Out of scope

- `GetLookups` is built once and cached. With `ReadyCallback`, a lookup built before the connection strings arrive
  stays without them. Not changed here; noted.
- `GetInstancesAsync` lists every configured configuration, including a non-MongoDB connection string. Not changed
  here unless the tests show it breaks.
