using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using BoldMigrate.Infrastructure.Credentials;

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
    internal static void ApplyCredentials(ProcessStartInfo psi, ICredentialStore credStore)
    {
        var creds = credStore.GetCrystalCredentials();
        if (creds == null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(creds.LicenseKey))
        {
            psi.Environment["BOLD_LICENSE_KEY"] = creds.LicenseKey.Trim();
            psi.Environment["BOLD_LICENSE_OFFLINE"] = creds.IsOfflineKey ? "1" : "0";
        }

        if (!string.IsNullOrWhiteSpace(creds.DatabaseLogonsJson))
        {
            psi.Environment["RPTTORDL_DB_LOGONS"] = creds.DatabaseLogonsJson;
        }

        if (!string.IsNullOrWhiteSpace(creds.AnthropicApiKey))
        {
            psi.Environment["ANTHROPIC_API_KEY"] = creds.AnthropicApiKey.Trim();
        }
    }
}
