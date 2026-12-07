using BoldMigrate.Core;
using BoldMigrate.Core.Common;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Infrastructure.Credentials;

namespace BoldMigrate.Engine.Ai;

/// <summary>
/// Turns "whatever the operator configured" into a provider that is safe to call, or an
/// <see cref="ErrorCatalogue"/> code explaining why there isn't one.
/// </summary>
public sealed class AiProviderFactory
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly ICredentialStore _credentials;
    private readonly MigrationSettings _settings;
    private readonly LocalClaudeKeyLocator? _localClaude;

    public const string HttpClientName = "bm-ai";

    public AiProviderFactory(
        IHttpClientFactory httpFactory,
        ICredentialStore credentials,
        MigrationSettings settings,
        LocalClaudeKeyLocator? localClaude = null)
    {
        _httpFactory = httpFactory;
        _credentials = credentials;
        _settings = settings;
        _localClaude = localClaude;
    }

    public sealed record Resolution(IAiVisionProvider? Provider, string? ErrorCode, string? ErrorMessage)
    {
        public bool Ok => Provider != null;

        public static Resolution Fail(string code, string message) => new(null, code, message);
    }

    /// <summary>
    /// Settings describe which provider is in use; the vault holds the key. An override is only
    /// supplied by the Test key button, where the operator is trying values they have not saved.
    /// </summary>
    public Resolution Resolve(
        string? providerIdOverride = null,
        string? modelOverride = null,
        string? apiKeyOverride = null,
        string? endpointOverride = null,
        string? deploymentOverride = null)
    {
        var providerId = Normalise(providerIdOverride) ?? Normalise(_settings.AiVisualProvider) ?? AiModels.Anthropic;
        var descriptor = AiModels.Find(providerId);
        if (descriptor == null)
        {
            return Resolution.Fail(ErrorCatalogue.Ai002, $"'{providerId}' is not a provider this build knows.");
        }

        var stored = _credentials.GetAiProviderCredentials(descriptor.Id);
        var apiKey = Normalise(apiKeyOverride) ?? Normalise(stored?.ApiKey) ?? FallbackKey(descriptor.Id);

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return Resolution.Fail(ErrorCatalogue.Ai001, ErrorCatalogue.FormatMessage(ErrorCatalogue.Ai001));
        }

        var timeout = _settings.AiVisualTimeoutSeconds;
        var http = _httpFactory.CreateClient(HttpClientName);

        if (descriptor.Id == AiModels.AzureOpenAi)
        {
            var endpoint = Normalise(endpointOverride) ?? Normalise(stored?.Endpoint) ?? Normalise(_settings.AiVisualEndpoint);
            var deployment = Normalise(deploymentOverride) ?? Normalise(stored?.Deployment) ?? Normalise(_settings.AiVisualDeployment);

            if (string.IsNullOrWhiteSpace(endpoint))
                return Resolution.Fail(ErrorCatalogue.Ai002, "Azure OpenAI needs the resource endpoint, for example https://my-resource.openai.azure.com.");

            if (string.IsNullOrWhiteSpace(deployment))
                return Resolution.Fail(ErrorCatalogue.Ai002, "Azure OpenAI needs the deployment name you gave the model.");

            var guard = CheckAzureEndpoint(endpoint);
            if (guard != null) return guard;

            return new Resolution(
                OpenAiCompatibleVisionProvider.ForAzure(http, apiKey!, endpoint!, deployment!, timeout), null, null);
        }

        var model = AiModels.ResolveModel(descriptor.Id, Normalise(modelOverride) ?? Normalise(_settings.AiVisualModel));
        if (string.IsNullOrWhiteSpace(model))
        {
            return Resolution.Fail(ErrorCatalogue.Ai002, $"No model is set for {descriptor.Name}.");
        }

        IAiVisionProvider provider = descriptor.Id switch
        {
            AiModels.Anthropic => new AnthropicVisionProvider(http, apiKey!, model, timeout),
            AiModels.OpenAi => OpenAiCompatibleVisionProvider.ForOpenAi(http, apiKey!, model, timeout),
            AiModels.Gemini => new GeminiVisionProvider(http, apiKey!, model, timeout),
            _ => null!
        };

        return provider == null
            ? Resolution.Fail(ErrorCatalogue.Ai002, $"'{descriptor.Id}' has no client in this build.")
            : new Resolution(provider, null, null);
    }

    /// <summary>
    /// Azure is the only provider whose host the operator types, so it is the only one that can be
    /// pointed at an internal address. The source-server allowlist is deliberately not applied: it
    /// exists to constrain which SSRS hosts are read, and an operator who set it would otherwise
    /// find their Azure endpoint blocked by it.
    /// </summary>
    public static Resolution? CheckAzureEndpoint(string? endpoint)
    {
        var check = OutboundUrlGuard.Check(endpoint);
        if (!check.Allowed)
        {
            return Resolution.Fail(ErrorCatalogue.Ai002, check.Reason ?? "The Azure OpenAI endpoint was rejected.");
        }

        if (!Uri.TryCreate(endpoint!.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return Resolution.Fail(ErrorCatalogue.Ai002, "The Azure OpenAI endpoint must use https.");
        }

        return null;
    }

    /// <summary>
    /// Which providers currently have a usable key. Never exposes the key itself.
    /// </summary>
    public bool HasKey(string providerId)
    {
        var id = Normalise(providerId);
        if (id == null) return false;
        var stored = _credentials.GetAiProviderCredentials(id);
        return !string.IsNullOrWhiteSpace(stored?.ApiKey) || !string.IsNullOrWhiteSpace(FallbackKey(id));
    }

    /// <summary>
    /// Where a key came from, for the settings tab: "vault", "crystal" (the Anthropic key already
    /// pasted for Crystal repair), one of the <see cref="LocalClaudeKeyLocator"/> sources
    /// ("environment", "claude-settings", "claude-apikeyhelper"), or "none".
    /// </summary>
    public string KeySource(string providerId)
    {
        var id = Normalise(providerId);
        if (id == null) return "none";

        if (!string.IsNullOrWhiteSpace(_credentials.GetAiProviderCredentials(id)?.ApiKey)) return "vault";
        if (id != AiModels.Anthropic) return "none";

        if (!string.IsNullOrWhiteSpace(_credentials.GetCrystalCredentials()?.AnthropicApiKey)) return "crystal";
        return ScanLocalClaude()?.Key?.Source ?? "none";
    }

    /// <summary>
    /// What a Claude installation on this machine offers, or null when the scan is switched off.
    /// Never returns a key to a caller that only wants to describe the state.
    /// </summary>
    /// <param name="allowHelperCommand">
    /// Whether this caller may run the operator's own <c>apiKeyHelper</c> command. A read-only
    /// description of the state must pass false: running a command is a side effect, and the
    /// endpoints that describe state are reachable by GET, which carries no CSRF check.
    /// </param>
    public LocalClaudeKeyLocator.LocalClaudeScan? ScanLocalClaude(bool forceRefresh = false, bool allowHelperCommand = true)
    {
        if (_localClaude == null || !_settings.AiAllowLocalClaudeKey) return null;
        return _localClaude.Scan(_settings.AiAllowLocalClaudeHelper && allowHelperCommand, forceRefresh);
    }

    /// <summary>
    /// An operator who already pasted an Anthropic key for the Crystal repair loop, or who has one
    /// configured for a Claude installation on this machine, gets visual review without configuring
    /// anything twice. No other provider has a key already sitting on the box.
    /// </summary>
    private string? FallbackKey(string providerId)
    {
        if (!string.Equals(providerId, AiModels.Anthropic, StringComparison.OrdinalIgnoreCase)) return null;

        return Normalise(_credentials.GetCrystalCredentials()?.AnthropicApiKey)
               ?? Normalise(ScanLocalClaude()?.Key?.ApiKey);
    }

    private static string? Normalise(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
