using System;
using Microsoft.Extensions.Configuration;

namespace ORM.Tests
{
    /// <summary>
    /// Provides a single access point for all test configuration.
    /// Loads settings from the shared appsettings.json (linked from the ORM project).
    /// </summary>
    public static class TestConfiguration
    {
        private static readonly IConfiguration _config = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: false)
            .AddEnvironmentVariables()
            .Build();

        public static string GetConnectionString() =>
            _config.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Missing ConnectionStrings:DefaultConnection in appsettings.json");
    }
}
