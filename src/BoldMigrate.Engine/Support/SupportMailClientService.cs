using System.Diagnostics;
using System.Text;
using BoldMigrate.Engine.Logging;
using Microsoft.Extensions.Logging;

namespace BoldMigrate.Engine.Support;

/// <summary>What is handed to the customer's own mail program. Nothing is sent until they press Send there.</summary>
public sealed record MailClientDraft(string To, string Subject, string Body, string AttachmentPath);

/// <summary>
/// How far the launch got. <see cref="Method"/> is <c>outlook</c> (draft with the zip attached),
/// <c>mailto</c> (draft opened without the attachment) or <c>none</c>.
/// </summary>
public sealed record MailClientLaunchResult(string Method, bool Opened, string Detail);

/// <summary>Opens a draft in the mail program on this computer. A seam so the service can be tested.</summary>
public interface ISupportMailClientLauncher
{
    MailClientLaunchResult Launch(MailClientDraft draft);
}

/// <summary>What the customer is told after pressing the button.</summary>
public sealed record SupportMailClientResult(
    bool Success,
    string Message,
    string? Method = null,
    string? AttachmentPath = null);

/// <summary>
/// Opens a ready-to-send support email in the customer's mail program. The recipient is always the
/// built-in support address and is never taken from a request.
/// </summary>
public sealed class SupportMailClientService
{
    private readonly ISupportMailClientLauncher _launcher;
    private readonly ILogger<SupportMailClientService> _logger;

    public SupportMailClientService(ISupportMailClientLauncher launcher, ILogger<SupportMailClientService> logger)
    {
        _launcher = launcher;
        _logger = logger;
    }

    /// <summary>
    /// The sender is the customer's own mail account, so no reply-to address is needed here.
    /// </summary>
    public static SupportMailClientResult? Precheck(SupportRequest request)
    {
        var description = (request.Description ?? string.Empty).Trim();
        if (description.Length == 0)
        {
            return new SupportMailClientResult(false, "Describe what happened.");
        }

        if (description.Length > SupportMailDefaults.MaxDescriptionChars)
        {
            return new SupportMailClientResult(
                false, $"Keep the description under {SupportMailDefaults.MaxDescriptionChars} characters.");
        }

        return null;
    }

    public SupportMailClientResult Open(SupportRequest request, SupportBundle bundle, string zipPath)
    {
        var rejected = Precheck(request);
        if (rejected != null) return rejected;

        if (bundle.TooLarge)
        {
            return new SupportMailClientResult(
                false,
                $"The details are larger than the {SupportMailDefaults.MaxAttachmentBytes / (1024 * 1024)} MB that fits in the " +
                $"{SupportMailDefaults.MailboxLimitBytes / (1024 * 1024)} MB support mailbox. Turn off some attachments and try again.");
        }

        var description = request.Description.Trim();
        var draft = new MailClientDraft(
            SupportMailDefaults.SupportAddress,
            SupportMailService.BuildSubject(description, request.RunId, isTest: false),
            SupportMailService.BuildBody(description, replyTo: null, request.RunId, bundle.LogDropped),
            zipPath);

        MailClientLaunchResult launched;
        try
        {
            launched = _launcher.Launch(draft);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Opening the mail program failed: {Error}", Redactor.RedactSecrets(ex.Message));
            return new SupportMailClientResult(
                false,
                "Could not open a mail program on this computer. The details file was saved so you can send it yourself.",
                "none",
                zipPath);
        }

        _logger.LogInformation("Support mail draft opened with method {Method}.", launched.Method);

        return launched.Method switch
        {
            "outlook" => new SupportMailClientResult(
                true,
                "Your email is open in Outlook with the details attached. Check it, then press Send.",
                "outlook",
                zipPath),
            "mailto" => new SupportMailClientResult(
                true,
                "Your mail program opened, but it cannot attach files by itself. Attach the details file from the folder window that opened, then press Send.",
                "mailto",
                zipPath),
            _ => new SupportMailClientResult(
                false,
                launched.Detail,
                "none",
                zipPath)
        };
    }
}

/// <summary>
/// Windows launcher. It tries classic Outlook through COM (the only way to attach a file), and falls
/// back to a <c>mailto:</c> link, which every mail program understands but which cannot carry an
/// attachment — so the file is revealed in Explorer for the customer to attach.
/// </summary>
public sealed class WindowsMailClientLauncher : ISupportMailClientLauncher
{
    // Long mailto links are cut off by some shells, so the body is trimmed to stay well under the limit.
    private const int MaxMailtoLength = 1800;

    public MailClientLaunchResult Launch(MailClientDraft draft)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new MailClientLaunchResult(
                "none",
                false,
                "Opening a mail program is only supported in the Windows desktop app. Use the SMTP option, or download the support bundle and email it yourself.");
        }

        if (TryOutlook(draft))
        {
            return new MailClientLaunchResult("outlook", true, "Opened in Outlook.");
        }

        var url = BuildMailtoUrl(draft.To, draft.Subject, draft.Body);
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        RevealInExplorer(draft.AttachmentPath);
        return new MailClientLaunchResult("mailto", true, "Opened the default mail program without the attachment.");
    }

    private static bool TryOutlook(MailClientDraft draft)
    {
        try
        {
            var type = Type.GetTypeFromProgID("Outlook.Application");
            if (type == null) return false;

            dynamic? app = Activator.CreateInstance(type);
            if (app == null) return false;

            dynamic mail = app.CreateItem(0); // olMailItem
            mail.To = draft.To;
            mail.Subject = draft.Subject;
            mail.Body = draft.Body;
            mail.Attachments.Add(draft.AttachmentPath);

            // Display, never Send: the customer reads what leaves their computer and presses Send themselves.
            mail.Display(false);
            return true;
        }
        catch (Exception)
        {
            // Outlook missing, blocked by policy, or the new Outlook (no COM): use the mailto fallback.
            return false;
        }
    }

    private static void RevealInExplorer(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            Process.Start(new ProcessStartInfo("explorer.exe")
            {
                Arguments = $"/select,\"{path}\"",
                UseShellExecute = true
            });
        }
        catch (Exception)
        {
            // Revealing the file is a convenience; the path is also shown in the app.
        }
    }

    /// <summary>
    /// A <c>mailto:</c> link with everything percent-encoded, so no character of the subject or body can
    /// add a header. The body is shortened, never the recipient or subject, to fit the length limit.
    /// </summary>
    public static string BuildMailtoUrl(string to, string subject, string body)
    {
        var singleLineSubject = subject.Replace("\r", " ").Replace("\n", " ");
        var prefix = $"mailto:{Uri.EscapeDataString(to)}?subject={Uri.EscapeDataString(singleLineSubject)}&body=";

        var text = body;
        var encoded = Uri.EscapeDataString(text);
        while (prefix.Length + encoded.Length > MaxMailtoLength && text.Length > 0)
        {
            var next = Math.Max(0, text.Length - Math.Max(20, text.Length / 10));
            text = text[..next];
            encoded = Uri.EscapeDataString(text);
        }

        return prefix + encoded;
    }
}
