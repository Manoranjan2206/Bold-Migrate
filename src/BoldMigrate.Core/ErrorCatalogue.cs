namespace BoldMigrate.Core;

/// <summary>
/// Record describing a standardized error code in the Bold Reports Migrate specification.
/// </summary>
public record ErrorDefinition(string Code, string Category, string RaisedWhen, string MessageTemplate);

/// <summary>
/// Shipped error catalogue containing codes and user-facing messages per the Bold Reports Migrate specification.
/// Each follows the three-part rule: what happened, the likely cause, what to do next.
/// </summary>
public static class ErrorCatalogue
{
    // Source Server Errors (SRC)
    public const string Src001 = "SRC-001";
    public const string Src002 = "SRC-002";
    public const string Src003 = "SRC-003";
    public const string Src004 = "SRC-004";
    public const string Src005 = "SRC-005";
    public const string Src006 = "SRC-006";
    public const string Src007 = "SRC-007";
    public const string Src008 = "SRC-008";
    public const string Src009 = "SRC-009";
    public const string Src010 = "SRC-010";

    // Crystal Reports Conversion Errors (CRY) & Licensing (LIC)
    public const string Cry001 = "CRY-001";
    public const string Cry002 = "CRY-002";
    public const string Cry003 = "CRY-003";
    public const string Cry004 = "CRY-004";
    public const string Lic001 = "LIC-001";

    // Office Document Conversion Errors (OFC)
    public const string Ofc001 = "OFC-001";
    public const string Ofc002 = "OFC-002";
    public const string Ofc003 = "OFC-003";
    public const string Ofc004 = "OFC-004";

    // AI Visual Review Errors (AI)
    public const string Ai001 = "AI-001";
    public const string Ai002 = "AI-002";
    public const string Ai003 = "AI-003";
    public const string Ai004 = "AI-004";

    // Destination Server Errors (DST)
    public const string Dst001 = "DST-001";
    public const string Dst002 = "DST-002";
    public const string Dst003 = "DST-003";
    public const string Dst004 = "DST-004";

    // Credential Errors (CRED)
    public const string Cred001 = "CRED-001";
    public const string Cred002 = "CRED-002";
    public const string Cred003 = "CRED-003";

    // Transform Errors (XFRM)
    public const string Xfrm001 = "XFRM-001";
    public const string Xfrm002 = "XFRM-002";
    public const string Xfrm003 = "XFRM-003";
    public const string Xfrm004 = "XFRM-004";

    // Validation Errors (VALD)
    public const string Vald001 = "VALD-001";
    public const string Vald002 = "VALD-002";
    public const string Vald003 = "VALD-003";
    public const string Vald004 = "VALD-004";
    public const string Vald005 = "VALD-005";

    // System Errors (SYS)
    public const string Sys001 = "SYS-001";
    public const string Sys002 = "SYS-002";
    public const string Sys003 = "SYS-003";
    public const string Sys004 = "SYS-004";

    private static readonly Dictionary<string, ErrorDefinition> Definitions = new(StringComparer.OrdinalIgnoreCase)
    {
        // Source
        [Src001] = new(
            Src001,
            "Source Server",
            "No endpoint responded during detection",
            "We could not reach a report server at that address. The URL may be wrong, or the server may not be running. Check the address and test the connection again."),
        [Src002] = new(
            Src002,
            "Source Server",
            "HTTP 401 and the probe shows the service reached the server",
            "We could not sign in to the SSRS server. The user name or password is wrong, or the account does not have Browse permission on the root folder. Check the credentials and test again."),
        [Src003] = new(
            Src003,
            "Source Server",
            "HTTP 403",
            "We signed in, but the account is not allowed to read the report catalogue. Grant the account the Browser role on the root folder, then test again."),
        [Src004] = new(
            Src004,
            "Source Server",
            "401 with a Kerberos failure and the module on a different host from SSRS",
            "We signed in, but SSRS rejected the credentials when it passed them on. This is usually Kerberos delegation, not a wrong password. Either configure delegation for the Bold Reports service account, or use Basic authentication over HTTPS."),
        [Src005] = new(
            Src005,
            "Source Server",
            "Only /api/v1.0 responded",
            "This server looks like SSRS 2016, which does not have the supported REST API. We will use the older SOAP interface instead, which works but is slower."),
        [Src006] = new(
            Src006,
            "Source Server",
            "SSRS 2008 or 2008 R2 detected",
            "This server is SSRS 2008, which Bold Reports Migrate does not support. Reports can still be exported by hand and uploaded individually."),
        [Src007] = new(
            Src007,
            "Source Server",
            "Basic authentication selected over plain HTTP",
            "Basic authentication sends the password in a form that can be read in transit, so we will not use it over an unencrypted connection. Use HTTPS, or choose Windows authentication."),
        [Src008] = new(
            Src008,
            "Source Server",
            "A custom security extension is detected",
            "This server uses a custom security extension, which we cannot authenticate against. Contact support with your server configuration so we can advise."),
        [Src009] = new(
            Src009,
            "Source Server",
            "Repeated 429 or 503 from the source",
            "The SSRS server is refusing requests because it is busy. We have slowed down and will keep going. If this continues, run the migration outside business hours."),
        [Src010] = new(
            Src010,
            "Source Server",
            "Crystal .rpt file is not a valid OLE compound document",
            "The file '{fileName}' is not a valid Crystal Reports OLE compound document and was skipped before conversion. It may be corrupt, an XML template, or renamed from another format. Re-save the report in SAP Crystal Reports or remove it from the source folder."),

        // Crystal Reports Conversion & Licensing
        [Cry001] = new(
            Cry001,
            "Crystal Conversion",
            "Crystal conversion attempted on a non-Windows host",
            "Crystal Reports (.rpt) conversion cannot run on this non-Windows host. SAP Crystal Reports relies on a Windows-only native print engine. Run Bold Reports Migrate on a Windows machine with the SAP Crystal Reports runtime installed to convert .rpt files."),
        [Cry002] = new(
            Cry002,
            "Crystal Conversion",
            "SAP Crystal Reports runtime is not installed in the GAC",
            "The SAP Crystal Reports runtime assemblies were not found on this machine. Bold Reports Migrate requires CrystalDecisions.CrystalReports.Engine in the .NET Framework GAC to read .rpt files. Install the SAP Crystal Reports runtime MSI (CRRuntime_32bit or CRRuntime_64bit) and re-run preflight."),
        [Cry003] = new(
            Cry003,
            "Crystal Conversion",
            "No Crystal conversion worker matches the installed runtime bitness",
            "No compatible Crystal conversion worker binary was found for the installed Crystal Reports runtime. The worker process bitness (x86 or x64) must match the installed CRRuntime MSI. Deploy the matching worker binaries or install the matching Crystal runtime, then run preflight again."),
        [Cry004] = new(
            Cry004,
            "Crystal Conversion",
            "crpe32.dll failed to load on an STA thread",
            "The Crystal Reports native print engine (crpe32.dll) failed to initialize. A Crystal runtime file or Visual C++ redistributable may be missing or damaged. Repair the SAP Crystal Reports runtime installation and re-run preflight."),
        [Lic001] = new(
            Lic001,
            "Licensing",
            "Bold Reports license key is missing, expired, or invalid",
            "A valid Bold Reports license key was not found for Crystal RDL verification. Bold Reports requires an active license to validate converted RDL output and capture previews. Add your Bold Reports license key in the Crystal credentials setup and run preflight again."),

        // Office Document Conversion
        [Ofc001] = new(
            Ofc001,
            "Office Conversion",
            "An uploaded Word or PowerPoint document could not be read",
            "The file '{fileName}' could not be opened as an Office document. It may be corrupt, password protected, or renamed from another format. Re-save it in Word or PowerPoint and upload it again."),
        [Ofc002] = new(
            Ofc002,
            "Office Conversion",
            "The converter finished without producing an RDL definition",
            "We read '{fileName}' but the converter produced no report definition. The document may contain only unsupported content, such as a single embedded object. Simplify the document or convert its content by hand."),
        [Ofc003] = new(
            Ofc003,
            "Office Conversion",
            "The Office converter failed unexpectedly",
            "The Office converter stopped while converting '{fileName}'. Check the run log for the underlying error, then retry the conversion."),
        [Ofc004] = new(
            Ofc004,
            "Office Conversion",
            "No Office converter assembly was found",
            "The Word and PowerPoint converter assemblies (BoldMigrate.Workers.Word.dll / BoldMigrate.Workers.Ppt.dll) were not found next to Bold Migrate. Build or deploy them under office-workers\\, or set BOLDMIGRATE_OFFICE_WORKER_DIR to the folder holding them, then retry."),

        // Destination
        [Dst001] = new(
            Dst001,
            "Destination Server",
            "Token request fails with 401",
            "We could not sign in to Bold Reports with those administrator credentials. Check the email address and password and test again."),
        [Dst002] = new(
            Dst002,
            "Destination Server",
            "Token request succeeds, item creation returns 403",
            "That account can sign in but cannot create items. It needs administrator rights on the destination server."),
        [Dst003] = new(
            Dst003,
            "Destination Server",
            "Item creation returns 400 with a validation message",
            "Bold Reports rejected this report. The message from the server was: {serverMessage}. The report has been added to your review list."),
        [Dst004] = new(
            Dst004,
            "Destination Server",
            "Disk or quota failure on the destination",
            "The destination server ran out of space while saving. Free space and retry the failed items."),

        // Credentials
        [Cred001] = new(
            Cred001,
            "Credentials",
            "A data source test fails to connect",
            "We could not connect to {dataSourceName} with those details. Check the user name and password for that database."),
        [Cred002] = new(
            Cred002,
            "Credentials",
            "A connection string cannot be parsed",
            "We could not read the connection string SSRS returned for {dataSourceName}. You can enter the server and database by hand instead."),
        [Cred003] = new(
            Cred003,
            "Credentials",
            "Vault reference cannot be resolved",
            "We could not read the secret at that reference. Check that the Bold Reports service account is allowed to read it."),

        // Transform
        [Xfrm001] = new(
            Xfrm001,
            "Transform",
            "The definition is not valid XML",
            "This report definition could not be read. It may be corrupt, or it may not be a report definition at all."),
        [Xfrm002] = new(
            Xfrm002,
            "Transform",
            "Auto-fix exhausted its attempts",
            "We tried three times to make this report work and could not. The last problem was: {lastError}. It is on your review list with everything we tried."),
        [Xfrm003] = new(
            Xfrm003,
            "Transform",
            "A blocked rule fired",
            "{ruleMessage} — with a link to the knowledge base article for that rule"),
        [Xfrm004] = new(
            Xfrm004,
            "Transform",
            "The rules file cannot be loaded at all",
            "We could not load the compatibility rules, so we cannot tell you what will move. Check that the server can reach the internet, or supply the rules file locally."),

        // Validation
        [Vald001] = new(
            Vald001,
            "Validation",
            "Rendering fails on the source server",
            "SSRS could not render this report, so there is nothing to compare against. The report may already be broken on SSRS."),
        [Vald002] = new(
            Vald002,
            "Validation",
            "Rendering fails on the destination",
            "Bold Reports could not render this report. The server reported: {serverMessage}."),
        [Vald003] = new(
            Vald003,
            "Validation",
            "Page counts differ",
            "The two renders have different page counts, so we have not scored the images. Open them side by side to see where they diverge."),
        [Vald004] = new(
            Vald004,
            "Validation",
            "Calibration below 99 percent",
            "Some fonts your reports use are not installed on this server, so reports will look different without being wrong. The missing fonts are: {fontList}. Installing them will remove most of the differences."),
        [Vald005] = new(
            Vald005,
            "Validation",
            "A parameter had no default and no valid values",
            "We had to choose a value for {parameterName} to render this report, so the comparison is weaker than usual. You can supply your own values and run it again."),

        // System
        [Sys001] = new(
            Sys001,
            "System",
            "Staging path is not writable",
            "We cannot write to the staging folder at {path}. Check the folder exists and that the Bold Reports service account can write to it."),
        [Sys002] = new(
            Sys002,
            "System",
            "Staging space exhausted mid-run",
            "The server ran out of disk space partway through. Free space and resume; nothing already done will be repeated."),
        [Sys003] = new(
            Sys003,
            "System",
            "The orchestrator stopped unexpectedly",
            "The migration stopped unexpectedly and has been resumed from where it left off. {resumedCount} items were already finished."),
        [Sys004] = new(
            Sys004,
            "System",
            "A second run is started while one is active",
            "A migration is already running on this server. Finish or abandon it before starting another."),

        [Ai001] = new(
            Ai001,
            "AI Review",
            "An AI visual review is asked for before a provider key is configured",
            "AI review needs a provider key. Add one in Settings, AI Review. Everything else about validation works without it."),
        [Ai002] = new(
            Ai002,
            "AI Review",
            "The AI provider refused or could not answer the request",
            "The AI provider rejected this review: {reason} Check the model id and the key in Settings, AI Review."),
        [Ai003] = new(
            Ai003,
            "AI Review",
            "The AI provider could not be reached within the timeout",
            "The AI provider could not be reached: {reason} The report's own validation result is unaffected."),
        [Ai004] = new(
            Ai004,
            "AI Review",
            "An AI restructure of a converted report cannot start, or none of its edits could be applied safely",
            "The AI restructure of '{reportName}' was not applied: {reason} The staged RDL is unchanged.")
    };

    /// <summary>
    /// Gets the ErrorDefinition for the specified error code.
    /// </summary>
    public static ErrorDefinition? GetDefinition(string code) =>
        Definitions.TryGetValue(code, out var def) ? def : null;

    /// <summary>
    /// Gets the formatted error message for the given code and optional template argument values.
    /// </summary>
    public static string FormatMessage(string code, IDictionary<string, string>? placeholders = null)
    {
        if (!Definitions.TryGetValue(code, out var def))
        {
            return $"An unknown error occurred ({code}).";
        }

        var message = def.MessageTemplate;
        if (placeholders != null)
        {
            foreach (var kvp in placeholders)
            {
                message = message.Replace($"{{{kvp.Key}}}", kvp.Value);
            }
        }

        return message;
    }
}
