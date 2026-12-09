using System.Net;
using System.Net.Mail;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Engine.Support;
using BoldMigrate.Infrastructure.Credentials;
using Microsoft.AspNetCore.Mvc;

namespace BoldMigrate.Api.Controllers;

/// <summary>
/// "Report a problem": builds a redacted bundle and mails it to Bold Reports support over SMTP.
///
/// The SMTP account goes straight to <see cref="ICredentialStore"/>; the password is never written to
/// SQLite, settings.json or a log line, and no response from this controller contains it. The
/// recipient is fixed (support@boldreports.com) and is never taken from a request body.
/// </summary>
[ApiController]
[Route("api/support")]
public class SupportController : ControllerBase
{
    private readonly ICredentialStore _credStore;
    private readonly SupportMailService _mail;
    private readonly SupportMailClientService _mailClient;
    private readonly SupportBundleBuilder _bundles;
    private readonly MigrationSettings _settings;
    private readonly ILogger<SupportController> _logger;

    public SupportController(
        ICredentialStore credStore,
        SupportMailService mail,
        SupportMailClientService mailClient,
        SupportBundleBuilder bundles,
        MigrationSettings settings,
        ILogger<SupportController> logger)
    {
        _credStore = credStore;
        _mail = mail;
        _mailClient = mailClient;
        _bundles = bundles;
        _settings = settings;
        _logger = logger;
    }

    [HttpGet("config")]
    public IActionResult GetConfig() => Ok(BuildStatus());

    [HttpPost("config")]
    public IActionResult SetConfig([FromBody] SupportConfigRequest req)
    {
        if (req == null) return BadRequest(new { success = false, message = "A settings payload is required." });

        if (req.Clear)
        {
            _credStore.ClearSupportMailCredentials();
            _logger.LogInformation("Cleared the stored support-mail account.");
            return Ok(BuildStatus());
        }

        var existing = _credStore.GetSupportMailCredentials();

        var host = (req.Host ?? existing?.Host ?? string.Empty).Trim();
        if (host.Length == 0 || host.Length > 255 || host.Any(char.IsWhiteSpace))
        {
            return BadRequest(new { success = false, message = "Enter the SMTP server name, for example smtp.contoso.com." });
        }

        var port = req.Port ?? existing?.Port ?? 587;
        if (port is < 1 or > 65535)
        {
            return BadRequest(new { success = false, message = "The SMTP port must be between 1 and 65535." });
        }

        var security = (req.Security ?? existing?.Security ?? "starttls").Trim().ToLowerInvariant();
        if (security != "starttls" && security != "none")
        {
            return BadRequest(new { success = false, message = "Security must be 'starttls' or 'none'." });
        }

        var userName = req.UserName != null ? req.UserName.Trim() : existing?.UserName;
        var fromAddress = req.FromAddress != null ? req.FromAddress.Trim() : existing?.FromAddress;
        var recipientOverride = req.RecipientOverride != null ? req.RecipientOverride.Trim() : existing?.RecipientOverride;

        if (!string.IsNullOrEmpty(fromAddress) && !MailAddress.TryCreate(fromAddress, out _))
        {
            return BadRequest(new { success = false, message = "The From address is not a valid e-mail address." });
        }

        if (!string.IsNullOrEmpty(recipientOverride) && !MailAddress.TryCreate(recipientOverride, out _))
        {
            return BadRequest(new { success = false, message = "The test recipient is not a valid e-mail address." });
        }

        // A blank password means "keep the stored one", so the UI never has to be shown it again.
        // Clearing the user name (anonymous relay) also drops the password.
        var password = string.IsNullOrEmpty(userName)
            ? null
            : (string.IsNullOrEmpty(req.Password) ? existing?.Password : req.Password);

        _credStore.SetSupportMailCredentials(new SupportMailCredentialSet
        {
            Host = host,
            Port = port,
            Security = security,
            UserName = string.IsNullOrEmpty(userName) ? null : userName,
            Password = password,
            FromAddress = string.IsNullOrEmpty(fromAddress) ? null : fromAddress,
            RecipientOverride = string.IsNullOrEmpty(recipientOverride) ? null : recipientOverride
        });

        _logger.LogInformation("Stored the support-mail SMTP account for {Host}:{Port} in the credential vault.", host, port);
        return Ok(BuildStatus());
    }

    /// <summary>Mails a one-line message to the From address itself. Support is not contacted.</summary>
    [HttpPost("test")]
    public async Task<IActionResult> SendTest(CancellationToken ct)
    {
        var result = await _mail.SendTestAsync(ct);
        return Ok(new { success = result.Success, message = result.Message, recipient = result.Recipient });
    }

    [HttpPost("send")]
    public async Task<IActionResult> Send([FromBody] SupportRequest req, CancellationToken ct)
    {
        if (req == null) return BadRequest(new { success = false, message = "A support request is required." });

        var rejected = _mail.Precheck(req);
        if (rejected != null)
        {
            return Ok(new { success = false, message = rejected.Message });
        }

        var bundle = await _bundles.BuildSupportBundleAsync(req, SupportMailService.AppVersion, ct);
        var fileName = $"migrate-support-{DateTime.UtcNow:yyyyMMdd-HHmmss}.zip";
        var result = await _mail.SendSupportRequestAsync(req, bundle, fileName, ct);

        return Ok(new
        {
            success = result.Success,
            message = result.Message,
            recipient = result.Recipient,
            attachment = fileName,
            attachmentBytes = bundle.Bytes.Length,
            logDropped = bundle.LogDropped
        });
    }

    /// <summary>
    /// Opens a draft in the customer's own mail program (Outlook, with the zip attached) addressed to
    /// support. Nothing is sent until they press Send there, and no SMTP account is needed.
    /// This starts a program on the machine running the app, so it is only allowed from that machine.
    /// </summary>
    [HttpPost("open-mail")]
    public async Task<IActionResult> OpenMail([FromBody] SupportRequest req, CancellationToken ct)
    {
        if (req == null) return BadRequest(new { success = false, message = "A support request is required." });

        var remote = HttpContext.Connection.RemoteIpAddress;
        if (remote != null && !IPAddress.IsLoopback(remote))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                success = false,
                message = "Opening a mail program is only possible from the computer the app runs on."
            });
        }

        var rejected = SupportMailClientService.Precheck(req);
        if (rejected != null) return Ok(new { success = false, message = rejected.Message });

        var bundle = await _bundles.BuildSupportBundleAsync(req, SupportMailService.AppVersion, ct);

        // Saved to the data folder so the customer can still attach it by hand if the mail program cannot.
        var zipPath = string.Empty;
        if (!bundle.TooLarge)
        {
            var dir = Path.Combine(SettingsController.ResolveDataDirectory(_settings), "support-requests");
            Directory.CreateDirectory(dir);
            PruneOldBundles(dir);
            zipPath = Path.Combine(dir, $"migrate-support-{DateTime.UtcNow:yyyyMMdd-HHmmss}.zip");
            await System.IO.File.WriteAllBytesAsync(zipPath, bundle.Bytes, ct);
        }

        var result = await Task.Run(() => _mailClient.Open(req, bundle, zipPath), ct);

        return Ok(new
        {
            success = result.Success,
            message = result.Message,
            method = result.Method,
            filePath = string.IsNullOrEmpty(zipPath) ? null : zipPath,
            attachmentBytes = bundle.Bytes.Length,
            logDropped = bundle.LogDropped
        });
    }

    private static void PruneOldBundles(string dir)
    {
        try
        {
            foreach (var file in new DirectoryInfo(dir).GetFiles("migrate-support-*.zip"))
            {
                if (file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-7)) file.Delete();
            }
        }
        catch (IOException)
        {
            // Housekeeping only.
        }
    }

    private object BuildStatus()
    {
        var stored = _credStore.GetSupportMailCredentials();
        _mail.IsConfigured(out var problem);

        return new
        {
            success = true,
            configured = problem == null,
            problem,
            host = stored?.Host,
            port = stored?.Port ?? 587,
            security = stored?.Security ?? "starttls",
            userName = stored?.UserName,
            fromAddress = stored?.FromAddress,
            hasPassword = !string.IsNullOrEmpty(stored?.Password),
            recipientOverride = stored?.RecipientOverride,
            effectiveRecipient = _mail.ResolveRecipient(),
            defaultRecipient = SupportMailDefaults.SupportAddress,
            maxAttachmentMb = SupportMailDefaults.MaxAttachmentBytes / (1024 * 1024)
        };
    }
}

public class SupportConfigRequest
{
    public string? Host { get; set; }
    public int? Port { get; set; }
    public string? Security { get; set; }
    public string? UserName { get; set; }

    /// <summary>Blank keeps the stored password.</summary>
    public string? Password { get; set; }

    public string? FromAddress { get; set; }

    /// <summary>Testing only. Blank sends to the real support address.</summary>
    public string? RecipientOverride { get; set; }

    public bool Clear { get; set; }
}
