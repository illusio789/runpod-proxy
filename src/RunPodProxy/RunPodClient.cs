using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RunPodProxy;

public sealed class RunPodException(string message, int status = 502) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>Submits jobs to a RunPod serverless endpoint and waits for the result.</summary>
public sealed class RunPodClient
{
    private readonly HttpClient _http;
    private readonly string _base;
    private readonly TimeSpan _timeout;
    private readonly TimeSpan _pollInterval;

    public RunPodClient(string apiKey, string endpointId, TimeSpan timeout,
        string baseUrl = "https://api.runpod.ai", HttpMessageHandler? handler = null, TimeSpan? pollInterval = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(120);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        _base = $"{baseUrl.TrimEnd('/')}/v2/{Uri.EscapeDataString(endpointId)}";
        _timeout = timeout;
        _pollInterval = pollInterval ?? TimeSpan.FromSeconds(2);
    }

    /// <summary>Runs a job and returns the first output item (the handler yields [{"encrypted": ...}]).</summary>
    public async Task<JsonNode> RunAsync(JsonObject input, Action<string> onStatus, CancellationToken ct)
    {
        var job = await SendAsync(HttpMethod.Post, "/runsync", new JsonObject { ["input"] = input.DeepClone() }, ct);
        var deadline = DateTime.UtcNow + _timeout;

        // /runsync returns early (IN_QUEUE / IN_PROGRESS) when the worker is cold; poll /status.
        while (true)
        {
            var status = job["status"]?.GetValue<string>() ?? "UNKNOWN";
            onStatus(status);
            switch (status)
            {
                case "COMPLETED":
                    var output = job["output"];
                    var first = output is JsonArray arr ? arr.FirstOrDefault() : output;
                    return first ?? throw new RunPodException("RunPod returned an empty output.");
                case "FAILED" or "CANCELLED" or "TIMED_OUT":
                    throw new RunPodException($"RunPod job {status}.");
                case "IN_QUEUE" or "IN_PROGRESS":
                    if (DateTime.UtcNow > deadline) throw new RunPodException("Timed out waiting for RunPod.", 504);
                    await Task.Delay(_pollInterval, ct);
                    var id = job["id"]?.GetValue<string>() ?? throw new RunPodException("RunPod response had no job id.");
                    job = await SendAsync(HttpMethod.Get, $"/status/{Uri.EscapeDataString(id)}", null, ct);
                    break;
                default:
                    throw new RunPodException($"Unexpected RunPod status '{status}'.");
            }
        }
    }

    private async Task<JsonObject> SendAsync(HttpMethod method, string path, JsonNode? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, _base + path);
        if (body is not null) req.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        using var res = await _http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
            throw new RunPodException($"RunPod returned HTTP {(int)res.StatusCode}.", res.StatusCode == System.Net.HttpStatusCode.Unauthorized ? 401 : 502);
        return JsonNode.Parse(text) as JsonObject ?? throw new RunPodException("RunPod returned a non-object response.");
    }
}
