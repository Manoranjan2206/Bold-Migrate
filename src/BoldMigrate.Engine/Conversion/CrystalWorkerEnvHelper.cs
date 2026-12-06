using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Engine.Ai;
using BoldMigrate.Infrastructure.Credentials;
using BoldMigrate.Workers.Protocol;

namespace BoldMigrate.Engine.Conversion;

internal static class CrystalWorkerEnvHelper
{
    internal static readonly JsonSerializerOptions ProtocolJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    /// <summary>
    /// Injects volatile/DPAPI Crystal secrets into the child worker process environment only.
    /// Never passes credentials via CLI arguments or persists plaintext files.
    /// </summary>
    internal static void ApplyCredentials(
        ProcessStartInfo psi,
        ICredentialStore credStore,
        MigrationSettings? settings = null,
        CrystalWorkerOptions? options = null,
        LocalClaudeKeyLocator? localClaude = null)
    {
        var creds = credStore.GetCrystalCredentials();
        if (creds != null)
        {
            if (!string.IsNullOrWhiteSpace(creds.LicenseKey))
            {
                psi.Environment["BOLD_LICENSE_KEY"] = creds.LicenseKey.Trim();
                psi.Environment["BOLD_LICENSE_OFFLINE"] = creds.IsOfflineKey ? "1" : "0";
            }

            if (!string.IsNullOrWhiteSpace(creds.DatabaseLogonsJson))
            {
                psi.Environment["RPTTORDL_DB_LOGONS"] = creds.DatabaseLogonsJson;
            }
        }

        var provider = MigrationSettings.NormalizeAiProvider(options?.AiProvider ?? settings?.AiVisualProvider);
        var providerCred = credStore.GetAiProviderCredentials(provider);
        var apiKey = providerCred?.ApiKey?.Trim();
        if (string.IsNullOrWhiteSpace(apiKey) && provider == AiModels.Anthropic && !string.IsNullOrWhiteSpace(creds?.AnthropicApiKey))
        {
            apiKey = creds!.AnthropicApiKey!.Trim();
        }
        if (string.IsNullOrWhiteSpace(apiKey) && provider == AiModels.Anthropic && (settings?.AiAllowLocalClaudeKey ?? true))
        {
            apiKey = localClaude?.Scan(settings?.AiAllowLocalClaudeHelper ?? true)?.Key?.ApiKey?.Trim();
        }

        psi.Environment["AI_PROVIDER"] = provider;
        var model = AiModels.ResolveModel(provider, !string.IsNullOrWhiteSpace(options?.AiModel) ? options!.AiModel : settings?.AiVisualModel);
        if (!string.IsNullOrWhiteSpace(model))
        {
            psi.Environment["AI_MODEL"] = model;
        }

        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            psi.Environment["AI_API_KEY"] = apiKey;
            if (provider == AiModels.Anthropic)
            {
                psi.Environment["ANTHROPIC_API_KEY"] = apiKey;
            }
        }

        if (provider == AiModels.AzureOpenAi)
        {
            var endpoint = (options?.AiEndpoint ?? providerCred?.Endpoint ?? settings?.AiVisualEndpoint)?.Trim().TrimEnd('/');
            var deployment = (options?.AiDeployment ?? providerCred?.Deployment ?? settings?.AiVisualDeployment)?.Trim();
            if (!string.IsNullOrWhiteSpace(endpoint) && AiProviderFactory.CheckAzureEndpoint(endpoint) == null)
            {
                psi.Environment["AI_ENDPOINT"] = endpoint;
            }
            if (!string.IsNullOrWhiteSpace(deployment))
            {
                psi.Environment["AI_DEPLOYMENT"] = deployment;
            }
        }
    }
}
