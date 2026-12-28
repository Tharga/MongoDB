# Plan: a connection string that is not MongoDB's is left alone, and no connection string reaches a message

## Branches

- `Tharga/MongoDB`: `fix/non-mongodb-connection-string` (from `origin/master` `52323f5`)

## Steps

- [x] 1. Tests first: configuration names (CI), URL builder messages (CI), startup check, logs and health check with a
      SQL Server string as the default (CI, no database), and a host with a SQL Server string beside MongoDB plus a
      malformed `mongodb://` name (Database). See them fail for the right reason (red).
      Done: `ConnectionStringConfigurationNameTests` (8), `MongoUrlBuilderMessageTests` (5),
      `NonMongoConnectionStringStartupTests` (4, CI, no database), `NonMongoConnectionStringMonitorTests` (3, Database);
      shared `Support/CapturingLogger` (keeps the exception, which `ListLogger` drops). Red: 13 failed, the 7 pins
      passed. The password showed in the startup result, logs, health check and fail-fast exception; both scans threw
      the driver's error; fail-fast stopped a host whose MongoDB was fine.
- [x] 2. Fix: leave non-MongoDB strings out of the configuration names (the default and empty values kept); replace the
      driver's parse error in `MongoUrlBuilder.Build` with a fixed message, and name the variables in the
      unresolved-variable error; the monitor's scan skips a context it cannot build. README note. Tests green on
      net10.0 and net11.0.
      Done. `RepositoryConfiguration.IsMongoDbConfiguration` (Debug log once per process per name: the type is
      transient). The builder catches any exception from `new MongoUrl` (not only `MongoConfigurationException`) and
      throws a `MongoConfigurationException` with no inner exception; the variables error names only `{identifier}`
      tokens. README, Configuration. 56 of 56 green on both frameworks (with the related existing classes).
- [x] 3. Verify: mutations (no name filter; filter without the default exception; driver message passed on; no skip
      in the scan) turn the tests red; Release build with 0 warnings; the full suite and the CI set.
      Done. Mutations, each confirmed applied in the diff: no name filter (3 red: the section test, the late-strings
      default test, fail-fast beside MongoDB; the SQL scan stays green, since the scan's skip covers it too); no default
      exemption (the late-strings default test red); driver message passed on (8 red); variables error echoing the
      string (1 red); no skip in the scan (the malformed-name scan red; the first try missed on CRLF and was redone).
      Release build 0 warnings. Full suite 2,334 (0 failed, 16 skipped); CI set 1,392.
- [~] 4. Close out: archive `feature.md` with an Outcome to `done/non-mongodb-connection-string.md`, add the Done
      entry, remove `plan/`, commit, then push and open the PR (with approval).

## Notes

- Driver 3.9.0 hides credentials in most `mongodb://` parse errors but not all (`mongodb://user:secret` is echoed), so
  the builder never passes the driver's message on.
