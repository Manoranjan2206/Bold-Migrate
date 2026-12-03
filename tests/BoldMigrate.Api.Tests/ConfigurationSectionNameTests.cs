using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace BoldMigrate.Api.Tests;

/// <summary>
/// The product was renamed to Bold Reports Migrate and its configuration section with it. An
/// installation that already has a <c>BoldMigrate:*</c> appsettings.json, or a set of
/// <c>BoldMigrate__*</c> environment variables, must keep working untouched — so both section
/// names bind, and a key present in both resolves to the new one.
/// </summary>
public class ConfigurationSectionNameTests
{
    private sealed class SectionFactory : WebApplicationFactory<Program>
    {
        private readonly string _tempRoot = Path.Combine(
            Path.GetTempPath(), "BoldMigrate_SectionTests_" + Guid.NewGuid().ToString("N"));

        /// <summary>Section name to write the staging path under, or null to omit it.</summary>
        public string? LegacyStagingPath { get; set; }
        public string? CurrentStagingPath { get; set; }

        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            var dataDir = Path.Combine(_tempRoot, "data");
            var logsDir = Path.Combine(_tempRoot, "logs");
            Directory.CreateDirectory(dataDir);
            Directory.CreateDirectory(logsDir);

            // Deliberately under the legacy section: every other test in this suite relies on it,
            // and the host must still honour it.
            builder.UseSetting("BoldMigrate:DatabasePath", Path.Combine(dataDir, "test.db"));
            builder.UseSetting("BoldMigrate:LogsPath", logsDir);

            if (LegacyStagingPath != null)
            {
                Directory.CreateDirectory(LegacyStagingPath);
                builder.UseSetting("BoldMigrate:StagingRootPath", LegacyStagingPath);
            }

            if (CurrentStagingPath != null)
            {
                Directory.CreateDirectory(CurrentStagingPath);
                builder.UseSetting("BoldReportsMigrate:StagingRootPath", CurrentStagingPath);
            }
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (!disposing) return;
            try
            {
                if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true);
            }
            catch { }
        }
    }

    private static async Task<string?> ReadStagingRootPathAsync(SectionFactory factory)
    {
        using var client = factory.CreateClient();
        var json = await client.GetFromJsonAsync<JsonElement>("/api/settings");
        return json.TryGetProperty("Staging.RootPath", out var value) ? value.GetString() : null;
    }

    [Fact]
    public async Task LegacyBoldMigrateSection_StillBinds()
    {
        var staging = Path.Combine(Path.GetTempPath(), "bm-legacy-" + Guid.NewGuid().ToString("N"));
        using var factory = new SectionFactory { LegacyStagingPath = staging };

        Assert.Equal(staging, await ReadStagingRootPathAsync(factory));
    }

    [Fact]
    public async Task BoldReportsMigrateSection_Binds()
    {
        var staging = Path.Combine(Path.GetTempPath(), "brm-current-" + Guid.NewGuid().ToString("N"));
        using var factory = new SectionFactory { CurrentStagingPath = staging };

        Assert.Equal(staging, await ReadStagingRootPathAsync(factory));
    }

    [Fact]
    public async Task WhenBothSectionsSetTheSameKey_TheNewNameWins()
    {
        var legacy = Path.Combine(Path.GetTempPath(), "bm-legacy-" + Guid.NewGuid().ToString("N"));
        var current = Path.Combine(Path.GetTempPath(), "brm-current-" + Guid.NewGuid().ToString("N"));
        using var factory = new SectionFactory { LegacyStagingPath = legacy, CurrentStagingPath = current };

        Assert.Equal(current, await ReadStagingRootPathAsync(factory));
    }
}
