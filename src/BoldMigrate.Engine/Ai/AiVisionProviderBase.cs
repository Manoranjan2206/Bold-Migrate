using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BoldMigrate.Core;
using BoldMigrate.Engine.Logging;

namespace BoldMigrate.Engine.Ai;

/// <summary>
/// The HTTP plumbing and failure mapping every provider shares. Subclasses supply only the request
/// envelope, the endpoint and how to unwrap a response.
///
/// Two rules hold for all of them: nothing from the request body is ever logged or surfaced (it
/// contains the renders and, in a header, the key), and no transport failure escapes as an
/// exception — callers get an <see cref="AiVisionResult"/> carrying an
/// <see cref="ErrorCatalogue"/> code, because a failed AI call must never turn a passing report
/// into a failing one.
/// </summary>
public abstract class AiVisionProviderBase : IAiVisionProvider
{
    private readonly HttpClient _http;
    private readonly int _timeoutSeconds;

    protected AiVisionProviderBase(HttpClient http, string apiKey, string model, int timeoutSeconds)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        ApiKey = apiKey ?? string.Empty;
        Model = model ?? string.Empty;
        _timeoutSeconds = Math.Clamp(timeoutSeconds <= 0 ? 90 : timeoutSeconds, 10, 600);
    }

    protected string ApiKey { get; }

    public abstract string ProviderId { get; }

    public string Model { get; }

    protected static readonly JsonSerializerOptions Compact = new() { WriteIndented = false };

    /// <summary>Builds the absolute request URL for this call.</summary>
    protected abstract string BuildUrl();

    /// <summary>Builds the provider-specific request body.</summary>
    protected abstract JsonObject BuildBody(AiVisionRequest request);

    /// <summary>Applies the provider's authentication header(s).</summary>
    protected abstract void ApplyAuth(HttpRequestMessage message);

    /// <summary>Pulls the model's payload out of the provider's response envelope.</summary>
    protected abstract (string? Payload, int? InputTokens, int? OutputTokens) ReadResponse(JsonElement root, bool structured);

    /// <summary>
    /// One sentence naming the likely cause of a 401/403, shown after the provider's own words.
    /// A provider overrides this where the shape of the key it was handed can tell the operator
    /// something the provider's "invalid key" reply cannot — most often that the string is a token
    /// of a different kind. The key itself is never part of the answer, only what kind it looks
    /// like. Returns null when nothing useful can be said.
    /// </summary>
    protected virtual string? DescribeAuthFailure() => null;

    public async Task<AiVisionResult> CompleteAsync(AiVisionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(ApiKey))
        {
            return AiVisionResult.Fail(ErrorCatalogue.Ai001, ErrorCatalogue.FormatMessage(ErrorCatalogue.Ai001));
        }

        if (string.IsNullOrWhiteSpace(request.Model))
        {
            return AiVisionResult.Fail(
                ErrorCatalogue.Ai002,
                "No model is configured for this provider. Set one in Settings, AI Review.");
        }

        var clock = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(_timeoutSeconds));

        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, BuildUrl());
            ApplyAuth(message);
            message.Content = new StringContent(BuildBody(request).ToJsonString(Compact), Encoding.UTF8);
            message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

            using var response = await _http.SendAsync(message, HttpCompletionOption.ResponseContentRead, timeout.Token);
            var body = await response.Content.ReadAsStringAsync(timeout.Token);

            if (!response.IsSuccessStatusCode)
            {
                var hint = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                    ? DescribeAuthFailure()
                    : null;

                return AiVisionResult.Fail(
                    ErrorCatalogue.Ai002,
                    $"{ProviderId} returned {(int)response.StatusCode}: {Summarise(body)}"
                        + (hint == null ? string.Empty : $" {hint}"),
                    clock.ElapsedMilliseconds);
            }

            using var doc = JsonDocument.Parse(body);
            var (payload, inputTokens, outputTokens) = ReadResponse(doc.RootElement, request.StructuredOutput);

            if (string.IsNullOrWhiteSpace(payload))
            {
                return AiVisionResult.Fail(
                    ErrorCatalogue.Ai002,
                    $"{ProviderId} returned no usable content.",
                    clock.ElapsedMilliseconds);
            }

            if (!request.StructuredOutput)
            {
                return AiVisionResult.Ok(payload, inputTokens, outputTokens, clock.ElapsedMilliseconds);
            }

            var json = AiJsonExtractor.Extract(payload);
            if (json == null)
            {
                return AiVisionResult.Fail(
                    ErrorCatalogue.Ai002,
                    $"{ProviderId} did not return a complete JSON verdict. The response may have been cut short.",
                    clock.ElapsedMilliseconds);
            }

            return AiVisionResult.Ok(json, inputTokens, outputTokens, clock.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return AiVisionResult.Fail(ErrorCatalogue.Ai003, "The review was cancelled.", clock.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            return AiVisionResult.Fail(
                ErrorCatalogue.Ai003,
                $"{ProviderId} did not respond within {_timeoutSeconds} seconds.",
                clock.ElapsedMilliseconds);
        }
        catch (HttpRequestException ex)
        {
            return AiVisionResult.Fail(
                ErrorCatalogue.Ai003,
                $"{ProviderId} could not be reached: {Summarise(ex.Message)}",
                clock.ElapsedMilliseconds);
        }
        catch (JsonException)
        {
            return AiVisionResult.Fail(
                ErrorCatalogue.Ai002,
                $"{ProviderId} returned a response this build could not parse.",
                clock.ElapsedMilliseconds);
        }
    }

    public async Task<AiKeyTestResult> TestKeyAsync(CancellationToken ct)
    {
        var probe = new AiVisionRequest
        {
            Model = Model,
            SystemPrompt = "You are a connectivity probe. Answer with a single word.",
            UserText = "Reply with the word OK.",
            MaxOutputTokens = 16,
            StructuredOutput = false
        };

        var result = await CompleteAsync(probe, ct);

        return result.Success
            ? new AiKeyTestResult(true, ProviderId, Model, $"{Model} responded in {result.DurationMs} ms.")
            : new AiKeyTestResult(false, ProviderId, Model, result.ErrorMessage ?? "The provider rejected the request.");
    }

    /// <summary>
    /// Trims a provider's error text to one readable line and runs it through the redactor — an
    /// error body can echo the request, and some providers echo a prefix of the key.
    /// </summary>
    protected static string Summarise(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "no detail supplied";

        var redacted = Redactor.RedactSecrets(text).Replace('\r', ' ').Replace('\n', ' ').Trim();
        return redacted.Length <= 400 ? redacted : redacted[..400] + "…";
    }

    protected static JsonArray ImageAndLabelParts(
        AiVisionRequest request,
        Func<AiVisionImage, JsonObject> imagePart,
        Func<string, JsonObject> textPart)
    {
        var parts = new JsonArray();
        foreach (var image in request.Images)
        {
            parts.Add(textPart(image.Label));
            parts.Add(imagePart(image));
        }

        parts.Add(textPart(request.UserText));
        return parts;
    }

    protected static int? ReadInt(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var number)
            ? number
            : null;
}
