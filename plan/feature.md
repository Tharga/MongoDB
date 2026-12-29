# Feature: CI also builds and tests against the newest MongoDB.Driver (GitHub #248), and the fix it found (#249)

Branch: `chore/ci-newest-driver`, from `origin/master` (`66091cb`). The packages still depend on `MongoDB.Driver`
3.9.0 or later.

## The fix it found (#249)

From driver 3.14.1, `MongoUrl.ToString()` masks the credentials as `<redacted>`. Tharga read that text in three
places: the client cache key (users on one cluster shared a client), the pool-size override and the database-name
swap (both rebuilt the URL with `<redacted>` as user and password). All three now read `MongoUrl.Url`, which is
unmasked in every version and the same text as `ToString()` on 3.9.0. The database-name swap also sets the name
with the driver's builder, so options after the name no longer stop the swap.

## Goal

The package keeps `MongoDB.Driver` at a 3.9.0 minimum so that Cosmos DB accounts on server 4.2 keep working (#158).
The README tells apps on 4.4 or later to reference a newer driver directly, but CI only builds against 3.9.0, so
nobody tests that combination. Add a CI job that builds with the newest 3.x driver and runs the CI tests.

## Design

- **A build property for the driver version.** In `Tharga.MongoDB.csproj`, `MongoDriverVersion` defaults to `3.9.0`
  and the `MongoDB.Driver` reference uses it. A normal build, and the packed dependency, stay at 3.9.0. Passing
  `-p:MongoDriverVersion=3.*` overrides it. The existing `MicrosoftExtensionsVersion` property already works this way.
- **The newest 3.x, not a fixed version.** `3.*` resolves to the newest stable 3.x on every run (3.14.2 today), so the
  job never needs a bump and warns as soon as a driver release breaks something. It won't pick up a 4.0 driver;
  moving to a new major version is a decision of its own.
- **A separate job, `driver-latest`.** It's not a required check (those stay `build` and `security`), and release
  doesn't wait for it. A driver release that breaks it shows up red on PRs and master but doesn't block a merge.
- **The job proves which driver it used.** After restore it reads the resolved version from
  `Tharga.MongoDB/obj/project.assets.json`, writes it to the job summary, and fails if it's still 3.9. Without this,
  a broken property would leave the job quietly testing 3.9.0 again.
- **The guard test is left out of that run.** `DriverStillConnectsToCosmosDbServer42` gets a second trait,
  `Category=DriverHold`. The job excludes it next to `Category=Database`. The normal `build` job still runs it.
- **Warnings are reported, not gated.** A newer driver may mark APIs obsolete. The job writes the warning count to
  the summary as an early notice, and fails only on build errors or test failures.

## Docs

- `docs/articles/server-compatibility.md`: "up to 3.13.0" becomes 3.14.2 in both places. Add that CI also tests the
  newest 3.x driver.
- `README.md`: the compatibility paragraph says CI tests the newest 3.x driver as well.
- The csproj comment above the driver reference: "verified up to 3.13.0" becomes 3.14.2.

## Out of scope

- Lifting the hold (#158).
- MongoDB in CI: the job runs the same non-database tests as `build`. The database tests run locally against the
  newest driver once, in this change.
- Branch protection: unchanged. `driver-latest` can be made required later in the repo settings.
