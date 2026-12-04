namespace BoldMigrate.Engine.Ai;

/// <summary>
/// Describes one bring-your-own-key vision provider.
/// </summary>
/// <param name="Id">Stable lower-case identifier used in settings, the vault and the API.</param>
/// <param name="Name">Display name for the settings tab.</param>
/// <param name="DefaultModel">
/// Pre-filled model id. Empty for Azure OpenAI, where the "model" is whatever the operator named
/// their deployment — a guess there would be wrong every time.
/// </param>
/// <param name="RequiresEndpoint">The operator supplies the host (Azure only, so it is SSRF-guarded).</param>
/// <param name="RequiresDeployment">The operator supplies a deployment name (Azure only).</param>
/// <param name="KeyHint">What the key looks like, shown under the password field.</param>
public sealed record AiProviderDescriptor(
    string Id,
    string Name,
    string DefaultModel,
    bool RequiresEndpoint,
    bool RequiresDeployment,
    string KeyHint);

/// <summary>
/// The shipped provider catalogue. Model ids churn faster than anything else in this feature, so
/// they live in exactly one place and the UI treats them as editable defaults rather than a
/// closed list.
/// </summary>
public static class AiModels
{
    public const string Anthropic = "anthropic";
    public const string OpenAi = "openai";
    public const string Gemini = "gemini";
    public const string AzureOpenAi = "azure-openai";

    public static readonly IReadOnlyList<AiProviderDescriptor> Providers =
    [
        new(Anthropic, "Anthropic (Claude)", "claude-sonnet-5-5", false, false, "Starts with sk-ant-"),
        new(OpenAi, "OpenAI", "gpt-4o", false, false, "Starts with sk-"),
        new(Gemini, "Google Gemini", "gemini-2.0-flash", false, false, "Starts with AIza"),
        new(AzureOpenAi, "Azure OpenAI", "", true, true, "Azure resource key")
    ];

    public static AiProviderDescriptor? Find(string? providerId) =>
        string.IsNullOrWhiteSpace(providerId)
            ? null
            : Providers.FirstOrDefault(p => string.Equals(p.Id, providerId.Trim(), StringComparison.OrdinalIgnoreCase));

    public static bool IsKnown(string? providerId) => Find(providerId) != null;

    /// <summary>
    /// Resolves the model to call: the operator's value when they set one, otherwise the shipped
    /// default. Azure returns empty, because its deployment name is the only valid answer.
    /// </summary>
    public static string ResolveModel(string? providerId, string? configuredModel)
    {
        if (!string.IsNullOrWhiteSpace(configuredModel)) return configuredModel.Trim();
        return Find(providerId)?.DefaultModel ?? string.Empty;
    }
}
