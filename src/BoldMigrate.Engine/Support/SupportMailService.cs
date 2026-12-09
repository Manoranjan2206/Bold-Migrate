using System.Net.Mail;
using System.Reflection;
using BoldMigrate.Engine.Logging;
using BoldMigrate.Infrastructure.Credentials;
using Microsoft.Extensions.Logging;

namespace BoldMigrate.Engine.Support;

/// <summary>
/// Composes a support request and sends it by SMTP. The recipient is never taken from a request:
/// it is the built-in support address, or — for testing only — an override an operator saved in the
/// credential vault. That keeps this from being a general mail relay.
/// </summary>
public sealed class SupportMailService
{
    private readonly ICredentialStore _credentials;
    private readonly ISupportMailSender _sender;
    private readonly ILogger<SupportMailService> _logger;

    public SupportMailService(
        ICredentialStore credentials,
        ISupportMailSender sender,
        ILogger<SupportMailService> logger)
    {
        _credentials = credentials;
        _sender = sender;
        _logger = logger;
    }

    public static string AppVersion =>
        Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "dev";

    /// <summary>The address a request would go to right now.</summary>
    public string ResolveRecipient()
    {
        var overrideTo = _credentials.GetSupportMailCredentials()?.RecipientOverride;
        return !string.IsNullOrWhiteSpace(overrideTo) && MailAddress.TryCreate(overrideTo.Trim(), out var parsed)
            ? parsed.Address
            : SupportMailDefaults.SupportAddress;
    }

    public bool IsConfigured(out string? problem)
    {
        var account = _credentials.GetSupportMailCredentials();
        if (account == null || string.IsNullOrWhiteSpace(account.Host))
        {
            problem = "Set up the SMTP server first.";
            return false;
        }

        if (account.Port is < 1 or > 65535)
        {
            problem = "The SMTP port must be between 1 and 65535.";
            return false;
        }

        if (ResolveFrom(account) == null)
        {
            problem = "A valid From address (or an e-mail user name) is required.";
            return false;
        }

        problem = null;
        return true;
    }

    public static MailAddress? ResolveFrom(SupportMailCredentialSet account)
    {
        foreach (var candidate in new[] { account.FromAddress, account.UserName })
        {
            if (!string.IsNullOrWhiteSpace(candidate) && MailAddress.TryCreate(candidate.Trim(), out var parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    /// <summary>Sends a short message to the From address itself, to prove the SMTP account works without bothering support.</summary>
    public async Task<SupportMailResult> SendTestAsync(CancellationToken ct)
    {
        if (!IsConfigured(out var problem)) return new SupportMailResult(false, problem!);

        var account = _credentials.GetSupportMailCredentials()!;
        var self = ResolveFrom(account)!;

        var message = new SupportMailMessage
        {
            From = self,
            To = self,
            Subject = "Bold Reports Migrate: SMTP test",
            Body = $"This is a test message from Bold Reports Migrate {AppVersion}.{Environment.NewLine}" +
                   "Your SMTP settings work. No support request was sent."
        };

        return await SendAsync(account, message, self.Address, ct).ConfigureAwait(false);
    }

    /// <summary>Checks everything that can be checked before the (possibly slow) bundle is built.</summary>
    public SupportMailResult? Precheck(SupportRequest request)
    {
        if (!IsConfigured(out var problem)) return new SupportMailResult(false, problem!);

        var description = (request.Description ?? string.Empty).Trim();
        if (description.Length == 0)
        {
            return new SupportMailResult(false, "Describe what happened.");
        }

        if (description.Length > SupportMailDefaults.MaxDescriptionChars)
        {
            return new SupportMailResult(false, $"Keep the description under {SupportMailDefaults.MaxDescriptionChars} characters.");
        }

        if (!MailAddress.TryCreate((request.ReplyTo ?? string.Empty).Trim(), out _))
        {
            return new SupportMailResult(false, "Enter the e-mail address support should reply to.");
        }

        return null;
    }

    public async Task<SupportMailResult> SendSupportRequestAsync(
        SupportRequest request,
        SupportBundle bundle,
        string bundleFileName,
        CancellationToken ct)
    {
        var rejected = Precheck(request);
        if (rejected != null) return rejected;

        if (bundle.TooLarge)
        {
            return new SupportMailResult(
                false,
                $"The details are larger than the {SupportMailDefaults.MaxAttachmentBytes / (1024 * 1024)} MB that fits in the " +
                $"{SupportMailDefaults.MailboxLimitBytes / (1024 * 1024)} MB support mailbox. Turn off some attachments and try again.");
        }

        var description = request.Description.Trim();
        var replyTo = new MailAddress(request.ReplyTo.Trim());
        var account = _credentials.GetSupportMailCredentials()!;
        var recipient = ResolveRecipient();
        var isTest = !string.Equals(recipient, SupportMailDefaults.SupportAddress, StringComparison.OrdinalIgnoreCase);

        var to = isTest
            ? new MailAddress(recipient)
            : new MailAddress(SupportMailDefaults.SupportAddress, SupportMailDefaults.SupportDisplayName);

        var message = new SupportMailMessage
        {
            // From is the SMTP account; Reply-To is the customer, so support answers them directly.
            From = ResolveFrom(account)!,
            To = to,
            ReplyTo = replyTo,
            Subject = BuildSubject(description, request.RunId, isTest),
            Body = BuildBody(description, replyTo.Address, request.RunId, bundle.LogDropped),
            AttachmentName = bundleFileName,
            AttachmentBytes = bundle.Bytes
        };

        return await SendAsync(account, message, recipient, ct).ConfigureAwait(false);
    }

    public static string BuildSubject(string description, Guid? runId, bool isTest)
    {
        // Header injection guard: a subject is one line, whatever the customer pasted.
        var firstLine = description.Split('\n', 2)[0].Replace("\r", string.Empty).Trim();
        firstLine = Redactor.RedactSecrets(firstLine);
        if (firstLine.Length > 80) firstLine = firstLine[..80].TrimEnd() + "…";

        var run = runId is { } id ? $" · run {id.ToString("N")[..8]}" : string.Empty;
        return $"{(isTest ? "[TEST] " : string.Empty)}[Migrate {AppVersion}] {firstLine}{run}";
    }

    /// <param name="replyTo">The customer's address, or <c>null</c> when the mail is sent from their own mail program.</param>
    public static string BuildBody(string description, string? replyTo, Guid? runId, bool logDropped)
    {
        var nl = Environment.NewLine;
        var body = Redactor.RedactSecrets(description) + nl + nl +
                   "--" + nl +
                   (replyTo != null ? $"Customer e-mail: {replyTo}" + nl : string.Empty) +
                   $"App version: {AppVersion}" + nl +
                   $"Run id: {(runId?.ToString() ?? "(none)")}" + nl +
                   "Attached: a redacted support bundle (.zip). Passwords, tokens and connection strings are removed.";
        if (logDropped) body += nl + "The log was left out because the bundle was too large for the mailbox.";
        return body;
    }

    private async Task<SupportMailResult> SendAsync(
        SupportMailCredentialSet account,
        SupportMailMessage message,
        string recipient,
        CancellationToken ct)
    {
        try
        {
            await _sender.SendAsync(account, message, ct).ConfigureAwait(false);
            _logger.LogInformation("Support mail sent through {Host}:{Port} to {Recipient}.", account.Host, account.Port, recipient);
            return new SupportMailResult(true, $"Sent to {recipient}.", recipient);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The SMTP stack's messages can echo the server banner or account; redact before they leave.
            var safe = Redactor.RedactSecrets(Flatten(ex));
            _logger.LogWarning("Support mail through {Host}:{Port} failed: {Error}", account.Host, account.Port, safe);
            return new SupportMailResult(false, $"The mail server did not accept the message: {safe}");
        }
    }

    private static string Flatten(Exception ex)
    {
        var parts = new List<string>();
        for (var e = ex; e != null && parts.Count < 3; e = e.InnerException)
        {
            if (!string.IsNullOrWhiteSpace(e.Message)) parts.Add(e.Message.Trim());
        }

        return string.Join(" — ", parts.Distinct());
    }
}
