using System;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;

namespace Tharga.MongoDB.Internals;

internal class MongoUrlBuilder : IMongoUrlBuilder
{
    private readonly IHostEnvironment _hostEnvironment;

    public MongoUrlBuilder(IHostEnvironment hostEnvironment)
    {
        _hostEnvironment = hostEnvironment;
    }

    public MongoUrl Build(string connectionString, string databasePart)
    {
        var environmentReplacement = GetEnvironmentReplacement();
        var partReplacement = GetPartEnvironment(databasePart);

        var url = connectionString
            .Replace("{environment}", environmentReplacement)
            .Replace("{part}", partReplacement);

        //NOTE: No error here may carry the connection string: it holds the password, and these messages reach the
        //      startup check, the health check and the logs (#239).
        if (url.Contains("{"))
        {
            var variables = Regex.Matches(url, @"\{[A-Za-z_][A-Za-z0-9_]*\}").Select(x => x.Value).Distinct().ToArray();
            throw new InvalidOperationException(variables.Length > 0
                ? $"The connection string still contains variables: {string.Join(", ", variables)}."
                : "The connection string contains a '{' that is not a variable.");
        }

        try
        {
            return new MongoUrl(url);
        }
        catch (Exception)
        {
            //NOTE: The driver's message echoes the string: in full for one that is not MongoDB's, and for some
            //      malformed MongoDB ones too (mongodb://user:password without a host). Never pass it on.
            var trimmed = url.TrimStart();
            var isMongoDbUrl = trimmed.StartsWith("mongodb://", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("mongodb+srv://", StringComparison.OrdinalIgnoreCase);
            throw new MongoConfigurationException(isMongoDbUrl
                ? "The connection string is not a valid MongoDB connection string."
                : "The connection string is not a MongoDB connection string. It must start with mongodb:// or mongodb+srv://.");
        }
    }

    private static string GetPartEnvironment(string part)
    {
        var partString = !string.IsNullOrEmpty(part) ? $"_{part}" : "";
        return partString;
    }

    private string GetEnvironmentReplacement()
    {
        var environment = _hostEnvironment?.EnvironmentName;
        var environmentString = string.IsNullOrEmpty(environment) || environment == "Production" ? string.Empty : $"_{environment}";
        return environmentString;
    }
}