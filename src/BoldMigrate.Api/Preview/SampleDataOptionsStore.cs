using Microsoft.Extensions.Caching.Memory;

namespace BoldMigrate.Api.Preview;

/// <summary>
/// Where one run's sample-data choices live between the settings panel and the viewer.
///
/// Deliberately in memory and not in SQLite: sample data is a preview device, so a row count the
/// operator tried once should not outlive the app, and nothing about it belongs in a migration's
/// record. The viewer cannot read these off a query string - the Bold Reports viewer appends its own
/// path segments to the service URL - so both sides agree on this key instead.
/// </summary>
public static class SampleDataOptionsStore
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(8);

    private static string Key(Guid runId) => $"bm-sample-options:{runId:D}";

    public static SampleDataOptions Get(IMemoryCache cache, Guid runId) =>
        cache.TryGetValue(Key(runId), out SampleDataOptions? options) && options != null
            ? options
            : SampleDataOptions.Default;

    public static SampleDataOptions Set(IMemoryCache cache, Guid runId, SampleDataOptions options)
    {
        var normalized = options.Normalized();
        cache.Set(Key(runId), normalized, Lifetime);
        return normalized;
    }
}
