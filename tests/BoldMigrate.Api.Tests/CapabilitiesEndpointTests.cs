using System.Net;
using System.Text.Json;
using BoldMigrate.Engine.Conversion;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldMigrate.Api.Tests;

/// <summary>
/// The capability endpoint is what lets the desktop base install ship before the Crystal add-on
/// does (ADR-009). The console hides a workflow only because this endpoint says the converter is
/// not deployed, so "absent worker reports absent" is the claim the whole staged release rests on.
/// </summary>
public class CapabilitiesEndpointTests
{
    /// <summary>
    /// A locator pinned at an empty directory, which is what the desktop host registers: discovery
    /// is confined to the install folder instead of walking ancestor directories for repository
    /// build output.
    /// </summary>
    private sealed class NoWorkerHost : IDisposable
    {
        private readonly BoldMigrateApiFactory _root;
        private readonly WebApplicationFactory<Program> _pinned;
        private readonly string _emptyDir;

        public NoWorkerHost()
        {
            _emptyDir = Path.Combine(Path.GetTempPath(), "BoldMigrate_NoWorkers_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_emptyDir);

            _root = new BoldMigrateApiFactory();
            _pinned = _root.WithWebHostBuilder(builder =>
            {
                builder.ConfigureTestServices(services =>
                {
                    services.AddSingleton(new CrystalWorkerLocator(_emptyDir));
                    services.AddSingleton(new OfficeWorkerLocator(_emptyDir));
                });
            });
        }

        public HttpClient CreateClient() => _pinned.CreateClient();

        public void Dispose()
        {
            _pinned.Dispose();
            _root.Dispose();
            try
            {
                if (Directory.Exists(_emptyDir)) Directory.Delete(_emptyDir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public async Task ReportsCrystalAbsentWhenNoWorkerIsDeployed()
    {
        using var host = new NoWorkerHost();
        {
            using var client = host.CreateClient();

            var res = await client.GetAsync("/api/capabilities");
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            var root = doc.RootElement;

            Assert.False(root.GetProperty("crystal").GetProperty("installed").GetBoolean());
            Assert.False(root.GetProperty("office").GetProperty("word").GetBoolean());
            Assert.False(root.GetProperty("office").GetProperty("powerPoint").GetBoolean());

            var kinds = root.GetProperty("sourceKinds").EnumerateArray().ToList();

            // Every Crystal and Office intake is reported as not installed, and carries the error
            // code the operator would otherwise have hit at preflight.
            foreach (var kind in new[] { "CrystalFolder", "CrystalUpload" })
            {
                var entry = kinds.Single(k => k.GetProperty("kind").GetString() == kind);
                Assert.False(entry.GetProperty("installed").GetBoolean());
                Assert.Equal("CRY-001", entry.GetProperty("reason").GetString());
                Assert.False(string.IsNullOrWhiteSpace(entry.GetProperty("addOn").GetString()));
            }

            foreach (var kind in new[] { "WordUpload", "PowerPointUpload" })
            {
                var entry = kinds.Single(k => k.GetProperty("kind").GetString() == kind);
                Assert.False(entry.GetProperty("installed").GetBoolean());
                Assert.Equal("OFC-004", entry.GetProperty("reason").GetString());
            }

            // SSRS and local RDL never depend on a converter and must stay available.
            foreach (var kind in new[] { "SsrsRest", "SsrsSoap", "LocalRdlFolder" })
            {
                var entry = kinds.Single(k => k.GetProperty("kind").GetString() == kind);
                Assert.True(entry.GetProperty("installed").GetBoolean());
                Assert.Equal(JsonValueKind.Null, entry.GetProperty("reason").ValueKind);
            }
        }
    }

    /// <summary>
    /// Capability is a different question from existence. /api/sources must keep describing every
    /// source kind the build knows about, or the console would have no way to explain what the
    /// Crystal add-on adds once it is installed.
    /// </summary>
    [Fact]
    public async Task SourcesStillListsCrystalWhenItsWorkerIsAbsent()
    {
        using var host = new NoWorkerHost();
        using var client = host.CreateClient();

        using var doc = JsonDocument.Parse(await client.GetStringAsync("/api/sources"));
        var kinds = doc.RootElement.GetProperty("sources").EnumerateArray()
            .Select(s => s.GetProperty("kind").GetString())
            .ToList();

        Assert.Contains("CrystalFolder", kinds);
        Assert.Contains("CrystalUpload", kinds);
    }

    [Fact]
    public async Task ReportsCrystalDisabledWithInstallGuidanceWhenRuntimeAssembliesAreMissing()
    {
        if (!OperatingSystem.IsWindows()) return;

        var fakeWorkerDir = Path.Combine(Path.GetTempPath(), "BoldMigrate_FakeCrystalWorker_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fakeWorkerDir);
        File.WriteAllText(Path.Combine(fakeWorkerDir, CrystalWorkerLocator.X64ExecutableName), "stub");

        using var root = new BoldMigrateApiFactory();
        using var overridden = root.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(new CrystalWorkerLocator(fakeWorkerDir));
                services.AddSingleton<ICrystalRuntimeDetector>(new StubCrystalRuntimeDetector(false, null));
            });
        });

        try
        {
            using var client = overridden.CreateClient();
            var res = await client.GetAsync("/api/capabilities");
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            var crystal = doc.RootElement.GetProperty("crystal");
            Assert.True(crystal.GetProperty("workerInstalled").GetBoolean());
            Assert.False(crystal.GetProperty("runtimeInstalled").GetBoolean());
            Assert.False(crystal.GetProperty("installed").GetBoolean());
            Assert.Equal("CRY-002", crystal.GetProperty("reason").GetString());
            Assert.Contains("SAP Crystal Reports", crystal.GetProperty("missingPackagesMessage").GetString() ?? string.Empty);
        }
        finally
        {
            try { Directory.Delete(fakeWorkerDir, recursive: true); } catch { }
        }
    }

    private sealed class StubCrystalRuntimeDetector(bool installed, string? bitness) : ICrystalRuntimeDetector
    {
        public CrystalRuntimeProbeResult Probe() => new(installed, bitness);
    }
}
