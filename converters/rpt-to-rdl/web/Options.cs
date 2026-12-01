namespace BoldReports.Convertor.CrystalReportToSSRS.Web;

/// <summary>Where the console converter is (section <c>Converter</c>).</summary>
public sealed class ConverterOptions
{
    /// <summary>The configuration section name.</summary>
    public const string Section = "Converter";

    /// <summary>The console executable; a relative path is resolved against the content root.</summary>
    public string ExecutablePath { get; set; } = string.Empty;
}

/// <summary>Where job folders are kept (section <c>Jobs</c>).</summary>
public sealed class JobsOptions
{
    /// <summary>The configuration section name.</summary>
    public const string Section = "Jobs";

    /// <summary>The jobs root; empty means <c>%LOCALAPPDATA%\RptToRdlWeb\jobs</c>.</summary>
    public string Root { get; set; } = string.Empty;
}

/// <summary>Upload size caps (section <c>Upload</c>).</summary>
public sealed class UploadOptions
{
    /// <summary>The configuration section name.</summary>
    public const string Section = "Upload";

    /// <summary>The largest request body in bytes (default 200 MB).</summary>
    public long MaxRequestBytes { get; set; } = 209715200;

    /// <summary>The largest single file in bytes (default 50 MB).</summary>
    public long MaxFileBytes { get; set; } = 52428800;
}
