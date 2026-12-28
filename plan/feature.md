# Feature: a connection string that is not MongoDB's is left alone, and no connection string reaches a message (GitHub #239)

Branch: `fix/non-mongodb-connection-string`, from `origin/master` (`52323f5`). Version: a patch, from the tag. No
public API change.

## Goal

Every name under `ConnectionStrings` is taken as a MongoDB configuration
(`RepositoryConfiguration.GetDatabaseConfigurationNames()`). A host that also keeps a SQL Server or Redis connection
string there:

- **does not start** under the default `StartupConnectivity = FailFast`: the startup check counts that string as an
  unreachable MongoDB connection;
- **loses the Collections tab** under `Degrade`: `GetInstancesAsync` builds a service for every configuration, the
  driver throws `MongoConfigurationException` for that string, and the whole listing fails;
- **writes its password to the logs**: the driver's parse error echoes the string in full. The startup check logs the
  exception at Warning and keeps `ex.Message` as the connection's message, which then also goes into the Critical
  startup line, the action event, `MongoStartupFailure.Summary`, `MongoStartupConnectivityException`, and the health
  check's description and data (often served over HTTP).

Checked on driver 3.9.0: for a `mongodb://` string the driver usually hides the user name and password
(`mongodb://<hidden>@host/db`), but not always (`mongodb://user:secret` without a host is echoed in full). A SQL
Server or Redis string is always echoed in full. Also found: the built-in URL builder's own error for an unresolved
variable (`ConnectionString '...' still contains variables.`) echoes the string, password included.

## Scope

1. **Only MongoDB connection strings are configurations.** `GetDatabaseConfigurationNames()` leaves out a name under
   `ConnectionStrings` whose value is set and does not start with `mongodb://` or `mongodb+srv://` (case and
   surrounding spaces ignored, so a mistyped MongoDB string still fails at startup). Logged once per name at Debug,
   the name only. Kept as now:
   - the default configuration name, whatever its value: a string there is meant for MongoDB, and a wrong one should
     still stop the startup;
   - an empty value (a placeholder filled in by user secrets, the environment or a `ConnectionStringLoader`);
   - names from `ConfigurationLoader`.

   Every caller of the list skips the name: the startup check, the firewall step, the collection cache, the monitor's
   scan and lookups.
2. **A parse error never carries the connection string.** In the built-in `MongoUrlBuilder.Build`, a
   `MongoConfigurationException` from the driver is replaced by one with a fixed message and no inner exception:
   "not a MongoDB connection string (it must start with mongodb:// or mongodb+srv://)" or "not a valid MongoDB
   connection string". The unresolved-variable error names the variables, not the string. Fixed where the string is
   parsed, so every path is covered (the startup check, health check, startup failure, firewall step, monitor, index
   assurance, and the application's own calls), rather than each catch.
3. **One configuration that cannot be built does not break the Collections tab.** `DatabaseMonitor.GetInstancesAsync`
   skips a context whose service cannot be built (logged at Warning with the configuration name and the exception
   type) and lists the others. With (1) a SQL Server string no longer gets there, but a malformed MongoDB string under
   the default or a used name still would.
4. **Docs.** README, Configuration: only `mongodb://` and `mongodb+srv://` values under `ConnectionStrings` are
   configurations; others are left alone.

## Tests first

- **CI.** Configuration names: a SQL Server and a Redis string are left out; `mongodb://`, `mongodb+srv://`, a
  differently cased or space-padded MongoDB string, an empty value and the default name (even with a SQL Server
  string) are kept.
- **CI.** `MongoUrlBuilder.Build`: a SQL Server string and `mongodb://user:secret` each throw
  `MongoConfigurationException` with no password anywhere in `ToString()`; an unresolved variable names the variable
  and not the password.
- **CI, host without a database.** Default configuration set to a SQL Server string with a password, `Degrade`: the
  startup result's message, every captured log line and the health check's description and data hold no password.
- **Database.** A host with MongoDB as the default and a SQL Server string under another name starts under
  `FailFast`, and `GetInstancesAsync` lists the collections. A second name with a malformed `mongodb://` string does not
  stop the listing.

## Out of scope (noted)

- The firewall step stops at the first configuration that throws (one `try` around the loop), so a malformed MongoDB
  string under a name with firewall settings stops it opening the rest. Its message is safe after (2). Could be its
  own issue.
- A custom `IMongoUrlBuilder` owns its own error messages.
- With a `ConnectionStringLoader`, the check reads the value under `ConnectionStrings`, not the loader's: a name whose
  value there is a SQL Server string but which the loader gives a MongoDB string for would be left out. Unlikely; noted.
- The #234 guard in `GetDynamicRegistrations` stays.
