using System.Net;
using System.Net.Mail;
using System.Net.Sockets;
using System.Text;
using BoldMigrate.Engine.Support;
using BoldMigrate.Infrastructure.Credentials;

namespace BoldMigrate.Engine.Tests.Support;

/// <summary>
/// Drives the real <see cref="SmtpSupportMailSender"/> against a tiny in-process SMTP server, so the
/// wire format (recipient, Reply-To, attachment) is checked without a real mail server.
/// </summary>
public class SmtpSupportMailSenderTests
{
    private sealed class FakeSmtpServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task _loop;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public string Data { get; private set; } = string.Empty;
        public string Commands { get; private set; } = string.Empty;

        public FakeSmtpServer()
        {
            _listener.Start();
            _loop = Task.Run(HandleOneClientAsync);
        }

        private async Task HandleOneClientAsync()
        {
            using var client = await _listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            using var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };

            await writer.WriteLineAsync("220 fake.smtp ready");
            var data = new StringBuilder();
            var commands = new StringBuilder();
            string? line;
            while ((line = await reader.ReadLineAsync()) != null)
            {
                commands.AppendLine(line);
                var verb = line.Length >= 4 ? line[..4].ToUpperInvariant() : line.ToUpperInvariant();
                switch (verb)
                {
                    case "EHLO":
                    case "HELO":
                        await writer.WriteLineAsync("250 fake.smtp");
                        break;
                    case "DATA":
                        await writer.WriteLineAsync("354 go ahead");
                        while ((line = await reader.ReadLineAsync()) != null && line != ".")
                        {
                            data.AppendLine(line);
                        }
                        await writer.WriteLineAsync("250 queued");
                        break;
                    case "QUIT":
                        await writer.WriteLineAsync("221 bye");
                        Data = data.ToString();
                        Commands = commands.ToString();
                        return;
                    default:
                        await writer.WriteLineAsync("250 ok");
                        break;
                }
            }

            Data = data.ToString();
            Commands = commands.ToString();
        }

        public Task WaitAsync() => _loop.WaitAsync(TimeSpan.FromSeconds(10));

        public void Dispose() => _listener.Stop();
    }

    [Fact]
    public async Task SendsTheMessageWithReplyToAndAZipAttachment()
    {
        using var server = new FakeSmtpServer();
        var account = new SupportMailCredentialSet
        {
            Host = "127.0.0.1",
            Port = server.Port,
            Security = "none"
        };

        var message = new SupportMailMessage
        {
            From = new MailAddress("me@contoso.test"),
            To = new MailAddress("support@boldreports.com", "Bold Reports Support"),
            ReplyTo = new MailAddress("customer@acme.test"),
            Subject = "[Migrate 1.0] The viewer will not open",
            Body = "Details are attached.",
            AttachmentName = "migrate-support-test.zip",
            AttachmentBytes = Encoding.ASCII.GetBytes("PK-fake-zip-bytes")
        };

        await new SmtpSupportMailSender().SendAsync(account, message, default);
        await server.WaitAsync();

        Assert.Contains("RCPT TO:<support@boldreports.com>", server.Commands, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("MAIL FROM:<me@contoso.test>", server.Commands, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Reply-To: customer@acme.test", server.Data, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Subject: [Migrate 1.0] The viewer will not open", server.Data);
        Assert.Contains("migrate-support-test.zip", server.Data);
        Assert.Contains("application/zip", server.Data);
        Assert.Contains(Convert.ToBase64String(Encoding.ASCII.GetBytes("PK-fake-zip-bytes")), server.Data);
    }
}
