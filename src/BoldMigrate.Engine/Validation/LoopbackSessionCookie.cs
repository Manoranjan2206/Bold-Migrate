namespace BoldMigrate.Engine.Validation;

/// <summary>
/// The desktop shell's per-launch session cookie, held in memory so the render validator's browser
/// can reach this process's own loopback host.
///
/// The shell gates every request on a session cookie, and Playwright opens each report in a fresh
/// browser context that has no cookies at all. Without this the runner page is answered 403, the
/// page never sets <c>data-render-status</c>, and every report fails with "the viewer never began
/// rendering" — a timeout message describing a refusal.
///
/// It is registered only when the host was started with a session token, so the web host and the
/// container resolve nothing here and the validator behaves exactly as before. The value is the
/// live session token: it is never written to SQLite, settings.json, a log line or a response body,
/// and it is deliberately NOT carried in the runner URL, which is logged on every report.
/// </summary>
public sealed class LoopbackSessionCookie
{
    public LoopbackSessionCookie(string name, string value)
    {
        Name = name;
        Value = value;
    }

    public string Name { get; }

    public string Value { get; }
}
