// Hosts the Bold Reports Report Designer and Report Viewer (JavaScript controls from the Bold CDN) over a folder of
// .rdl files, so converted reports can be opened in the designer and previewed in the viewer. RptToRdl Studio starts it
// on a free local port and drives it with a headless browser (no desktop designer, no visible browser).
//
// usage: BoldDesignerHost <reportsDir> [--urls http://127.0.0.1:5199]
//   /designer.html?report=<name>.rdl   Report Designer with the report opened
//   /viewer.html?report=<name>.rdl     Report Viewer preview
// A subreport is found by the FULL PATH in its ReportName (it can be in another folder), else by name in <reportsDir>.
// The license key is read from the BOLD_LICENSE_KEY environment variable (offline validation) and never printed; the
// database logons the viewer reads live data with, from RPTTORDL_DB_LOGONS (the studio's key file).
using BoldReports.Web;
using BoldReports.Web.ReportDesigner;
using BoldReports.Web.ReportViewer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;

// --check-license: Bold Reports' own validation of the key in BOLD_LICENSE_KEY (BOLD_LICENSE_OFFLINE=0 for an online-validated
// key), with the licensing library of the Bold Reports version this host runs. Prints "licensed" (exit 0) or what Bold says is
// wrong (exit 4); the key is never printed.
if (args.Contains("--check-license"))
{
    var licenseKey = Environment.GetEnvironmentVariable("BOLD_LICENSE_KEY")?.Trim();
    if (string.IsNullOrEmpty(licenseKey)) { Console.WriteLine("no license key"); return 4; }
    try
    {
        Bold.Licensing.BoldLicenseProvider.RegisterLicense(licenseKey, isOfflineValidation: Environment.GetEnvironmentVariable("BOLD_LICENSE_OFFLINE") != "0");
        var valid = Bold.Licensing.BoldLicenseProvider.ValidateLicense(Bold.Licensing.BoldPlatform.BoldReports, out var message);
        Console.WriteLine(valid ? "licensed" : string.IsNullOrWhiteSpace(message) ? "the license key is not valid for Bold Reports" : message.Trim());
        return valid ? 0 : 4;
    }
    catch (Exception ex)
    {
        Console.WriteLine("the license key could not be checked: " + ex.GetType().Name);
        return 4;
    }
}

var reportsDir = Path.GetFullPath(args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal) && !a.Contains("://", StringComparison.Ordinal)) ?? "reports");
if (!Directory.Exists(reportsDir)) { Console.Error.WriteLine($"Reports folder not found: {reportsDir}"); return 2; }
if (Environment.GetEnvironmentVariable("BOLD_LICENSE_KEY") is { Length: > 0 } key)
    Bold.Licensing.BoldLicenseProvider.RegisterLicense(key, isOfflineValidation: Environment.GetEnvironmentVariable("BOLD_LICENSE_OFFLINE") != "0");
ReportConfig.DefaultSettings = new ReportSettings().RegisterExtensions(new List<string>
{
    "BoldReports.Data.WebData", "BoldReports.Data.Csv", "BoldReports.Data.Excel", "BoldReports.Data.PostgreSQL", "BoldReports.Data.MySQL",
    "BoldReports.Data.Oracle", "BoldReports.CRI.Barcode", "BoldReports.CRI.Shape"
});

// The designer and viewer pages are served from the wwwroot copied next to the binary, whatever the working directory.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args, ContentRootPath = AppContext.BaseDirectory, WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot")
});
builder.Services.AddControllers();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton(new ReportFolder(reportsDir));
var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapControllers();
app.MapGet("/api/reports", (ReportFolder f) => f.List());
Console.WriteLine($"Serving reports from {reportsDir}");
app.Run();
return 0;

public sealed class ReportFolder(string root)
{
    public string Root { get; } = root;

    public IEnumerable<string> List() => Directory.GetFiles(Root, "*.rdl").Select(Path.GetFileName).OrderBy(x => x)!;

    /// <summary>
    /// The file for a report path or subreport reference: the full path of an existing .rdl file (a child report may be
    /// kept in another folder than its parent), else the name in the reports folder.
    /// </summary>
    public string? Resolve(string? reportPath)
    {
        if (string.IsNullOrWhiteSpace(reportPath)) return null;
        var text = reportPath.Trim();
        if (Path.IsPathRooted(text))
        {
            var full = text.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase) ? text : text + ".rdl";
            if (File.Exists(full)) return Path.GetFullPath(full);
        }
        var name = Path.GetFileName(text.Replace('\\', '/').TrimEnd('/'));
        if (!name.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase)) name += ".rdl";
        var path = Path.GetFullPath(Path.Combine(Root, name));
        return path.StartsWith(Root, StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? path : null;
    }

    public MemoryStream? Open(string? reportPath) => Resolve(reportPath) is { } p ? new MemoryStream(File.ReadAllBytes(p)) : null;

    /// <summary>
    /// The database logons (RPTTORDL_DB_LOGONS: [{"server", "database", "user", "password"}]) for a report's data sources:
    /// a logon applies to a data source whose connection string names its server (and its database, when given); "*"
    /// applies to every one. Null when there are none.
    /// </summary>
    public List<DataSourceCredentials>? Logons(string? reportPath)
    {
        var json = Environment.GetEnvironmentVariable("RPTTORDL_DB_LOGONS");
        if (string.IsNullOrWhiteSpace(json) || Resolve(reportPath) is not { } path) return null;
        List<Dictionary<string, System.Text.Json.JsonElement>>? logons;
        try { logons = System.Text.Json.JsonSerializer.Deserialize<List<Dictionary<string, System.Text.Json.JsonElement>>>(json); }
        catch (System.Text.Json.JsonException) { return null; }
        string Get(Dictionary<string, System.Text.Json.JsonElement> l, string key) =>
            l.FirstOrDefault(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value is { ValueKind: not System.Text.Json.JsonValueKind.Undefined } v ? v.ToString() : "";
        var xmlSettings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null };
        using var xmlStream = File.OpenRead(path);
        using var xmlReader = System.Xml.XmlReader.Create(xmlStream, xmlSettings);
        var doc = System.Xml.Linq.XDocument.Load(xmlReader);
        var credentials = new List<DataSourceCredentials>();
        foreach (var source in doc.Descendants().Where(e => e.Name.LocalName == "DataSource"))
        {
            var connect = source.Descendants().FirstOrDefault(e => e.Name.LocalName == "ConnectString")?.Value ?? "";
            var logon = logons?.FirstOrDefault(l =>
                (Get(l, "server") is "" or "*" || connect.Contains(Get(l, "server"), StringComparison.OrdinalIgnoreCase)) &&
                (Get(l, "database") == "" || connect.Contains(Get(l, "database"), StringComparison.OrdinalIgnoreCase)));
            if (logon != null) credentials.Add(new DataSourceCredentials((string?)source.Attribute("Name") ?? "", Get(logon, "user"), Get(logon, "password")));
        }
        return credentials.Count > 0 ? credentials : null;
    }
}

/// <summary>Report Viewer service: reports and sub-reports are loaded from the reports folder.</summary>
[Route("api/[controller]/[action]")]
public class ReportViewerController(IMemoryCache cache, ReportFolder folder) : Controller, IReportController
{
    [HttpPost]
    public object PostReportAction([FromBody] Dictionary<string, object> jsonResult) => ReportHelper.ProcessReport(jsonResult, this, cache);

    [NonAction]
    public void OnInitReportOptions(ReportViewerOptions reportOption)
    {
        ArgumentNullException.ThrowIfNull(reportOption);
        if (reportOption.SubReportModel != null)
        {
            if (folder.Open(reportOption.SubReportModel.ReportPath) is { } sub) reportOption.SubReportModel.Stream = sub;
            if (folder.Logons(reportOption.SubReportModel.ReportPath) is { } subLogons) reportOption.SubReportModel.DataSourceCredentials = subLogons;
            return;
        }
        if (folder.Open(reportOption.ReportModel.ReportPath) is { } stream) reportOption.ReportModel.Stream = stream;
        if (folder.Logons(reportOption.ReportModel.ReportPath) is { } logons) reportOption.ReportModel.DataSourceCredentials = logons;
    }

    [NonAction]
    public void OnReportLoaded(ReportViewerOptions reportOption) { }

    [ActionName("GetResource")]
    [AcceptVerbs("GET")]
    public object GetResource(ReportResource resource) => ReportHelper.GetResource(resource, this, cache);

    [HttpPost]
    public object PostFormReportAction() => ReportHelper.ProcessReport(null, this, cache);
}

/// <summary>Report server the designer opens and saves reports through (the reports folder).</summary>
public sealed class FolderReportServer(ReportFolder folder) : BoldReports.ServerProcessor.ReportingServer
{
    public override Stream GetReport() => folder.Open(ReportPath) ?? throw new FileNotFoundException($"Report '{ReportPath}' was not found in {folder.Root}.");

    public override bool EditReport(byte[] reportdata)
    {
        if (folder.Resolve(ReportPath) is not { } path) return false;
        File.WriteAllBytes(path, reportdata);
        return true;
    }

    public override List<BoldReports.ServerProcessor.CatalogItem> GetItems(string folderName, BoldReports.ServerProcessor.ItemTypeEnum type, string permissionType) =>
        type != BoldReports.ServerProcessor.ItemTypeEnum.Report ? new() : folder.List().Select(f => new BoldReports.ServerProcessor.CatalogItem
        {
            Name = Path.GetFileNameWithoutExtension(f), Type = BoldReports.ServerProcessor.ItemTypeEnum.Report, Id = Path.GetFileNameWithoutExtension(f)
        }).ToList();
}

/// <summary>Report Designer service: opens reports from the reports folder; saving writes them back.</summary>
[Route("api/[controller]/[action]")]
public class ReportDesignerController(IMemoryCache cache, ReportFolder folder) : Controller, IReportDesignerController, IReportHelperSettings
{
    public void InitializeSettings(ReportHelperSettings helperSettings)
    {
        ArgumentNullException.ThrowIfNull(helperSettings);
        helperSettings.ReportingServer = new FolderReportServer(folder) { ReportServerUrl = "folder" };
    }

    static readonly bool Trace = Environment.GetEnvironmentVariable("BOLD_HOST_TRACE") == "1";

    [HttpPost]
    public object PostDesignerAction([FromBody] Dictionary<string, object> jsonResult)
    {
        var result = ReportDesignerHelper.ProcessDesigner(jsonResult, this, null, cache);
        if (Trace)
            Console.WriteLine($"[designer] {string.Join(", ", jsonResult.Select(kv => $"{kv.Key}={Clip(kv.Value?.ToString())}"))}\n  -> {Clip(result?.ToString(), 600)}");
        return result!;
    }

    static string Clip(string? s, int n = 120) => s == null ? "null" : s.Length > n ? s[..n] + "…" : s;

    [HttpPost]
    public object PostFormDesignerAction() => ReportDesignerHelper.ProcessDesigner(null, this, null, cache);

    [HttpPost]
    public void UploadReportAction() => ReportDesignerHelper.ProcessDesigner(null, this, Request.Form.Files[0], cache);

    [ActionName("GetImage")]
    [AcceptVerbs("GET")]
    public object GetImage(string key, string image) => ReportDesignerHelper.GetImage(key, image, this);

    [HttpPost]
    public object PostReportAction([FromBody] Dictionary<string, object> jsonResult) => ReportHelper.ProcessReport(jsonResult, this, cache);

    [HttpPost]
    public object PostFormReportAction() => ReportHelper.ProcessReport(null, this, cache);

    [ActionName("GetResource")]
    [AcceptVerbs("GET")]
    public object GetResource(ReportResource resource) => ReportHelper.GetResource(resource, this, cache);

    [NonAction]
    public void OnInitReportOptions(ReportViewerOptions reportOption)
    {
        // Designer preview: the report comes from the designer; sub-reports from the reports folder.
        ArgumentNullException.ThrowIfNull(reportOption);
        if (reportOption.SubReportModel != null)
        {
            if (folder.Open(reportOption.SubReportModel.ReportPath) is { } sub) reportOption.SubReportModel.Stream = sub;
            return;
        }
        reportOption.ReportModel.ReportingServer = new FolderReportServer(folder) { ReportServerUrl = "folder" };
        reportOption.ReportModel.ReportServerUrl = "folder";
    }

    [NonAction]
    public void OnReportLoaded(ReportViewerOptions reportOption) { }

    [NonAction]
    public ResourceInfo GetData(string key, string itemId)
    {
        var info = new ResourceInfo();
        if (folder.Resolve(itemId) is { } path) info.Data = System.IO.File.ReadAllBytes(path);
        else info.ErrorMessage = $"Report '{itemId}' was not found in {folder.Root}.";
        return info;
    }

    [NonAction]
    public bool SetData(string key, string itemId, ItemInfo itemData, out string errMsg)
    {
        ArgumentNullException.ThrowIfNull(itemData);
        errMsg = "";
        try
        {
            var name = Path.GetFileName(itemId);
            var path = Path.GetFullPath(Path.Combine(folder.Root, name));
            if (!path.StartsWith(folder.Root, StringComparison.OrdinalIgnoreCase)) { errMsg = "Invalid report name."; return false; }
            if (itemData.Data != null) System.IO.File.WriteAllBytes(path, itemData.Data);
            else if (itemData.PostedFile != null)
            {
                using var fs = System.IO.File.Create(path);
                itemData.PostedFile.CopyTo(fs);
            }
            return true;
        }
        catch (Exception ex)
        {
            errMsg = ex.Message;
            return false;
        }
    }
}
