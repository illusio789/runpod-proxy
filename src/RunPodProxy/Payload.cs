using System.Text.Json.Nodes;

namespace RunPodProxy;

/// <summary>Maps OpenAI chat/text request bodies to the handler's encrypted payload.</summary>
public static class Payload
{
    /// <summary>Builds the secret payload ({messages} or {prompt}, plus response_format) or null if neither is usable.</summary>
    public static JsonObject? Build(JsonObject body)
    {
        var secret = new JsonObject();
        if (body["messages"] is JsonArray { Count: > 0 } messages)
            secret["messages"] = messages.DeepClone();
        else if (PromptText(body["prompt"]) is { } prompt)
            secret["prompt"] = prompt;
        else
            return null;

        if (body["response_format"] is { } rf) secret["response_format"] = rf.DeepClone();
        return secret;
    }

    /// <summary>A prompt may be a string or an array whose first element is a string; token arrays are unsupported.</summary>
    private static string? PromptText(JsonNode? node) => node switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonArray { Count: > 0 } a when a[0] is JsonValue v && v.TryGetValue<string>(out var s) => s,
        _ => null,
    };

    /// <summary>Size summary for the console; never includes content.</summary>
    public static string Describe(JsonObject secret) =>
        secret["messages"] is JsonArray m
            ? $"{m.Count} message(s), {m.Sum(x => x?["content"]?.ToString().Length ?? 0)} chars"
            : $"prompt, {secret["prompt"]!.GetValue<string>().Length} chars";

    /// <summary>Cuts the text at the earliest stop sequence (string or array of strings), if any.</summary>
    public static string ApplyStop(string text, JsonNode? stop)
    {
        var stops = stop switch
        {
            JsonValue v when v.TryGetValue<string>(out var s) => [s],
            JsonArray a => a.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).ToList(),
            _ => new List<string?>(),
        };
        var cut = text.Length;
        foreach (var s in stops)
            if (!string.IsNullOrEmpty(s) && text.IndexOf(s, StringComparison.Ordinal) is var i and >= 0 && i < cut) cut = i;
        return text[..cut];
    }
}
