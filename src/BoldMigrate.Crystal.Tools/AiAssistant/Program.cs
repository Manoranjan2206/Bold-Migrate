// The converter console's AI assistant: one request per call to the configured AI provider
// (Anthropic Claude, OpenAI, Google Gemini, or Azure OpenAI), answered as structured JSON
// checked by the converter (expressions compile, Bold Reports renders, design checks pass).
//
// usage: RptToRdlAi <fix|assess> <request.json> <response.json>
// The API key comes from child process environment variables only (AI_PROVIDER, AI_API_KEY,
// AI_MODEL, AI_ENDPOINT, AI_DEPLOYMENT, or provider-native fallback variables); it is never
// printed or written to disk.
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;
using BoldReports.Convertor.CrystalReportToSSRS.AiAssistant;

if (args.Length < 3 || args[0] is not ("fix" or "assess"))
{
    await Console.Error.WriteLineAsync("usage: RptToRdlAi <fix|assess> <request.json> <response.json>");
    return 1;
}
string task = args[0], requestPath = args[1], responsePath = args[2];
var output = new JsonObject { ["task"] = task };
try
{
    JsonObject request = JsonNode.Parse(await File.ReadAllTextAsync(requestPath))?.AsObject() ?? throw new InvalidDataException("empty request");
    string? requestedModel = Take(request, "model");
    bool webSearch = task == "fix" && !string.Equals(Take(request, "webSearch"), "false", StringComparison.OrdinalIgnoreCase);
    Effort effort = (Take(request, "effort") ?? "high").ToLowerInvariant() switch
    {
        "low" => Effort.Low,
        "medium" => Effort.Medium,
        "xhigh" => Effort.Xhigh,
        "max" => Effort.Max,
        _ => Effort.High,
    };
    long maxTokens = long.TryParse(Take(request, "maxTokens"), out long m) && m > 0 ? m : 64000;
    JsonArray documents = request["documents"] as JsonArray ?? [];
    JsonArray images = request["images"] as JsonArray ?? [];
    request.Remove("documents");
    request.Remove("images");

    ResolvedProviderConfig cfg = MultiProviderHelper.ResolveFromEnvironment(requestedModel);
    (string system, string instruction, Dictionary<string, JsonElement> schema) = Prompts.For(task);
    var notes = new JsonArray();
    int docBudget = MultiProviderHelper.MaxDocumentChars(cfg.ProviderId);
    string payloadJson = request.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    if (cfg.ProviderId == "anthropic")
    {
        using AnthropicClient client = new() { ApiKey = cfg.ApiKey, MaxRetries = 4, Timeout = TimeSpan.FromMinutes(30) };
        List<BetaContentBlockParam> content = Content(documents, images, instruction, payloadJson, docBudget, notes, out bool cached);
        var call = new Call(client, cfg.Model, system, cached, content, schema, effort, maxTokens);

        Reply reply;
        try
        {
            reply = await call.Ask(webSearch);
        }
        catch (AnthropicBadRequestException ex) when (webSearch)
        {
            notes.Add("web search was not accepted with this request (" + Shorten(ex.Message, 200) + "); answered without it");
            reply = await call.Ask(false);
        }
        if (reply.StopReason == "pause_turn")
        {
            notes.Add("the web search paused; answered without it");
            Reply again = await call.Ask(false);
            again.Add(reply);
            reply = again;
        }
        output["model"] = reply.Model;
        output["stopReason"] = reply.StopReason;
        output["inputTokens"] = reply.InputTokens;
        output["outputTokens"] = reply.OutputTokens;
        output["cacheReadTokens"] = reply.CacheRead;
        output["cacheWriteTokens"] = reply.CacheWrite;
        output["webSearches"] = reply.Searches;
        foreach (string fallback in reply.Fallbacks)
        {
            notes.Add(fallback);
        }
        output["notes"] = notes;
        if (reply.StopReason == "refusal")
        {
            throw new InvalidOperationException("the model declined the request" + (reply.RefusalCategory is { } category ? " (" + category + ")" : string.Empty));
        }
        JsonNode? answer = reply.Answer();
        if (answer == null)
        {
            throw new InvalidDataException(reply.StopReason == "max_tokens"
                ? "the answer was cut off at " + maxTokens + " output tokens (raise aiMaxTokens)"
                : "the answer is not JSON: " + Shorten(reply.LastText, 200));
        }
        output["answer"] = answer;
        output["ok"] = true;
    }
    else
    {
        List<(string Kind, string Text, byte[]? PngBytes)> parts = BuildGenericParts(documents, images, instruction, payloadJson, docBudget, notes);
        var (usedModel, stopReason, inTok, outTok, parsed) = cfg.ProviderId == "gemini"
            ? await MultiProviderHelper.CallGeminiAsync(cfg, system, parts, schema, maxTokens)
            : await MultiProviderHelper.CallOpenAiCompatibleAsync(cfg, task, system, parts, schema, maxTokens);

        output["model"] = usedModel;
        output["stopReason"] = stopReason;
        output["inputTokens"] = inTok;
        output["outputTokens"] = outTok;
        output["cacheReadTokens"] = 0L;
        output["cacheWriteTokens"] = 0L;
        output["webSearches"] = 0L;
        output["notes"] = notes;
        output["answer"] = parsed;
        output["ok"] = true;
    }
}
catch (AnthropicApiException ex)
{
    output["ok"] = false;
    output["error"] = "Anthropic API error: " + ex.Message;
}
catch (Exception ex)
{
    output["ok"] = false;
    output["error"] = ex.GetType().Name + ": " + ex.Message;
}
await File.WriteAllTextAsync(responsePath, output.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
bool ok = output["ok"]?.GetValue<bool>() ?? false;
Console.WriteLine(ok ? "ok: " + task + " (" + output["inputTokens"] + " in, " + output["outputTokens"] + " out tokens, " + output["cacheReadTokens"] + " read from the cache)" : "error: " + output["error"]);
return ok ? 0 : 2;

static string? Take(JsonObject request, string name)
{
    JsonNode? node = request[name];
    request.Remove(name);
    return node?.GetValueKind() switch
    {
        null => null,
        JsonValueKind.String => node.GetValue<string>(),
        _ => node.ToJsonString(),
    };
}

static string Shorten(string text, int length) => text.Length <= length ? text : text[..length] + "...";

static List<(string Title, string Body, bool Stable)> ReadCappedDocuments(JsonArray documents, int maxTotalChars, JsonArray notes)
{
    var loaded = new List<(string Title, string Body, bool Stable)>();
    foreach (JsonNode? document in documents)
    {
        string? file = document?["file"]?.GetValue<string>();
        if (file == null || !File.Exists(file))
        {
            notes.Add("document not found: " + file);
            continue;
        }
        string title = document?["title"]?.GetValue<string>() ?? Path.GetFileName(file);
        string body = File.ReadAllText(file);
        bool isStable = document?["stable"]?.GetValue<bool>() == true;
        loaded.Add((title, body, isStable));
    }

    int total = loaded.Sum(d => d.Body.Length);
    if (total > maxTotalChars)
    {
        int excess = total - maxTotalChars;
        for (int i = 0; i < loaded.Count && excess > 0; i++)
        {
            if (loaded[i].Body.Length <= 4000) continue;
            int keep = Math.Max(4000, loaded[i].Body.Length - excess);
            int cut = loaded[i].Body.Length - keep;
            loaded[i] = (loaded[i].Title, loaded[i].Body[..keep] + "\n<!-- truncated " + cut + " chars for provider context window -->", loaded[i].Stable);
            excess -= cut;
            notes.Add($"trimmed '{loaded[i].Title}' by {cut} chars to fit provider context limit");
        }
    }
    return loaded;
}

static List<(string Kind, string Text, byte[]? PngBytes)> BuildGenericParts(
    JsonArray documents, JsonArray images, string instruction, string payload, int maxDocChars, JsonArray notes)
{
    var parts = new List<(string Kind, string Text, byte[]? PngBytes)>();
    foreach (var doc in ReadCappedDocuments(documents, maxDocChars, notes))
    {
        parts.Add(("text", "<document title=\"" + doc.Title.Replace("\"", "'", StringComparison.Ordinal) + "\">\n" + doc.Body + "\n</document>", null));
    }
    foreach (JsonNode? image in images)
    {
        string? file = image?["file"]?.GetValue<string>();
        if (file == null || !File.Exists(file)) continue;
        byte[] bytes = File.ReadAllBytes(file);
        (int width, int height) = PngSize(bytes);
        if (bytes.Length > 3_700_000 || width > 7900 || height > 7900 || width == 0)
        {
            notes.Add("image left out (too large or not PNG): " + Path.GetFileName(file));
            continue;
        }
        parts.Add(("text", "Image: " + (image?["title"]?.GetValue<string>() ?? Path.GetFileName(file)), null));
        parts.Add(("image", string.Empty, bytes));
    }
    parts.Add(("text", instruction + "\n\n<request>\n" + payload + "\n</request>", null));
    return parts;
}

// <summary>
// The user message: the stable documents and images first (the cache breakpoint after the last of them), then the
// ones of this attempt, then the instruction and the request. A document is sent as text in a document tag; an image
// (PNG) larger than the API takes is left out with a note.
// </summary>
static List<BetaContentBlockParam> Content(JsonArray documents, JsonArray images, string instruction, string payload, int maxDocChars, JsonArray notes, out bool cached)
{
    var stable = new List<BetaContentBlockParam>();
    var volatileBlocks = new List<BetaContentBlockParam>();
    foreach (var doc in ReadCappedDocuments(documents, maxDocChars, notes))
    {
        var block = new BetaTextBlockParam { Text = "<document title=\"" + doc.Title.Replace("\"", "'", StringComparison.Ordinal) + "\">\n" + doc.Body + "\n</document>" };
        (doc.Stable ? stable : volatileBlocks).Add(block);
    }
    foreach (JsonNode? image in images)
    {
        string? file = image?["file"]?.GetValue<string>();
        if (file == null || !File.Exists(file))
        {
            continue;
        }
        byte[] bytes = File.ReadAllBytes(file);
        (int width, int height) = PngSize(bytes);
        if (bytes.Length > 3_700_000 || width > 7900 || height > 7900 || width == 0)
        {
            notes.Add("image left out (too large for the API or not a PNG): " + Path.GetFileName(file));
            continue;
        }
        List<BetaContentBlockParam> target = image?["stable"]?.GetValue<bool>() == true ? stable : volatileBlocks;
        target.Add(new BetaTextBlockParam { Text = "Image: " + (image?["title"]?.GetValue<string>() ?? Path.GetFileName(file)) });
        target.Add(new BetaImageBlockParam { Source = new BetaBase64ImageSource { Data = Convert.ToBase64String(bytes), MediaType = MediaType.ImagePng } });
    }
    cached = stable.Count > 0;
    if (cached)
    {
        // One hour: a report's next attempt starts after its conversion and Bold checks, often more than five minutes later.
        BetaCacheControlEphemeral cache = new() { Ttl = Ttl.Ttl1h };
        BetaContentBlockParam last = stable[^1];
        stable[^1] = last.TryPickText(out BetaTextBlockParam? text) ? new BetaTextBlockParam { Text = text!.Text, CacheControl = cache }
            : last.TryPickImage(out BetaImageBlockParam? picture) ? new BetaImageBlockParam { Source = picture!.Source, CacheControl = cache } : last;
    }
    return [.. stable, .. volatileBlocks, new BetaTextBlockParam { Text = instruction + "\n\n<request>\n" + payload + "\n</request>" }];
}

static (int width, int height) PngSize(byte[] bytes)
{
    if (bytes.Length < 24 || bytes[0] != 0x89 || bytes[1] != (byte)'P' || bytes[2] != (byte)'N' || bytes[3] != (byte)'G')
    {
        return (0, 0);
    }
    int Read(int at) => (bytes[at] << 24) | (bytes[at + 1] << 16) | (bytes[at + 2] << 8) | bytes[at + 3];
    return (Read(16), Read(20));
}

namespace BoldReports.Convertor.CrystalReportToSSRS.AiAssistant
{
/// <summary>One request, streamed (a long answer with searches can take many minutes), gathered into a reply.</summary>
sealed class Call(AnthropicClient client, string model, string system, bool cached, List<BetaContentBlockParam> content,
                  Dictionary<string, JsonElement> schema, Effort effort, long maxTokens)
{
    public async Task<Reply> Ask(bool webSearch)
    {
        var parameters = new MessageCreateParams
        {
            Model = model,
            MaxTokens = maxTokens,
            // With cached documents the breakpoint after them covers the system prompt too (and an hour-long entry
            // must come before any five-minute one); without them the system prompt is cached on its own.
            System = new List<BetaTextBlockParam> { cached ? new() { Text = system } : new() { Text = system, CacheControl = new BetaCacheControlEphemeral() } },
            Messages = [new BetaUserMessageParam { Content = content }],
            Tools = webSearch ? [new BetaWebSearchTool20260209 { MaxUses = 8 }] : null,
            OutputConfig = new BetaOutputConfig { Effort = effort, Format = new BetaJsonOutputFormat { Schema = schema } },
            // fallbacks "default": a request the model's safety classifiers decline is answered by the model Anthropic
            // recommends for that kind of refusal, in the same call, instead of ending with stop reason "refusal". A
            // model without fallbacks runs the request alone.
            Fallbacks = new Default(),
            Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
        };
        var reply = new Reply();
        var texts = new SortedDictionary<long, StringBuilder>();
        await foreach (BetaRawMessageStreamEvent e in client.Beta.Messages.CreateStreaming(parameters))
        {
            if (e.TryPickStart(out BetaRawMessageStartEvent? start))
            {
                reply.Model = (string)start!.Message.Model;
                reply.InputTokens = start.Message.Usage.InputTokens;
                reply.CacheRead = start.Message.Usage.CacheReadInputTokens ?? 0;
                reply.CacheWrite = start.Message.Usage.CacheCreationInputTokens ?? 0;
            }
            else if (e.TryPickContentBlockStart(out BetaRawContentBlockStartEvent? block))
            {
                if (block!.ContentBlock.TryPickBetaText(out _))
                {
                    texts[block.Index] = new StringBuilder();
                }
                else if (block.ContentBlock.TryPickBetaFallback(out BetaFallbackBlock? fallback))
                {
                    // The text before it is kept: the fallback model continues it.
                    reply.Model = (string)fallback!.To.Model;
                    reply.Fallbacks.Add((string)fallback.From.Model + " declined the request; " + reply.Model + " answered it (server-side fallback)");
                }
                else if (block.ContentBlock.TryPickBetaServerToolUse(out _))
                {
                    reply.Searches++;
                }
            }
            else if (e.TryPickContentBlockDelta(out BetaRawContentBlockDeltaEvent? delta))
            {
                if (delta!.Delta.TryPickText(out BetaTextDelta? text) && texts.TryGetValue(delta.Index, out StringBuilder? into))
                {
                    into.Append(text!.Text);
                }
            }
            else if (e.TryPickDelta(out BetaRawMessageDeltaEvent? message))
            {
                reply.StopReason = message!.Delta.StopReason is { } stop ? (string)stop : null;
                reply.RefusalCategory = message.Delta.StopDetails?.Category?.ToString();
                reply.OutputTokens = message.Usage.OutputTokens;
                // The final usage counts every round of a server tool loop.
                reply.InputTokens = Math.Max(reply.InputTokens, message.Usage.InputTokens ?? 0);
                reply.CacheRead = Math.Max(reply.CacheRead, message.Usage.CacheReadInputTokens ?? 0);
                reply.CacheWrite = Math.Max(reply.CacheWrite, message.Usage.CacheCreationInputTokens ?? 0);
            }
        }
        reply.Texts = texts.Values.Select(t => t.ToString()).ToList();
        return reply;
    }
}

sealed class Reply
{
    public string? Model, StopReason, RefusalCategory;
    public long InputTokens, OutputTokens, CacheRead, CacheWrite, Searches;
    public List<string> Texts = [];

    /// <summary>Where a server-side fallback answered instead of the requested model (for the notes).</summary>
    public List<string> Fallbacks = [];

    public string LastText => Texts.LastOrDefault(t => t.Trim().Length > 0) ?? string.Empty;

    /// <summary>Another reply's token counts added to this one's (a paused search asked again).</summary>
    public void Add(Reply earlier)
    {
        InputTokens += earlier.InputTokens;
        OutputTokens += earlier.OutputTokens;
        CacheRead += earlier.CacheRead;
        CacheWrite += earlier.CacheWrite;
        Searches += earlier.Searches;
        Fallbacks.InsertRange(0, earlier.Fallbacks);
    }

    /// <summary>The JSON answer: all text blocks together, else the last one (text before a search is not part of it).</summary>
    public JsonNode? Answer()
    {
        foreach (string candidate in new[] { string.Concat(Texts), LastText })
        {
            try
            {
                if (JsonNode.Parse(candidate) is JsonObject answer)
                {
                    return answer;
                }
            }
            catch (JsonException)
            {
                // Try the next candidate.
            }
        }
        return null;
    }
}
}
