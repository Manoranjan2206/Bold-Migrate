using System.Net;
using System.Security.Cryptography;
using BoldMigrate.Core;
using BoldMigrate.Core.Common;
using BoldMigrate.Core.Dto;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Interfaces;

namespace BoldMigrate.Infrastructure.SourceAdapters;

/// <summary>
/// Strictly read-only <see cref="ISourceCatalog"/> implementation for a local folder of SAP Crystal Reports (.rpt) files.
/// </summary>
public class CrystalFolderSourceAdapter : ISourceCatalog
{
    private readonly string _folderPath;
    private readonly string _folderPrefix;
    private readonly bool _recursive;
    private readonly IReadOnlyList<string>? _allowedRoots;

    public CrystalFolderSourceAdapter(
        string folderPath,
        bool recursive = true,
        IEnumerable<string>? allowedRoots = null)
    {
        _allowedRoots = allowedRoots?.Where(r => !string.IsNullOrWhiteSpace(r)).ToArray();
        _folderPath = LocalFolderGuard.ValidateFolderPath(folderPath, nameof(folderPath), _allowedRoots);
        _folderPrefix = _folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        _recursive = recursive;
    }

    public string FolderPath => _folderPath;

    public SourceCapabilities Capabilities =>
        SourceCapabilities.CanListFolders | SourceCapabilities.CanReportModifiedUtc;

    public Task<SourceProbeResult> ProbeAsync(string baseUrl, NetworkCredential? credential, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var candidate = string.IsNullOrWhiteSpace(baseUrl) ? _folderPath : baseUrl;
        if (!LocalFolderGuard.TryValidateFolderPath(candidate, _allowedRoots, out var fullPath, out var error))
        {
            return Task.FromResult(new SourceProbeResult
            {
                Success = false,
                ErrorCode = ErrorCatalogue.Src001,
                ErrorMessage = error ?? "Invalid Crystal source folder path."
            });
        }

        if (!Directory.Exists(fullPath))
        {
            return Task.FromResult(new SourceProbeResult
            {
                Success = false,
                ErrorCode = ErrorCatalogue.Src001,
                ErrorMessage = $"Source folder does not exist: '{fullPath}'."
            });
        }

        try
        {
            // Verify directory readability without writing anything to the source folder.
            using var enumerator = Directory.EnumerateFileSystemEntries(fullPath).GetEnumerator();
            _ = enumerator.MoveNext();

            return Task.FromResult(new SourceProbeResult
            {
                Success = true,
                SourceVersion = "SAP Crystal Reports (.rpt folder)",
                AuthMode = "Local File System"
            });
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return Task.FromResult(new SourceProbeResult
            {
                Success = false,
                ErrorCode = ErrorCatalogue.Src001,
                ErrorMessage = $"Cannot read source folder '{fullPath}': {ex.Message}"
            });
        }
    }

    public async Task<IReadOnlyList<string>> ListFoldersAsync(CancellationToken ct = default)
    {
        var items = await ListItemsAsync(ct);
        return items.Where(i => i.ItemType == ItemType.Folder).Select(i => i.Path).ToList();
    }

    public async Task<IReadOnlyList<CatalogItemDto>> ListItemsAsync(CancellationToken ct = default)
    {
        if (!Directory.Exists(_folderPath))
        {
            throw new DirectoryNotFoundException($"Source folder does not exist: '{_folderPath}'.");
        }

        var items = new List<CatalogItemDto>();
        var seenFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (_recursive)
        {
            var directories = Directory.EnumerateDirectories(_folderPath, "*", SearchOption.AllDirectories)
                .OrderBy(d => d, StringComparer.OrdinalIgnoreCase);

            foreach (var dir in directories)
            {
                ct.ThrowIfCancellationRequested();
                EnsureInsideRoot(dir);

                var relDir = Path.GetRelativePath(_folderPath, dir).Replace('\\', '/').Trim('/');
                if (string.IsNullOrEmpty(relDir)) continue;

                var catalogPath = "/" + relDir;
                if (!seenFolders.Add(catalogPath)) continue;

                var info = new DirectoryInfo(dir);
                var parentPath = GetParentCatalogPath(catalogPath);

                items.Add(new CatalogItemDto
                {
                    Id = catalogPath,
                    Name = info.Name,
                    Path = catalogPath,
                    ParentPath = parentPath,
                    ItemType = ItemType.Folder,
                    SizeBytes = 0,
                    ModifiedUtc = DateTime.SpecifyKind(info.LastWriteTimeUtc, DateTimeKind.Utc),
                    SourceFormat = SourceItemFormat.Unknown
                });
            }
        }

        var searchOption = _recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var rptFiles = Directory.EnumerateFiles(_folderPath, "*", searchOption)
            .Where(f => f.EndsWith(".rpt", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);

        foreach (var file in rptFiles)
        {
            ct.ThrowIfCancellationRequested();
            EnsureInsideRoot(file);

            var relPath = Path.GetRelativePath(_folderPath, file).Replace('\\', '/').TrimStart('/');
            var info = new FileInfo(file);
            var reportName = Path.GetFileNameWithoutExtension(info.Name);
            var relDir = Path.GetDirectoryName(relPath)?.Replace('\\', '/').Trim('/') ?? string.Empty;
            var parentPath = string.IsNullOrEmpty(relDir) ? "/" : "/" + relDir;
            var catalogPath = parentPath == "/" ? "/" + reportName : $"{parentPath}/{reportName}";

            var hash = await ComputeSha256Async(file, ct);
            var isValidOle = CrystalOleValidator.IsValidOleCompoundFile(file);

            items.Add(new CatalogItemDto
            {
                Id = "/" + relPath,
                Name = reportName,
                Path = catalogPath,
                ParentPath = parentPath,
                ItemType = isValidOle ? ItemType.Report : ItemType.Unsupported,
                SizeBytes = info.Length,
                ModifiedUtc = DateTime.SpecifyKind(info.LastWriteTimeUtc, DateTimeKind.Utc),
                SourceFormat = SourceItemFormat.Rpt,
                SourceContentHash = hash,
                ErrorCode = isValidOle ? null : ErrorCatalogue.Src010
            });
        }

        return items;
    }

    public async Task<byte[]> GetDefinitionAsync(string itemId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(itemId))
        {
            throw new ArgumentException("Item identifier is required.", nameof(itemId));
        }

        if (itemId.Contains("..", StringComparison.Ordinal) || itemId.Contains(':', StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Unsafe item identifier '{itemId}'.");
        }

        var rel = itemId.Replace('\\', '/').TrimStart('/');
        if (string.IsNullOrWhiteSpace(rel))
        {
            throw new ArgumentException("Item identifier cannot be empty.", nameof(itemId));
        }

        var candidate = Path.GetFullPath(Path.Combine(_folderPath, rel.Replace('/', Path.DirectorySeparatorChar)));
        EnsureInsideRoot(candidate);

        if (!File.Exists(candidate) && !candidate.EndsWith(".rpt", StringComparison.OrdinalIgnoreCase))
        {
            var withExt = Path.GetFullPath(candidate + ".rpt");
            EnsureInsideRoot(withExt);
            if (File.Exists(withExt))
            {
                candidate = withExt;
            }
        }

        if (!File.Exists(candidate))
        {
            throw new FileNotFoundException($"Source Crystal report '{itemId}' was not found.", candidate);
        }

        return await File.ReadAllBytesAsync(candidate, ct);
    }

    public Task<IReadOnlyList<DataSourceRef>> GetDataSourcesForItemAsync(string itemId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<DataSourceRef>>(Array.Empty<DataSourceRef>());

    public Task<IReadOnlyList<ParameterDef>> GetParametersAsync(string reportId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ParameterDef>>(Array.Empty<ParameterDef>());

    public Task<IReadOnlyList<PolicyEntry>> GetPoliciesAsync(string itemId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<PolicyEntry>>(Array.Empty<PolicyEntry>());

    public Task<IReadOnlyList<SubscriptionInfo>> ListSubscriptionsAsync(string reportPath, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<SubscriptionInfo>>(Array.Empty<SubscriptionInfo>());

    public Task<byte[]> RenderAsync(string reportId, string format, IDictionary<string, string> parameters, CancellationToken ct = default) =>
        throw new NotSupportedException("Crystal folder source adapter does not support source-server rendering.");

    private void EnsureInsideRoot(string candidatePath)
    {
        var full = Path.GetFullPath(candidatePath);
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (!full.StartsWith(_folderPrefix, comparison))
        {
            throw new UnauthorizedAccessException($"Path '{full}' escapes source folder '{_folderPath}'.");
        }
    }

    private static string GetParentCatalogPath(string catalogPath)
    {
        var idx = catalogPath.LastIndexOf('/');
        if (idx <= 0) return "/";
        return catalogPath[..idx];
    }

    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct)
    {
        await using var fs = File.OpenRead(filePath);
        var hashBytes = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }
}
