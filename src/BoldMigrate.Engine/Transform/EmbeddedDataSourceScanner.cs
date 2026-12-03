using System.Xml.Linq;
using BoldMigrate.Core.Common;
using BoldMigrate.Engine.Logging;

namespace BoldMigrate.Engine.Transform;

/// <summary>
/// Report-level ("embedded") data sources: a <c>&lt;DataSource&gt;</c> that carries its own
/// <c>&lt;ConnectionProperties&gt;</c> instead of pointing at a shared <c>.rsds</c>.
///
/// These were the blind spot of the whole credential story. The Discovered Data Sources drawer only
/// ever listed standalone <c>.rsds</c> files, the bulk remap only ever rewrote those, and the upload
/// filtered a report's data sources down to the ones with a SharedReference - so an embedded
/// connection string travelled to Bold Reports verbatim, still pointing at whatever server the source
/// environment used, with nothing in the UI saying so.
///
/// Every Crystal-converted report is in that blind spot by construction: the Crystal engine
/// synthesises an embedded connection string for SQL, ODBC, OLE DB, Oracle, PostgreSQL, XML, OData
/// and DB2 rather than emitting a shared data source.
/// </summary>
public static class EmbeddedDataSourceScanner
{
    /// <summary>
    /// One embedded connection, with its connection string exactly as the RDL holds it - which may
    /// include a password. Nothing may log it or put it in a response body: call
    /// <see cref="EmbeddedDataSource.Redacted"/> first. The raw form exists because the upload needs
    /// it to create the matching server-side data source.
    /// </summary>
    /// <param name="DataSourceName">The RDL's <c>&lt;DataSource Name="…"&gt;</c>, which is also the key
    /// Bold Reports binds a report's data source by.</param>
    /// <param name="Provider">The <c>&lt;DataProvider&gt;</c>, e.g. SQL, OLEDB, ODBC, ORACLE.</param>
    /// <param name="IntegratedSecurity">The connection asks for the caller's Windows identity.</param>
    /// <param name="Server">Best-effort server read out of the connection string, for the remap UI.</param>
    /// <param name="Database">Best-effort database, likewise.</param>
    public sealed record EmbeddedDataSource(
        string DataSourceName,
        string Provider,
        string ConnectString,
        bool IntegratedSecurity,
        string? Server,
        string? Database)
    {
        /// <summary>The same row with the connection string safe to display, log or serialize.</summary>
        public EmbeddedDataSource Redacted() =>
            this with { ConnectString = Redactor.RedactConnectionString(ConnectString) };
    }

    /// <summary>
    /// Every embedded data source in one RDL. A shared reference is not one of these: it already has
    /// a home in the Discovered Data Sources drawer.
    /// </summary>
    public static IReadOnlyList<EmbeddedDataSource> Read(byte[] rdl)
    {
        var found = new List<EmbeddedDataSource>();
        if (rdl == null || rdl.Length == 0) return found;

        XDocument doc;
        try
        {
            doc = SafeXml.LoadBytes(rdl);
        }
        catch (Exception)
        {
            // A file that will not parse has nothing to list; the compatibility check reports it.
            return found;
        }

        foreach (var ds in doc.Descendants().Where(e => e.Name.LocalName == "DataSource"))
        {
            if (!string.IsNullOrWhiteSpace(Child(ds, "DataSourceReference")?.Value)) continue;

            var properties = ds.Elements().FirstOrDefault(e => e.Name.LocalName == "ConnectionProperties");
            if (properties == null) continue;

            var connect = Child(properties, "ConnectString")?.Value ?? string.Empty;
            var provider = Child(properties, "DataProvider")?.Value ?? "SQL";
            var integrated = Child(properties, "IntegratedSecurity")?.Value;

            found.Add(new EmbeddedDataSource(
                ds.Attribute("Name")?.Value ?? string.Empty,
                provider.Trim(),
                connect,
                string.Equals(integrated?.Trim(), "true", StringComparison.OrdinalIgnoreCase) || LooksIntegrated(connect),
                ValueOf(connect, ServerKeys),
                ValueOf(connect, DatabaseKeys)));
        }

        return found;
    }

    /// <summary>
    /// Rewrites the connection strings of one RDL and reports what changed. Returns the new document
    /// bytes, or null when nothing matched - an unchanged report must not be re-staged, which is what
    /// lets a dry run and a real run share this one method.
    /// </summary>
    public static RemapResult Remap(byte[] rdl, RemapRequest request)
    {
        var changes = new List<RemapChange>();
        if (rdl == null || rdl.Length == 0) return new RemapResult(null, changes);

        XDocument doc;
        try
        {
            doc = SafeXml.LoadBytes(rdl);
        }
        catch (Exception)
        {
            return new RemapResult(null, changes);
        }

        foreach (var ds in doc.Descendants().Where(e => e.Name.LocalName == "DataSource"))
        {
            if (!string.IsNullOrWhiteSpace(Child(ds, "DataSourceReference")?.Value)) continue;

            var name = ds.Attribute("Name")?.Value ?? string.Empty;
            if (request.DataSourceNames is { Count: > 0 } wanted &&
                !wanted.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var properties = ds.Elements().FirstOrDefault(e => e.Name.LocalName == "ConnectionProperties");
            var connectElement = properties == null ? null : Child(properties, "ConnectString");
            if (connectElement == null) continue;

            var before = connectElement.Value ?? string.Empty;
            var after = Rewrite(before, request);
            if (string.Equals(before, after, StringComparison.Ordinal)) continue;

            connectElement.Value = after;
            // Both sides redacted: a change row travels into a response body and a log line.
            changes.Add(new RemapChange(
                name,
                Redactor.RedactConnectionString(before),
                Redactor.RedactConnectionString(after)));
        }

        if (changes.Count == 0) return new RemapResult(null, changes);

        using var memory = new MemoryStream();
        doc.Save(memory, SaveOptions.DisableFormatting);
        return new RemapResult(memory.ToArray(), changes);
    }

    /// <summary>
    /// What a remap should change. Mirrors the shape of the shared-data-source bulk remap so the two
    /// read the same way in the drawer.
    /// </summary>
    /// <param name="DataSourceNames">Only these data sources; empty or null means all of them.</param>
    public sealed record RemapRequest(
        IReadOnlyCollection<string>? DataSourceNames = null,
        string? FindServer = null,
        string? ReplaceServer = null,
        string? FindDatabase = null,
        string? ReplaceDatabase = null,
        string? RawFind = null,
        string? RawReplace = null);

    public sealed record RemapChange(string DataSourceName, string Before, string After);

    public sealed record RemapResult(byte[]? Rewritten, IReadOnlyList<RemapChange> Changes);

    /// <summary>
    /// The credential-vault key for one report's embedded data source. Deliberately not the catalog
    /// item id on its own: a report can carry several embedded connections, each with its own account.
    /// </summary>
    public static string CredentialKey(Guid reportId, string dataSourceName) =>
        $"{reportId:D}|{dataSourceName}";

    private static readonly string[] ServerKeys =
        { "Data Source", "Server", "Address", "Addr", "Network Address", "Host", "Hostname" };

    private static readonly string[] DatabaseKeys = { "Initial Catalog", "Database" };

    static XElement? Child(XElement parent, string localName) =>
        parent.Elements().FirstOrDefault(e => e.Name.LocalName == localName);

    static string Rewrite(string connect, RemapRequest request)
    {
        var result = connect;

        if (!string.IsNullOrWhiteSpace(request.FindServer) && request.ReplaceServer != null)
        {
            result = ReplaceValue(result, request.FindServer!, request.ReplaceServer, ServerKeys);
        }
        if (!string.IsNullOrWhiteSpace(request.FindDatabase) && request.ReplaceDatabase != null)
        {
            result = ReplaceValue(result, request.FindDatabase!, request.ReplaceDatabase, DatabaseKeys);
        }
        if (!string.IsNullOrWhiteSpace(request.RawFind) && request.RawReplace != null)
        {
            result = result.Replace(request.RawFind!, request.RawReplace, StringComparison.OrdinalIgnoreCase);
        }

        return result;
    }

    /// <summary>
    /// Replaces the value of one of <paramref name="keys"/> when it currently reads
    /// <paramref name="find"/>. Deliberately key-aware rather than a blind string replace: a database
    /// called "sales" would otherwise also rewrite a server called "sales-sql01", and the operator who
    /// genuinely wants a blind replace already has RawFind.
    /// </summary>
    static string ReplaceValue(string connect, string find, string replace, string[] keys)
    {
        var parts = connect.Split(';');
        var changed = false;

        for (var i = 0; i < parts.Length; i++)
        {
            var separator = parts[i].IndexOf('=');
            if (separator <= 0) continue;

            var key = parts[i][..separator].Trim();
            var value = parts[i][(separator + 1)..].Trim();
            if (!keys.Contains(key, StringComparer.OrdinalIgnoreCase)) continue;
            if (!string.Equals(value, find, StringComparison.OrdinalIgnoreCase)) continue;

            parts[i] = parts[i][..separator] + "=" + replace;
            changed = true;
        }

        return changed ? string.Join(";", parts) : connect;
    }

    static string? ValueOf(string connect, string[] keys)
    {
        foreach (var part in connect.Split(';'))
        {
            var separator = part.IndexOf('=');
            if (separator <= 0) continue;

            if (keys.Contains(part[..separator].Trim(), StringComparer.OrdinalIgnoreCase))
            {
                var value = part[(separator + 1)..].Trim();
                if (value.Length > 0) return value;
            }
        }
        return null;
    }

    static bool LooksIntegrated(string connect)
    {
        foreach (var part in connect.Split(';'))
        {
            var separator = part.IndexOf('=');
            if (separator <= 0) continue;

            var key = part[..separator].Trim();
            var value = part[(separator + 1)..].Trim();
            if ((key.Equals("Integrated Security", StringComparison.OrdinalIgnoreCase) ||
                 key.Equals("Trusted_Connection", StringComparison.OrdinalIgnoreCase)) &&
                (value.Equals("SSPI", StringComparison.OrdinalIgnoreCase) ||
                 value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                 value.Equals("yes", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }
        return false;
    }
}
