using System.Collections.Concurrent;

/// <summary>
/// Diagnostics sink for the vendored <c>converters/word-to-rdl</c> conversion sources, which log
/// through a global <c>LoggerManager</c>. The original web app routed these to log4net files; inside
/// the Bold Migrate worker they are captured so the host can surface the real failure reason, and
/// mirrored to stderr (never stdout, which carries the JSON protocol).
/// </summary>
internal static class LoggerManager
{
    private static readonly ConcurrentQueue<string> Captured = new();

    /// <summary>Messages captured since the last <see cref="Reset"/>, oldest first.</summary>
    internal static IReadOnlyList<string> Messages => Captured.ToArray();

    /// <summary>The most recent error message, or null when none was logged.</summary>
    internal static string? LastError { get; private set; }

    internal static void Reset()
    {
        while (Captured.TryDequeue(out _))
        {
        }

        LastError = null;
    }

    public static void LogError(string error)
    {
        LastError = error;
        Write("ERROR", error);
    }

    public static void LogWarn(string warn) => Write("WARN", warn);

    public static void LogInfo(string info) => Write("INFO", info);

    private static void Write(string level, string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        var safe = BoldMigrate.Workers.Office.OfficeSecretRedactor.RedactSecrets(message);
        var line = $"[{level}] {safe}";
        Captured.Enqueue(line);
        Console.Error.WriteLine(line);
    }
}
