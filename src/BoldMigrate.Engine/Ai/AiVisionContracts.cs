namespace BoldMigrate.Engine.Ai;

/// <summary>One attachment handed to the model, preceded by its own text label.</summary>
public sealed class AiVisionImage
{
    /// <summary>What this image is, in the operator's language. Sent as a text block before the image.</summary>
    public required string Label { get; init; }

    public required string MediaType { get; init; }

    public required byte[] Data { get; init; }
}

/// <summary>
/// A single structured-output vision call. The provider classes differ only in envelope shape, so
/// everything above the wire — prompt, images, schema pinning, token budget — is shared here.
/// </summary>
public sealed class AiVisionRequest
{
    public required string Model { get; init; }

    public required string SystemPrompt { get; init; }

    /// <summary>The context block sent after the images.</summary>
    public required string UserText { get; init; }

    public IReadOnlyList<AiVisionImage> Images { get; init; } = [];

    public int MaxOutputTokens { get; init; } = 2048;

    /// <summary>
    /// When false the provider asks for free text rather than pinning the verdict schema. Used by
    /// the key probe, which only needs to know that the key and model are real.
    /// </summary>
    public bool StructuredOutput { get; init; } = true;

    /// <summary>
    /// The structured answer to pin when <see cref="StructuredOutput"/> is true. Null means the
    /// visual verdict, which is what every request asked for before other kinds existed.
    /// </summary>
    public AiOutputSchema? Schema { get; init; }

    /// <summary>The schema actually in force for this request.</summary>
    public AiOutputSchema EffectiveSchema => Schema ?? AiOutputSchema.Verdict;
}

/// <summary>
/// The normalised outcome of a provider call. Never throws out to callers: a transport failure,
/// an HTTP error and a malformed body all arrive here as <see cref="Success"/> false with a code
/// from <see cref="BoldMigrate.Core.ErrorCatalogue"/>.
/// </summary>
public sealed class AiVisionResult
{
    public bool Success { get; init; }

    /// <summary>The model's JSON payload, already unwrapped from the provider envelope.</summary>
    public string? Json { get; init; }

    /// <summary>AI-001, AI-002 or AI-003. Null on success.</summary>
    public string? ErrorCode { get; init; }

    /// <summary>Redacted, operator-facing failure text. Null on success.</summary>
    public string? ErrorMessage { get; init; }

    public int? InputTokens { get; init; }

    public int? OutputTokens { get; init; }

    public long DurationMs { get; init; }

    public static AiVisionResult Ok(string json, int? inputTokens, int? outputTokens, long durationMs) =>
        new() { Success = true, Json = json, InputTokens = inputTokens, OutputTokens = outputTokens, DurationMs = durationMs };

    public static AiVisionResult Fail(string errorCode, string message, long durationMs = 0) =>
        new() { Success = false, ErrorCode = errorCode, ErrorMessage = message, DurationMs = durationMs };
}

/// <summary>Result of the settings-time key probe.</summary>
public sealed record AiKeyTestResult(bool Success, string ProviderId, string Model, string Message);

/// <summary>
/// A vision-capable chat provider reachable over its public REST API. Implementations hold no
/// state beyond the key and endpoint they were constructed with.
/// </summary>
public interface IAiVisionProvider
{
    string ProviderId { get; }

    /// <summary>The model this provider instance will call.</summary>
    string Model { get; }

    Task<AiVisionResult> CompleteAsync(AiVisionRequest request, CancellationToken ct);

    /// <summary>
    /// A cheap text-only round trip that proves the key is accepted <em>and</em> that the named
    /// model exists — so a typo fails at configuration time rather than silently at review time.
    /// </summary>
    Task<AiKeyTestResult> TestKeyAsync(CancellationToken ct);
}
