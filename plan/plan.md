# Plan: dynamic registrations are resolved only for configurations with a static collection

## Branches

- `Tharga/MongoDB`: `fix/dynamic-registration-lookup` (from `origin/master` `5bb2745`)

## Steps

- [x] 1. Tests first: case 1 (no static collection), case 2 (a scanned collection in a configuration without a static
      collection), the non-MongoDB connection string pin, and the CI-level context test. See them fail for the right
      reason (red).
      - `MonitorDynamicRegistrationLookupTests` (Database): no static collection, `GetInstanceAsync` gives Dynamic with
        its collection type, and `CleanAsync` works; a scanned collection in a second configuration without a static
        collection is Dynamic; pin, the same in the configuration with the static collection; a non-MongoDB connection
        string (`Server=...;Trusted_Connection=True;`) does not stop the first. Red: 4 failed (NotInCode, and Clean
        refused "does not support Registration NotInCode"), the pin passed.
      - The host starts with `StartupConnectivity = Degrade` and one attempt: a non-MongoDB string never connects, and
        the default `FailFast` would stop the host.
      - No CI-level test: the context selection is one `Concat`/`Distinct`, not worth a helper. Noted in the PR.
- [x] 2. Fix the contexts in `GetLookups` and skip a configuration that cannot build a collection. Tests green on
      net10.0 and net11.0.
      - `GetLookups`: the configurations are the static collections' plus `GetDatabaseConfigurationNames()`, distinct,
        empty names dropped. `GetDynamicRegistrations`: building a collection is in a try; on failure, log at Debug and
        skip that configuration.
      - `MonitorTenantCollectionLookupTests` no longer registers the static collection that worked around this bug.
      - 10 of 10 (the new 5 and the tenant 5) on both frameworks.
- [x] 3. Verify: mutations (contexts back to static-only; no skip) turn the tests red; Release build with 0 warnings;
      the full suite and the CI set on both frameworks.
      - Static-only: 9 failed (the new 4 and the tenant 5), the pin passed. No skip: only the non-MongoDB test failed,
        with `MongoConfigurationException` "The connection string ... is not valid". Release build 0 warnings.
      - Full suite 2,272: 0 failed, 16 skipped. CI set (`--filter-not-trait "Category=Database"`) 1,344: 0 failed.
- [~] 4. Close out: archive `feature.md` with an Outcome to `done/dynamic-registration-lookup.md`, add the Done entry,
      remove `plan/`, commit, then push and open the PR (with approval).

## Notes

- #234's text is broader than the bug: in a configuration without a static collection, a used dynamic collection is
  classified through its entity type; only scanned ones are not. A host with no static collection at all is where
  everything is `NotInCode`.
- A non-MongoDB connection string still breaks `GetInstancesAsync` (its scan builds a service per configuration) and
  fails the startup connectivity check under `FailFast`. Out of scope; a host with one must start with `Degrade`.
