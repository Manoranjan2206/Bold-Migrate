using System.Net;
using System.Net.Mail;
using System.Text;
using BoldMigrate.Infrastructure.Credentials;

namespace BoldMigrate.Engine.Support;

/// <summary>Sends one message through an SMTP server. A seam so the service can be tested without a network.</summary>
public interface ISupportMailSender
{
    Task SendAsync(SupportMailCredentialSet account, SupportMailMessage message, CancellationToken ct);
}

/// <summary>
/// <see cref="SmtpClient"/>-based sender. It speaks plain SMTP or explicit STARTTLS (port 587, or 25);
/// implicit TLS on port 465 is not supported by this client.
/// </summary>
public sealed class SmtpSupportMailSender : ISupportMailSender
{
    private const int TimeoutMilliseconds = 30_000;

    public async Task SendAsync(SupportMailCredentialSet account, SupportMailMessage message, CancellationToken ct)
    {
        using var client = new SmtpClient(account.Host!.Trim(), account.Port)
        {
            DeliveryMethod = SmtpDeliveryMethod.Network,
            EnableSsl = !string.Equals(account.Security, "none", StringComparison.OrdinalIgnoreCase),
            Timeout = TimeoutMilliseconds,
            UseDefaultCredentials = false
        };

        if (!string.IsNullOrWhiteSpace(account.UserName))
        {
            client.Credentials = new NetworkCredential(account.UserName.Trim(), account.Password ?? string.Empty);
        }

        using var mail = new MailMessage
        {
            From = message.From,
            Subject = message.Subject,
            Body = message.Body,
            IsBodyHtml = false,
            SubjectEncoding = Encoding.UTF8,
            BodyEncoding = Encoding.UTF8
        };
        mail.To.Add(message.To);
        if (message.ReplyTo != null) mail.ReplyToList.Add(message.ReplyTo);

        MemoryStream? attachmentStream = null;
        try
        {
            if (message.AttachmentBytes is { Length: > 0 } bytes)
            {
                attachmentStream = new MemoryStream(bytes, writable: false);
                mail.Attachments.Add(new Attachment(
                    attachmentStream,
                    message.AttachmentName ?? "support-bundle.zip",
                    "application/zip"));
            }

            await client.SendMailAsync(mail, ct).ConfigureAwait(false);
        }
        finally
        {
            attachmentStream?.Dispose();
        }
    }
}
