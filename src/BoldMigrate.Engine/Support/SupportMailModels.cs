using System.Net.Mail;

namespace BoldMigrate.Engine.Support;

/// <summary>Fixed facts about where a support request goes.</summary>
public static class SupportMailDefaults
{
    public const string SupportAddress = "support@boldreports.com";
    public const string SupportDisplayName = "Bold Reports Support";

    /// <summary>The support mailbox refuses messages larger than this.</summary>
    public const long MailboxLimitBytes = 20L * 1024 * 1024;

    /// <summary>
    /// The largest zip we will attach. Mail encodes attachments in base64, which adds about a third,
    /// so a 14 MB zip is roughly 19 MB on the wire — just under the mailbox limit.
    /// </summary>
    public const long MaxAttachmentBytes = 14L * 1024 * 1024;

    public const int MaxDescriptionChars = 5000;
}

/// <summary>One message handed to an <see cref="ISupportMailSender"/>.</summary>
public sealed class SupportMailMessage
{
    public required MailAddress From { get; init; }
    public required MailAddress To { get; init; }
    public MailAddress? ReplyTo { get; init; }
    public required string Subject { get; init; }
    public required string Body { get; init; }
    public string? AttachmentName { get; init; }
    public byte[]? AttachmentBytes { get; init; }
}

/// <summary>Outcome of a send. <see cref="Message"/> is already redacted and safe to show.</summary>
public sealed record SupportMailResult(bool Success, string Message, string? Recipient = null);

/// <summary>What the customer typed and chose in the "report a problem" form.</summary>
public sealed class SupportRequest
{
    public string Description { get; set; } = string.Empty;

    /// <summary>The customer's own address. Support replies go here.</summary>
    public string ReplyTo { get; set; } = string.Empty;

    public Guid? RunId { get; set; }
    public Guid? EscalationReportId { get; set; }
    public bool IncludeAiTranscript { get; set; } = true;
    public bool IncludeRunDetails { get; set; } = true;
    public bool IncludeLog { get; set; } = true;
    public bool IncludeSettings { get; set; } = true;
}
