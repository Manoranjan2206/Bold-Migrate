using System.Collections.Concurrent;

/// <summary>
/// Thread-safe, per-conversion diagnostics sink for the Word -> RDL conversion core
/// (<c>LoggerManager</c>). Uses an <see cref="AsyncLocal{T}"/> scope so concurrent Word conversions
/// inside the same isolated load context never mix log messages or last-error state.
/// </summary>
internal static class LoggerManager
{
    private static readonly AsyncLocal<LogScope?> CurrentScope = new();

    internal static IDisposable BeginScope()
    {
        var prior = CurrentScope.Value;
        var next = new LogScope(prior);
        CurrentScope.Value = next;
        return next;
    }

    /// <summary>Messages captured inside the current conversion scope, oldest first.</summary>
    internal static IReadOnlyList<string> Messages => CurrentScope.Value?.Messages ?? Array.Empty<string>();

    /// <summary>The most recent error message in the current scope, or null when none was logged.</summary>
    internal static string? LastError => CurrentScope.Value?.LastError;

    public static void LogError(string error)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            return;
        }

        var safe = BoldMigrate.Workers.Office.OfficeSecretRedactor.RedactSecrets(error);
        CurrentScope.Value?.Add("ERROR", safe, isError: true);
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
        CurrentScope.Value?.Add(level, safe, isError: false);
    }

    private sealed class LogScope : IDisposable
    {
        private readonly LogScope? _prior;
        private readonly ConcurrentQueue<string> _captured = new();

        public LogScope(LogScope? prior) => _prior = prior;

        public string? LastError { get; private set; }
        public IReadOnlyList<string> Messages => _captured.ToArray();

        public void Add(string level, string safeMessage, bool isError)
        {
            if (isError)
            {
                LastError = safeMessage;
            }
            _captured.Enqueue($"[{level}] {safeMessage}");
        }

        public void Dispose()
        {
            if (CurrentScope.Value == this)
            {
                CurrentScope.Value = _prior;
            }
        }
    }
}
