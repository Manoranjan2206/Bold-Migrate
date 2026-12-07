using BoldMigrate.Core;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Engine.Ai;
using BoldMigrate.Infrastructure.Credentials;
using Microsoft.AspNetCore.Mvc;

namespace BoldMigrate.Api.Controllers;

/// <summary>
/// Configuration surface for the bring-your-own-key AI reviewer.
///
/// Keys arrive here and go straight to <see cref="ICredentialStore"/>. They are never written to
/// SQLite, to settings.json, or to a log line, and no response from this controller ever contains
/// one — the UI is told only whether a key exists and where it came from.
/// </summary>
[ApiController]
[Route("api/migration/ai")]
public class AiController : ControllerBase
{
    private readonly ICredentialStore _credStore;
    private readonly AiProviderFactory _providers;
    private readonly MigrationSettings _settings;
    private readonly ILogger<AiController> _logger;

    public AiController(
        ICredentialStore credStore,
        AiProviderFactory providers,
        MigrationSettings settings,
        ILogger<AiController> logger)
    {
        _credStore = credStore;
        _providers = providers;
        _settings = settings;
        _logger = logger;
    }

    [HttpGet("providers")]
    public IActionResult GetProviders()
    {
        var active = MigrationSettings.NormalizeAiProvider(_settings.AiVisualProvider);

        var providers = AiModels.Providers.Select(p =>
        {
            var stored = _credStore.GetAiProviderCredentials(p.Id);
            return new
            {
                id = p.Id,
                name = p.Name,
                defaultModel = p.DefaultModel,
                requiresEndpoint = p.RequiresEndpoint,
                requiresDeployment = p.RequiresDeployment,
                keyHint = p.KeyHint,
                hasKey = _providers.HasKey(p.Id),
                keySource = _providers.KeySource(p.Id),
                // Endpoint and deployment are not secrets, and showing them back saves the
                // operator retyping an Azure resource name they already entered.
                endpoint = stored?.Endpoint,
                deployment = stored?.Deployment
            };
        }).ToList();

        return Ok(new
        {
            success = true,
            activeProvider = active,
            activeModel = AiModels.ResolveModel(active, _settings.AiVisualModel),
            timeoutSeconds = _settings.AiVisualTimeoutSeconds,
            maxImageEdge = _settings.AiMaxImageEdge,
            maxPerRun = _settings.AiVisualMaxPerRun,
            localClaude = DescribeLocalClaude(),
            providers
        });
    }

    /// <summary>
    /// Re-scans this machine for an Anthropic key a Claude installation already has, bypassing the
    /// locator's cache. A POST because it may run the operator's own apiKeyHelper command.
    /// The key is used, never returned.
    /// </summary>
    [HttpPost("detect-local-key")]
    public IActionResult DetectLocalKey()
    {
        var local = DescribeLocalClaude(forceRefresh: true, allowHelperCommand: true);

        return Ok(new
        {
            success = true,
            localClaude = local,
            providerId = AiModels.Anthropic,
            hasKey = _providers.HasKey(AiModels.Anthropic),
            keySource = _providers.KeySource(AiModels.Anthropic)
        });
    }

    /// <summary>
    /// What this machine offers, with no secret in it. "detail" is a path or a command name the
    /// operator can act on; the key itself never leaves the process.
    /// </summary>
    /// <param name="allowHelperCommand">
    /// Only the POST may run the operator's apiKeyHelper. The GET is reachable cross-origin without
    /// a CSRF check, so describing the state must never start a process.
    /// </param>
    private object DescribeLocalClaude(bool forceRefresh = false, bool allowHelperCommand = false)
    {
        var scan = _providers.ScanLocalClaude(forceRefresh, allowHelperCommand);

        return new
        {
            enabled = _settings.AiAllowLocalClaudeKey,
            helperAllowed = _settings.AiAllowLocalClaudeHelper,
            detected = scan?.Key != null,
            source = scan?.Key?.Source,
            detail = scan?.Key?.Detail,
            claudeInstalled = scan?.ClaudeInstalled ?? false,
            subscriptionLoginOnly = scan?.SubscriptionLoginOnly ?? false,
            note = scan?.Note
                ?? (_settings.AiAllowLocalClaudeKey
                    ? null
                    : "Picking up a key from a local Claude installation is switched off (Ai.AllowLocalClaudeKey).")
        };
    }

    [HttpPost("credentials")]
    public IActionResult SetCredentials([FromBody] AiCredentialsRequest req)
    {
        var descriptor = AiModels.Find(req?.ProviderId);
        if (descriptor == null)
        {
            return BadRequest(new { success = false, message = "Unknown AI provider." });
        }

        if (req!.ClearKey)
        {
            _credStore.ClearAiProviderCredentials(descriptor.Id);
            _logger.LogInformation("Cleared the stored AI provider key for {Provider}.", descriptor.Id);
            return Ok(BuildStatus(descriptor.Id));
        }

        var existing = _credStore.GetAiProviderCredentials(descriptor.Id);

        var endpoint = Pick(req.Endpoint, existing?.Endpoint)?.TrimEnd('/');
        if (descriptor.RequiresEndpoint && !string.IsNullOrWhiteSpace(endpoint))
        {
            // Azure is the only provider whose host the operator types, so it is checked here, at
            // save time, as well as before every call.
            var rejected = AiProviderFactory.CheckAzureEndpoint(endpoint);
            if (rejected != null)
            {
                return BadRequest(new { success = false, message = rejected.ErrorMessage });
            }
        }

        var apiKey = Pick(req.ApiKey, existing?.ApiKey);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return BadRequest(new { success = false, message = "An API key is required." });
        }

        _credStore.SetAiProviderCredentials(new AiProviderCredentialSet
        {
            ProviderId = descriptor.Id,
            ApiKey = apiKey,
            Endpoint = endpoint,
            Deployment = Pick(req.Deployment, existing?.Deployment)
        });

        _logger.LogInformation("Stored an AI provider key for {Provider} in the credential vault.", descriptor.Id);

        return Ok(BuildStatus(descriptor.Id));
    }

    /// <summary>
    /// A ~16-token text round trip. It proves the key is accepted <em>and</em> that the named
    /// model exists, so a mistyped model id fails here rather than silently at review time.
    /// </summary>
    [HttpPost("test-key")]
    public async Task<IActionResult> TestKey([FromBody] AiTestKeyRequest req, CancellationToken ct)
    {
        var providerId = req?.ProviderId ?? _settings.AiVisualProvider;

        var resolution = _providers.Resolve(
            providerId,
            req?.Model,
            req?.ApiKey,
            req?.Endpoint,
            req?.Deployment);

        if (!resolution.Ok)
        {
            return Ok(new
            {
                success = false,
                provider = AiModels.Find(providerId)?.Id ?? providerId,
                model = req?.Model ?? string.Empty,
                errorCode = resolution.ErrorCode,
                message = resolution.ErrorMessage
            });
        }

        var result = await resolution.Provider!.TestKeyAsync(ct);

        _logger.Log(
            result.Success ? LogLevel.Information : LogLevel.Warning,
            "AI provider key test for {Provider} model {Model}: {Outcome}.",
            result.ProviderId,
            result.Model,
            result.Success ? "accepted" : "rejected");

        return Ok(new
        {
            success = result.Success,
            provider = result.ProviderId,
            model = result.Model,
            errorCode = result.Success ? null : ErrorCatalogue.Ai002,
            message = result.Message
        });
    }

    private object BuildStatus(string providerId)
    {
        var stored = _credStore.GetAiProviderCredentials(providerId);
        return new
        {
            success = true,
            providerId,
            hasKey = _providers.HasKey(providerId),
            keySource = _providers.KeySource(providerId),
            endpoint = stored?.Endpoint,
            deployment = stored?.Deployment
        };
    }

    /// <summary>
    /// Treats an omitted or blank field as "leave what is already stored", so the UI can send a
    /// partial update without round-tripping a key it is never shown.
    /// </summary>
    private static string? Pick(string? incoming, string? existing) =>
        string.IsNullOrWhiteSpace(incoming) ? existing : incoming.Trim();
}

public class AiCredentialsRequest
{
    public string? ProviderId { get; set; }
    public string? ApiKey { get; set; }
    public string? Endpoint { get; set; }
    public string? Deployment { get; set; }
    public bool ClearKey { get; set; }
}

public class AiTestKeyRequest
{
    public string? ProviderId { get; set; }
    public string? Model { get; set; }

    /// <summary>A key the operator is trying but has not saved. Blank uses the stored one.</summary>
    public string? ApiKey { get; set; }

    public string? Endpoint { get; set; }
    public string? Deployment { get; set; }
}
