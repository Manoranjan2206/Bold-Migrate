using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BoldMigrate.Api.Middleware;
using BoldMigrate.Core;
using BoldMigrate.Infrastructure.Credentials;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldMigrate.Api.Tests;

/// <summary>
/// The AI configuration surface. The rule these tests hold to is simple and worth stating: a key
/// goes in and never comes back out, and nothing here reaches a real provider.
/// </summary>
public class AiEndpointTests
{
    private const string Csrf = "test-csrf-token-value";

    private static HttpRequestMessage Post(string url, object body)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        req.Headers.Add("Cookie", $"{SecurityMiddleware.CsrfCookieName}={Csrf}");
        req.Headers.Add(SecurityMiddleware.CsrfHeaderName, Csrf);
        req.Headers.Add("Origin", "http://localhost");
        return req;
    }

    [Fact]
    public async Task ProvidersListsEveryProviderAndNeverReturnsAKey()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ICredentialStore>()
                .SetAiProviderCredentials(new AiProviderCredentialSet
                {
                    ProviderId = "openai",
                    ApiKey = "sk-this-must-never-be-returned"
                });
        }

        var res = await client.GetAsync("/api/migration/ai/providers");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var payload = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain("sk-this-must-never-be-returned", payload, StringComparison.Ordinal);

        using var doc = JsonDocument.Parse(payload);
        var providers = doc.RootElement.GetProperty("providers").EnumerateArray().ToList();
        Assert.Equal(4, providers.Count);

        var openAi = providers.Single(p => p.GetProperty("id").GetString() == "openai");
        Assert.True(openAi.GetProperty("hasKey").GetBoolean());
        Assert.Equal("vault", openAi.GetProperty("keySource").GetString());

        var azure = providers.Single(p => p.GetProperty("id").GetString() == "azure-openai");
        Assert.True(azure.GetProperty("requiresEndpoint").GetBoolean());
        Assert.False(azure.GetProperty("hasKey").GetBoolean());
    }

    [Fact]
    public async Task SavingAKeyStoresItInTheVaultAndReportsOnlyThatItExists()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        var res = await client.SendAsync(Post(
            "/api/migration/ai/credentials",
            new { providerId = "anthropic", apiKey = "sk-ant-stored-by-the-test" }));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var payload = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain("sk-ant-stored-by-the-test", payload, StringComparison.Ordinal);
        Assert.Contains("\"hasKey\":true", payload, StringComparison.Ordinal);

        using var scope = factory.Services.CreateScope();
        var stored = scope.ServiceProvider.GetRequiredService<ICredentialStore>()
            .GetAiProviderCredentials("anthropic");
        Assert.Equal("sk-ant-stored-by-the-test", stored?.ApiKey);
    }

    [Fact]
    public async Task AnAzureEndpointPointingAtInstanceMetadataIsRefusedAtSaveTime()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        var res = await client.SendAsync(Post("/api/migration/ai/credentials", new
        {
            providerId = "azure-openai",
            apiKey = "azure-secret",
            endpoint = "http://169.254.169.254/latest/meta-data",
            deployment = "vision"
        }));

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);

        using var scope = factory.Services.CreateScope();
        Assert.Null(scope.ServiceProvider.GetRequiredService<ICredentialStore>()
            .GetAiProviderCredentials("azure-openai"));
    }

    [Fact]
    public async Task TestKeyWithNoKeyConfiguredReportsAi001RatherThanCallingOut()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        var res = await client.SendAsync(Post("/api/migration/ai/test-key", new { providerId = "gemini" }));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal(ErrorCatalogue.Ai001, doc.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task AiSettingsRoundTripThroughTheSettingsEndpoint()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        var current = await client.GetFromJsonAsync<Dictionary<string, JsonElement>>("/api/settings");
        Assert.NotNull(current);

        var payload = current!.ToDictionary(kv => kv.Key, kv => (object?)kv.Value);
        payload["Ai.Visual.Provider"] = "gemini";
        payload["Ai.Visual.Model"] = "gemini-2.0-flash";
        payload["Ai.Visual.TimeoutSeconds"] = 120;
        payload["Ai.MaxImageEdge"] = 1024;

        var put = new HttpRequestMessage(HttpMethod.Put, "/api/settings") { Content = JsonContent.Create(payload) };
        put.Headers.Add("Cookie", $"{SecurityMiddleware.CsrfCookieName}={Csrf}");
        put.Headers.Add(SecurityMiddleware.CsrfHeaderName, Csrf);
        put.Headers.Add("Origin", "http://localhost");
        var saved = await client.SendAsync(put);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        var reloaded = await client.GetFromJsonAsync<Dictionary<string, JsonElement>>("/api/settings");
        Assert.Equal("gemini", reloaded!["Ai.Visual.Provider"].GetString());
        Assert.Equal(120, reloaded["Ai.Visual.TimeoutSeconds"].GetInt32());
        Assert.Equal(1024, reloaded["Ai.MaxImageEdge"].GetInt32());
    }

    [Fact]
    public async Task AnOutOfRangeTimeoutIsClampedRatherThanRejected()
    {
        using var factory = new BoldMigrateApiFactory();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        var current = await client.GetFromJsonAsync<Dictionary<string, JsonElement>>("/api/settings");
        var payload = current!.ToDictionary(kv => kv.Key, kv => (object?)kv.Value);
        payload["Ai.Visual.TimeoutSeconds"] = 99999;

        var put = new HttpRequestMessage(HttpMethod.Put, "/api/settings") { Content = JsonContent.Create(payload) };
        put.Headers.Add("Cookie", $"{SecurityMiddleware.CsrfCookieName}={Csrf}");
        put.Headers.Add(SecurityMiddleware.CsrfHeaderName, Csrf);
        put.Headers.Add("Origin", "http://localhost");

        var saved = await client.SendAsync(put);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        var reloaded = await client.GetFromJsonAsync<Dictionary<string, JsonElement>>("/api/settings");
        Assert.Equal(600, reloaded!["Ai.Visual.TimeoutSeconds"].GetInt32());
    }
}
