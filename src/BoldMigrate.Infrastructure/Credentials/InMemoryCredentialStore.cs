using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BoldMigrate.Core.Enums;

namespace BoldMigrate.Infrastructure.Credentials;

public sealed class CrystalCredentialSet
{
    public string? LicenseKey { get; set; }
    public bool IsOfflineKey { get; set; }
    public string? DatabaseLogonsJson { get; set; }
    public string? AnthropicApiKey { get; set; }
}

/// <summary>
/// One bring-your-own-key AI provider's configuration. <see cref="Endpoint"/> and
/// <see cref="Deployment"/> are used by Azure OpenAI only, where the operator supplies the host
/// and names the model themselves.
/// </summary>
public sealed class AiProviderCredentialSet
{
    public string ProviderId { get; set; } = string.Empty;
    public string? ApiKey { get; set; }
    public string? Endpoint { get; set; }
    public string? Deployment { get; set; }
}

/// <summary>
/// The SMTP account the "report a problem" mail is sent through. The password is the only secret;
/// the rest lives beside it so the whole account is one vault entry.
/// </summary>
public sealed class SupportMailCredentialSet
{
    public string? Host { get; set; }
    public int Port { get; set; } = 587;

    /// <summary><c>starttls</c> (default) or <c>none</c>.</summary>
    public string Security { get; set; } = "starttls";

    public string? UserName { get; set; }
    public string? Password { get; set; }

    /// <summary>The From address. Blank falls back to <see cref="UserName"/>.</summary>
    public string? FromAddress { get; set; }

    /// <summary>
    /// Testing only: when set, support mail goes here instead of the built-in support address.
    /// Only ever read from the vault, never from a request.
    /// </summary>
    public string? RecipientOverride { get; set; }
}

public interface ICredentialStore : IDisposable
{
    CredentialMode ActiveMode { get; }
    void SetMode(CredentialMode mode);

    void SetSourceCredential(string key, NetworkCredential credential);
    NetworkCredential? GetSourceCredential(string key);

    /// <summary>
    /// Stores the account a shared data source connects with. SSRS never exports stored
    /// data source passwords, so these are entered in Step 1 and reused by the local
    /// report viewer/designer. Keyed by the data source's catalog item id.
    /// </summary>
    void SetDataSourceCredential(string dataSourceKey, NetworkCredential credential);
    NetworkCredential? GetDataSourceCredential(string dataSourceKey);
    void RemoveDataSourceCredential(string dataSourceKey);

    void SetDestinationToken(string token);
    string? GetDestinationToken();

    void SetCrystalCredentials(CrystalCredentialSet credentials);
    CrystalCredentialSet? GetCrystalCredentials();
    void ClearCrystalCredentials();

    /// <summary>
    /// Stores one AI provider's key. These never reach SQLite, settings.json or the log — the
    /// vault is the only place they live, and only its encrypted-at-rest mode writes them to disk.
    /// </summary>
    void SetAiProviderCredentials(AiProviderCredentialSet credentials);
    AiProviderCredentialSet? GetAiProviderCredentials(string providerId);
    IReadOnlyCollection<string> GetConfiguredAiProviders();
    void ClearAiProviderCredentials(string providerId);

    /// <summary>Stores the SMTP account used to send support requests. Vault only — never SQLite, settings.json or a log.</summary>
    void SetSupportMailCredentials(SupportMailCredentialSet credentials);
    SupportMailCredentialSet? GetSupportMailCredentials();
    void ClearSupportMailCredentials();

    /// <summary>
    /// Clears credentials scoped to a migration run (source/destination tokens, SQL data sources,
    /// and Crystal database logons) while keeping tool-wide AI provider keys and Crystal license.
    /// </summary>
    void ClearRunCredentials();

    void ClearAll();
}

/// <summary>
/// Thread-safe credential vault supporting InMemory (volatile) and encrypted local persistence (DPAPI on Windows / AES-GCM key on Linux).
/// </summary>
public class InMemoryCredentialStore : ICredentialStore
{
    private readonly Dictionary<string, NetworkCredential> _sourceCreds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, NetworkCredential> _dsCreds = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private readonly string? _encryptedVaultPath;
    private readonly string? _keyFilePath;
    private readonly Dictionary<string, AiProviderCredentialSet> _aiCredentials = new(StringComparer.OrdinalIgnoreCase);
    private string? _destinationToken;
    private CrystalCredentialSet? _crystalCredentials;
    private SupportMailCredentialSet? _supportMail;
    private CredentialMode _mode = CredentialMode.InMemory;
    private bool _disposed;

    public InMemoryCredentialStore(string? encryptedStoreDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(encryptedStoreDirectory))
        {
            Directory.CreateDirectory(encryptedStoreDirectory);
            _encryptedVaultPath = Path.Combine(encryptedStoreDirectory, "credentials.vault");
            _keyFilePath = Path.Combine(encryptedStoreDirectory, "credentials.key");
            TryLoadEncryptedVault();
        }
    }

    public CredentialMode ActiveMode
    {
        get { lock (_lock) return _mode; }
    }

    public void SetMode(CredentialMode mode)
    {
        lock (_lock)
        {
            _mode = mode;
            if (mode == CredentialMode.InMemory)
            {
                DeleteEncryptedVault();
            }
            else if (mode == CredentialMode.DpapiLocal)
            {
                PersistEncryptedVault();
            }
        }
    }

    public void SetSourceCredential(string key, NetworkCredential credential)
    {
        lock (_lock)
        {
            _sourceCreds[key] = credential;
            if (_mode == CredentialMode.DpapiLocal) PersistEncryptedVault();
        }
    }

    public NetworkCredential? GetSourceCredential(string key)
    {
        lock (_lock) return _sourceCreds.TryGetValue(key, out var cred) ? cred : null;
    }

    public void SetDataSourceCredential(string dataSourceKey, NetworkCredential credential)
    {
        lock (_lock)
        {
            _dsCreds[dataSourceKey] = credential;
            if (_mode == CredentialMode.DpapiLocal) PersistEncryptedVault();
        }
    }

    public NetworkCredential? GetDataSourceCredential(string dataSourceKey)
    {
        lock (_lock) return _dsCreds.TryGetValue(dataSourceKey, out var cred) ? cred : null;
    }

    public void RemoveDataSourceCredential(string dataSourceKey)
    {
        lock (_lock)
        {
            _dsCreds.Remove(dataSourceKey);
            if (_mode == CredentialMode.DpapiLocal) PersistEncryptedVault();
        }
    }

    public void SetDestinationToken(string token)
    {
        lock (_lock)
        {
            _destinationToken = token;
            if (_mode == CredentialMode.DpapiLocal) PersistEncryptedVault();
        }
    }

    public string? GetDestinationToken()
    {
        lock (_lock) return _destinationToken;
    }

    public void SetCrystalCredentials(CrystalCredentialSet credentials)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        lock (_lock)
        {
            _crystalCredentials = CloneCrystalCredentials(credentials);
            if (_mode == CredentialMode.DpapiLocal) PersistEncryptedVault();
        }
    }

    public CrystalCredentialSet? GetCrystalCredentials()
    {
        lock (_lock) return _crystalCredentials != null ? CloneCrystalCredentials(_crystalCredentials) : null;
    }

    public void ClearCrystalCredentials()
    {
        lock (_lock)
        {
            _crystalCredentials = null;
            if (_mode == CredentialMode.DpapiLocal) PersistEncryptedVault();
        }
    }

    public void SetAiProviderCredentials(AiProviderCredentialSet credentials)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        if (string.IsNullOrWhiteSpace(credentials.ProviderId))
            throw new ArgumentException("ProviderId is required.", nameof(credentials));

        lock (_lock)
        {
            _aiCredentials[credentials.ProviderId.Trim()] = CloneAiCredentials(credentials);
            if (_mode == CredentialMode.DpapiLocal) PersistEncryptedVault();
        }
    }

    public AiProviderCredentialSet? GetAiProviderCredentials(string providerId)
    {
        if (string.IsNullOrWhiteSpace(providerId)) return null;
        lock (_lock)
        {
            return _aiCredentials.TryGetValue(providerId.Trim(), out var creds) ? CloneAiCredentials(creds) : null;
        }
    }

    public IReadOnlyCollection<string> GetConfiguredAiProviders()
    {
        lock (_lock)
        {
            return _aiCredentials
                .Where(kv => !string.IsNullOrWhiteSpace(kv.Value.ApiKey))
                .Select(kv => kv.Key)
                .ToArray();
        }
    }

    public void ClearAiProviderCredentials(string providerId)
    {
        if (string.IsNullOrWhiteSpace(providerId)) return;
        lock (_lock)
        {
            _aiCredentials.Remove(providerId.Trim());
            if (_mode == CredentialMode.DpapiLocal) PersistEncryptedVault();
        }
    }

    public void SetSupportMailCredentials(SupportMailCredentialSet credentials)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        lock (_lock)
        {
            _supportMail = CloneSupportMail(credentials);
            if (_mode == CredentialMode.DpapiLocal) PersistEncryptedVault();
        }
    }

    public SupportMailCredentialSet? GetSupportMailCredentials()
    {
        lock (_lock) return _supportMail != null ? CloneSupportMail(_supportMail) : null;
    }

    public void ClearSupportMailCredentials()
    {
        lock (_lock)
        {
            _supportMail = null;
            if (_mode == CredentialMode.DpapiLocal) PersistEncryptedVault();
        }
    }

    public void ClearRunCredentials()
    {
        lock (_lock)
        {
            _sourceCreds.Clear();
            _dsCreds.Clear();
            _destinationToken = null;
            if (_crystalCredentials != null)
            {
                _crystalCredentials.DatabaseLogonsJson = null;
            }
            if (_mode == CredentialMode.DpapiLocal) PersistEncryptedVault();
        }
    }

    public void ClearAll()
    {
        lock (_lock)
        {
            _sourceCreds.Clear();
            _dsCreds.Clear();
            _destinationToken = null;
            _crystalCredentials = null;
            _aiCredentials.Clear();
            _supportMail = null;
            DeleteEncryptedVault();
        }
    }

    /// <summary>
    /// <c>AiProviderCredentials</c> is nullable with a default so a vault written by an earlier
    /// build still deserializes rather than being discarded as corrupt.
    /// </summary>
    private sealed record PersistedVaultDto(
        Dictionary<string, CredDto> SourceCreds,
        Dictionary<string, CredDto> DsCreds,
        string? DestinationToken,
        CrystalCredentialSet? CrystalCredentials = null,
        Dictionary<string, AiProviderCredentialSet>? AiProviderCredentials = null,
        SupportMailCredentialSet? SupportMail = null);

    private sealed record CredDto(string UserName, string Password, string Domain);

    private static CrystalCredentialSet CloneCrystalCredentials(CrystalCredentialSet src) => new()
    {
        LicenseKey = src.LicenseKey,
        IsOfflineKey = src.IsOfflineKey,
        DatabaseLogonsJson = src.DatabaseLogonsJson,
        AnthropicApiKey = src.AnthropicApiKey
    };

    private static SupportMailCredentialSet CloneSupportMail(SupportMailCredentialSet src) => new()
    {
        Host = src.Host,
        Port = src.Port,
        Security = src.Security,
        UserName = src.UserName,
        Password = src.Password,
        FromAddress = src.FromAddress,
        RecipientOverride = src.RecipientOverride
    };

    private static AiProviderCredentialSet CloneAiCredentials(AiProviderCredentialSet src) => new()
    {
        ProviderId = src.ProviderId,
        ApiKey = src.ApiKey,
        Endpoint = src.Endpoint,
        Deployment = src.Deployment
    };

    private void PersistEncryptedVault()
    {
        if (string.IsNullOrEmpty(_encryptedVaultPath)) return;
        try
        {
            var dto = new PersistedVaultDto(
                _sourceCreds.ToDictionary(k => k.Key, k => new CredDto(k.Value.UserName, k.Value.Password, k.Value.Domain)),
                _dsCreds.ToDictionary(k => k.Key, k => new CredDto(k.Value.UserName, k.Value.Password, k.Value.Domain)),
                _destinationToken,
                _crystalCredentials != null ? CloneCrystalCredentials(_crystalCredentials) : null,
                _aiCredentials.ToDictionary(k => k.Key, k => CloneAiCredentials(k.Value)),
                _supportMail != null ? CloneSupportMail(_supportMail) : null);

            var plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(dto));
            byte[] protectedBytes;

            if (OperatingSystem.IsWindows())
            {
                protectedBytes = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
            }
            else
            {
                protectedBytes = ProtectAesGcm(plain);
            }

            File.WriteAllBytes(_encryptedVaultPath, protectedBytes);
        }
        catch
        {
            // Never crash callers on optional encrypted vault flush failure
        }
    }

    private void TryLoadEncryptedVault()
    {
        if (string.IsNullOrEmpty(_encryptedVaultPath) || !File.Exists(_encryptedVaultPath)) return;
        try
        {
            var cipher = File.ReadAllBytes(_encryptedVaultPath);
            byte[] plain;
            if (OperatingSystem.IsWindows())
            {
                plain = ProtectedData.Unprotect(cipher, null, DataProtectionScope.CurrentUser);
            }
            else
            {
                plain = UnprotectAesGcm(cipher);
            }

            var dto = JsonSerializer.Deserialize<PersistedVaultDto>(plain);
            if (dto == null) return;

            _mode = CredentialMode.DpapiLocal;
            foreach (var kv in dto.SourceCreds)
                _sourceCreds[kv.Key] = new NetworkCredential(kv.Value.UserName, kv.Value.Password, kv.Value.Domain);
            foreach (var kv in dto.DsCreds)
                _dsCreds[kv.Key] = new NetworkCredential(kv.Value.UserName, kv.Value.Password, kv.Value.Domain);
            _destinationToken = dto.DestinationToken;
            _crystalCredentials = dto.CrystalCredentials != null ? CloneCrystalCredentials(dto.CrystalCredentials) : null;

            _supportMail = dto.SupportMail != null ? CloneSupportMail(dto.SupportMail) : null;

            _aiCredentials.Clear();
            if (dto.AiProviderCredentials != null)
            {
                foreach (var kv in dto.AiProviderCredentials)
                {
                    if (kv.Value == null) continue;
                    _aiCredentials[kv.Key] = CloneAiCredentials(kv.Value);
                }
            }
        }
        catch
        {
            // Corrupt or wrong-user vault is ignored cleanly
        }
    }

    private void DeleteEncryptedVault()
    {
        try
        {
            if (!string.IsNullOrEmpty(_encryptedVaultPath) && File.Exists(_encryptedVaultPath))
                File.Delete(_encryptedVaultPath);
        }
        catch { }
    }

    private byte[] GetOrCreateAesKey()
    {
        if (string.IsNullOrEmpty(_keyFilePath)) return RandomNumberGenerator.GetBytes(32);
        if (File.Exists(_keyFilePath))
        {
            var existing = File.ReadAllBytes(_keyFilePath);
            if (existing.Length == 32) return existing;
        }

        var key = RandomNumberGenerator.GetBytes(32);
        File.WriteAllBytes(_keyFilePath, key);
        if (!OperatingSystem.IsWindows())
        {
            try { File.SetUnixFileMode(_keyFilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
        }
        return key;
    }

    private byte[] ProtectAesGcm(byte[] plain)
    {
        var key = GetOrCreateAesKey();
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plain, cipher, tag);

        var result = new byte[12 + 16 + cipher.Length];
        Buffer.BlockCopy(nonce, 0, result, 0, 12);
        Buffer.BlockCopy(tag, 0, result, 12, 16);
        Buffer.BlockCopy(cipher, 0, result, 28, cipher.Length);
        return result;
    }

    private byte[] UnprotectAesGcm(byte[] blob)
    {
        if (blob.Length < 28) throw new CryptographicException("Invalid encrypted vault payload.");
        var key = GetOrCreateAesKey();
        var nonce = blob[..12];
        var tag = blob[12..28];
        var cipher = blob[28..];
        var plain = new byte[cipher.Length];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(nonce, cipher, tag, plain);
        return plain;
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            lock (_lock)
            {
                _sourceCreds.Clear();
                _dsCreds.Clear();
                _destinationToken = null;
                _crystalCredentials = null;
                _aiCredentials.Clear();
                _supportMail = null;
            }
            _disposed = true;
        }
        GC.SuppressFinalize(this);
    }
}
