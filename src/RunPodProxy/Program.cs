using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using RunPodProxy;

// Local OpenAI-compatible proxy: plaintext in from the local tool, Fernet-encrypted to RunPod,
// decrypted on the way back. Configure with environment variables:
//   RUNPOD_API_KEY, RUNPOD_ENDPOINT_ID, PAYLOAD_KEY (same value as the endpoint secret),
//   PROXY_PORT (default 8080), PROXY_HOST (default 127.0.0.1), RUNPOD_TIMEOUT_SECONDS (default 600), MODEL_NAME (reported by /v1/models)

static string Need(string name) =>
    Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : throw new InvalidOperationException($"Missing environment variable {name}.");

Fernet fernet;
RunPodClient runpod;
int port = int.TryParse(Environment.GetEnvironmentVariable("PROXY_PORT"), out var p) ? p : 8080;
var model = Environment.GetEnvironmentVariable("MODEL_NAME") ?? "mistralai/Mistral-7B-Instruct-v0.3";
try
{
    fernet = new Fernet(Need("PAYLOAD_KEY"));
    var timeout = int.TryParse(Environment.GetEnvironmentVariable("RUNPOD_TIMEOUT_SECONDS"), out var t) ? t : 600;
    runpod = new RunPodClient(Need("RUNPOD_API_KEY"), Need("RUNPOD_ENDPOINT_ID"), TimeSpan.FromSeconds(timeout),
        Environment.GetEnvironmentVariable("RUNPOD_BASE_URL") ?? "https://api.runpod.ai");
}
catch (Exception e) when (e is InvalidOperationException or FormatException)
{
    Console.Error.WriteLine($"Configuration error: {e.Message}");
    return 1;
}

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders(); // we print our own activity lines
// Loopback only by default; set PROXY_HOST=0.0.0.0 if the client runs in Docker/another machine.
var host = Environment.GetEnvironmentVariable("PROXY_HOST") ?? "127.0.0.1";
builder.WebHost.UseUrls($"http://{host}:{port}");
var app = builder.Build();

var counter = 0;
void Log(int id, string msg) =>
    Console.WriteLine($"{DateTime.Now:HH:mm:ss} #{id,-4} {msg}");

// Log every request that isn't handled (and logged) by the chat endpoint, so a wrong URL/path is visible.
app.Use(async (ctx, next) =>
{
    await next();
    if (ctx.Request.Path != "/v1/chat/completions")
        Console.WriteLine($"{DateTime.Now:HH:mm:ss} HTTP  {ctx.Request.Method} {ctx.Request.Path} -> {ctx.Response.StatusCode}" +
            (ctx.Response.StatusCode == 404 ? "  (not supported; only /v1/chat/completions and /v1/models)" : ""));
});

app.MapGet("/v1/models", () => Results.Json(new
{
    @object = "list",
    data = new[] { new { id = model, @object = "model", owned_by = "runpod" } }
}));

app.MapPost("/v1/chat/completions", async (HttpRequest req, CancellationToken ct) =>
{
    var id = Interlocked.Increment(ref counter);
    var sw = Stopwatch.StartNew();
    JsonObject? body;
    try { body = await JsonNode.ParseAsync(req.Body, cancellationToken: ct) as JsonObject; }
    catch (JsonException) { body = null; }
    if (body?["messages"] is not JsonArray messages)
    {
        Log(id, "REJECTED  invalid request body (no messages)");
        return Error(400, "Request body must be JSON with a 'messages' array.");
    }

    var stream = body["stream"]?.GetValue<bool>() ?? false;
    var chars = messages.Sum(m => m?["content"]?.ToString().Length ?? 0);
    Log(id, $"-> RunPod  {messages.Count} message(s), {chars} chars{(stream ? ", stream (sent as one chunk)" : "")}");

    try
    {
        // Only the prompt content is encrypted; the handler reads the sampling knobs in plaintext.
        var secret = new JsonObject { ["messages"] = messages.DeepClone() };
        if (body["response_format"] is { } rf) secret["response_format"] = rf.DeepClone();

        var input = new JsonObject { ["encrypted"] = fernet.Encrypt(secret.ToJsonString()) };
        if ((body["max_completion_tokens"] ?? body["max_tokens"]) is { } mt) input["max_tokens"] = mt.DeepClone();
        if (body["temperature"] is { } temp) input["temperature"] = temp.DeepClone();
        if (body["top_p"] is { } tp) input["top_p"] = tp.DeepClone();

        var last = "";
        var output = await runpod.RunAsync(input, s =>
        {
            if (s != last) { last = s; Log(id, $".. RunPod  status {s}"); }
        }, ct);

        if (output["encrypted"]?.GetValue<string>() is not { } token)
        {
            // The handler returns {"error": ...} for failures; the message is generic by design.
            Log(id, $"!! RunPod  error: {output["error"] ?? "unexpected output"} ({sw.Elapsed.TotalSeconds:F1}s)");
            return Error(502, "The RunPod handler reported an error.");
        }

        var text = fernet.Decrypt(token);
        Log(id, $"<- done    {text.Length} chars in {sw.Elapsed.TotalSeconds:F1}s");
        return stream ? StreamResult(model, text) : Results.Json(Completion(model, text));
    }
    catch (RunPodException e)
    {
        Log(id, $"!! failed   {e.Message} ({sw.Elapsed.TotalSeconds:F1}s)");
        return Error(e.Status, e.Message);
    }
    catch (System.Security.Cryptography.CryptographicException)
    {
        Log(id, "!! failed   could not decrypt response (is PAYLOAD_KEY the same as the endpoint's?)");
        return Error(502, "Could not decrypt the response.");
    }
    catch (HttpRequestException e)
    {
        Log(id, $"!! failed   network error: {e.GetType().Name}");
        return Error(502, "Could not reach RunPod.");
    }
    catch (OperationCanceledException)
    {
        Log(id, "!! cancelled by client");
        return Results.StatusCode(499);
    }
});

app.Lifetime.ApplicationStarted.Register(() =>
{
    Console.WriteLine($"RunPod encrypting proxy listening on http://{host}:{port}/v1  (model: {model})");
    Console.WriteLine("Point your tool's OpenAI base URL at it (any API key). Activity is shown below; Ctrl+C to quit.");
    Console.WriteLine();
});

app.Run();
return 0;

static IResult Error(int status, string message) =>
    Results.Json(new { error = new { message, type = "proxy_error" } }, statusCode: status);

static object Completion(string model, string text) => new
{
    id = $"chatcmpl-{Guid.NewGuid():N}",
    @object = "chat.completion",
    created = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
    model,
    choices = new[] { new { index = 0, message = new { role = "assistant", content = text }, finish_reason = "stop" } },
    usage = new { prompt_tokens = 0, completion_tokens = 0, total_tokens = 0 } // not available via the encrypted route
};

// The encrypted route returns the full text at once, so "streaming" is a single delta chunk.
static IResult StreamResult(string model, string text)
{
    var id = $"chatcmpl-{Guid.NewGuid():N}";
    var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    string Chunk(object delta, string? finish) => "data: " + JsonSerializer.Serialize(new
    {
        id, @object = "chat.completion.chunk", created, model,
        choices = new[] { new { index = 0, delta, finish_reason = finish } }
    }) + "\n\n";
    var sse = Chunk(new { role = "assistant", content = text }, null) + Chunk(new { }, "stop") + "data: [DONE]\n\n";
    return Results.Text(sse, "text/event-stream");
}
