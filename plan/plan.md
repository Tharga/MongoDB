# Plan: CI also builds and tests against the newest MongoDB.Driver (#248), and the masked-credentials fix (#249)

Scope: `plan/feature.md`. Branch `chore/ci-newest-driver`. One PR closes both issues: the fix comes first, and the new
job is the CI run that proves it on 3.14.x.

## Steps

- [x] 1. **Probe.** Added the `MongoDriverVersion` property, then restored and built with `-p:MongoDriverVersion=3.*`
  (3.14.2): 0 warnings. The full suite against the local MongoDB 8.2.5 had 8 of 2,418 failures (4 per framework): the
  guard test (expected, the red for step 3) and three `MongoDbClientProviderCacheKeyTests`. Stopped and reported.
  Filed as #249.
- [x] 2. **Fix #249.**
  - Tests first: a proxy-password case for the cache key, `Override_KeepsTheCredentials` (pool-size override) and
    `GetDatabaseUrl_WithDatabaseName_KeepsTheCredentials` (database-name swap).
  - Red on 3.14.2: 6 failures in the three classes. Red on 3.9.0: 1 failure, the database-name swap, which also
    loses its name when options follow it (`TrimEnd` trims a character set, not a suffix).
  - Fix: `MongoUrl.Url` instead of `ToString()` at the three sites, `ToMongoUrl().Url` instead of the builder's
    `ToString()` in the cache key, and the builder sets the database name. Green: 48 of 48 on both drivers and both
    frameworks.
  - [x] Mutations, run on 3.14.2, each applied and red: key from `ToString()` (4 failed), key from the builder's
    `ToString()` (4), pool override from `ToString()` (1), database swap from `ToString()` (1). Committed `6d30d07`.
- [x] 3. **Red for the job.** With the override and without the new exclusion, the guard test fails (seen in step 1).
  With the default, it passes.
- [x] 4. **CI job.** Add the `Category=DriverHold` trait to the guard test, the `driver-latest` job in `build.yml`
  (restore, version check, build, warning count, tests), and the doc updates (article, README, csproj comment). The
  build step sets `shell: bash` so `pipefail` makes a failed build fail the step despite `tee`.
- [x] 5. **Verify.** The job's commands locally: 3.14.2 resolved, 0 warnings, 1,448 passed, guard left out (so
  repeated `--filter-not-trait` works). The version comparison on sample versions. Mutation (a), a literal 3.9.0, is
  caught by the version check; mutation (b), no trait, fails the test step (2 failed). Full suite on 3.14.2 with the
  fix: 2,424, only the guard failing (2, by design). Default driver: Release build 0 warnings, the packed nuspec
  depends on `MongoDB.Driver` 3.9.0, full suite 2,424 (0 failed, 12 skipped), CI set 1,450, inspection 0. `obj` is
  back on 3.9.0.
  - Run the job's commands locally (the version check script included): green, with 3.14.2 named.
  - Default build plus `dotnet pack`: the nuspec still depends on `MongoDB.Driver` 3.9.0, and the guard test passes.
  - Repeated `--filter-not-trait`: confirm that both traits are excluded.
  - Mutations, each confirmed applied with `git diff`:
    - put the reference back to a literal 3.9.0: the version check fails;
    - drop the new trait: the job's test run fails on the guard test.
  - Release build with 0 warnings, the inspection at 0, the full suite on both drivers and the CI set.
  - Restore with the default afterwards, so local `obj` is back on 3.9.0.
- [~] 6. **Close-out.** Archive to `done/ci-newest-driver.md` with an Outcome section, add the Done entry, run
  `git rm -r plan` and commit "chore: ci newest driver complete". Push and open the PR only with your OK. On the
  PR, check that `driver-latest` runs green and its summary names 3.14.2.

## Notes

- **Cause of #249.** From driver 3.14.1, `MongoUrl.ToString()` and `MongoUrlBuilder.ToString()` mask the user, the
  password, `authMechanismProperties` values, `proxyUsername` and `proxyPassword` as `<redacted>` (3.14.0 doesn't).
  `MongoUrl.Url` stays unmasked and returns the same text as `ToString()` on 3.9.0.
- **The database-name swap is unreachable today.** Nothing creates `DatabaseContextWithFingerprint`, here or in the
  rest of the Toolkit. Fixed anyway, with a test, so it's right if anything uses it.
- **Side finding, not this change.** Driver 3.9.0 already depends on SharpCompress 0.48.1 and Snappier 1.3.1, while
  the csproj comments say 0.30.1 and 1.0.0. The Snappier floor's own drop condition (>= 1.3.1) is already met.
- **Release.** A patch: the fix changes no API and nothing on the default driver except the database-name swap.
