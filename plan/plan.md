# Plan: a connection string that is not MongoDB's is left alone, and no connection string reaches a message

## Branches

- `Tharga/MongoDB`: `fix/non-mongodb-connection-string` (from `origin/master` `52323f5`)

## Steps

- [~] 1. Tests first: configuration names (CI), URL builder messages (CI), startup check, logs and health check with a
      SQL Server string as the default (CI, no database), and a host with a SQL Server string beside MongoDB plus a
      malformed `mongodb://` name (Database). See them fail for the right reason (red).
- [ ] 2. Fix: leave non-MongoDB strings out of the configuration names (the default and empty values kept); replace the
      driver's parse error in `MongoUrlBuilder.Build` with a fixed message, and name the variables in the
      unresolved-variable error; the monitor's scan skips a context it cannot build. README note. Tests green on
      net10.0 and net11.0.
- [ ] 3. Verify: mutations (no name filter; filter without the default exception; driver message passed on; no skip
      in the scan) turn the tests red; Release build with 0 warnings; the full suite and the CI set.
- [ ] 4. Close out: archive `feature.md` with an Outcome to `done/non-mongodb-connection-string.md`, add the Done
      entry, remove `plan/`, commit, then push and open the PR (with approval).

## Notes

- Driver 3.9.0 hides credentials in most `mongodb://` parse errors but not all (`mongodb://user:secret` is echoed), so
  the builder never passes the driver's message on.
