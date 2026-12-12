using System.Net;
using System.Text.Json.Nodes;
using RunPodProxy;

namespace RunPodProxy.Tests;

public class RunPodClientTests
{
    private sealed class FakeHandler(params (HttpStatusCode Code, string Body)[] responses) : HttpMessageHandler
    {
        private int _i;
        public List<(HttpMethod Method, string Url, string Body, string? Auth)> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Requests.Add((req.Method, req.RequestUri!.ToString(),
                req.Content is null ? "" : await req.Content.ReadAsStringAsync(ct),
                req.Headers.Authorization?.ToString()));
            var (code, body) = responses[Math.Min(_i++, responses.Length - 1)];
            return new HttpResponseMessage(code) { Content = new StringContent(body) };
        }
    }

    private static RunPodClient Client(FakeHandler h, int timeoutSeconds = 30) =>
        new("key123", "ep1", TimeSpan.FromSeconds(timeoutSeconds), "https://rp.test", h, TimeSpan.FromMilliseconds(1));

    private static readonly JsonObject Input = new() { ["encrypted"] = "tok" };

    [Fact]
    public async Task Completed_returns_first_output_item_and_sends_auth_and_input()
    {
        var h = new FakeHandler((HttpStatusCode.OK, """{"status":"COMPLETED","output":[{"encrypted":"abc"}]}"""));
        var result = await Client(h).RunAsync(Input, _ => { }, default);

        Assert.Equal("abc", result["encrypted"]!.GetValue<string>());
        var req = Assert.Single(h.Requests);
        Assert.Equal("https://rp.test/v2/ep1/runsync", req.Url);
        Assert.Equal("Bearer key123", req.Auth);
        Assert.Equal("tok", JsonNode.Parse(req.Body)!["input"]!["encrypted"]!.GetValue<string>());
    }

    [Fact]
    public async Task Object_output_is_accepted()
    {
        var h = new FakeHandler((HttpStatusCode.OK, """{"status":"COMPLETED","output":{"encrypted":"abc"}}"""));
        Assert.Equal("abc", (await Client(h).RunAsync(Input, _ => { }, default))["encrypted"]!.GetValue<string>());
    }

    [Fact]
    public async Task Polls_status_until_completed_and_reports_each_status()
    {
        var h = new FakeHandler(
            (HttpStatusCode.OK, """{"id":"job9","status":"IN_QUEUE"}"""),
            (HttpStatusCode.OK, """{"id":"job9","status":"IN_PROGRESS"}"""),
            (HttpStatusCode.OK, """{"id":"job9","status":"COMPLETED","output":[{"encrypted":"done"}]}"""));
        var seen = new List<string>();

        var result = await Client(h).RunAsync(Input, seen.Add, default);

        Assert.Equal("done", result["encrypted"]!.GetValue<string>());
        Assert.Equal(["IN_QUEUE", "IN_PROGRESS", "COMPLETED"], seen);
        Assert.Equal(HttpMethod.Get, h.Requests[1].Method);
        Assert.Equal("https://rp.test/v2/ep1/status/job9", h.Requests[1].Url);
    }

    [Theory]
    [InlineData("FAILED")]
    [InlineData("CANCELLED")]
    [InlineData("TIMED_OUT")]
    public async Task Terminal_failure_statuses_throw_502(string status)
    {
        var h = new FakeHandler((HttpStatusCode.OK, $$"""{"status":"{{status}}"}"""));
        var e = await Assert.ThrowsAsync<RunPodException>(() => Client(h).RunAsync(Input, _ => { }, default));
        Assert.Equal(502, e.Status);
    }

    [Fact]
    public async Task Http_401_maps_to_401_and_does_not_leak_body()
    {
        var h = new FakeHandler((HttpStatusCode.Unauthorized, "secret-body"));
        var e = await Assert.ThrowsAsync<RunPodException>(() => Client(h).RunAsync(Input, _ => { }, default));
        Assert.Equal(401, e.Status);
        Assert.DoesNotContain("secret-body", e.Message);
    }

    [Fact]
    public async Task Other_http_errors_map_to_502()
    {
        var h = new FakeHandler((HttpStatusCode.InternalServerError, "x"));
        var e = await Assert.ThrowsAsync<RunPodException>(() => Client(h).RunAsync(Input, _ => { }, default));
        Assert.Equal(502, e.Status);
    }

    [Fact]
    public async Task Gives_up_with_504_when_job_never_finishes()
    {
        var h = new FakeHandler((HttpStatusCode.OK, """{"id":"j","status":"IN_QUEUE"}"""));
        var e = await Assert.ThrowsAsync<RunPodException>(() => Client(h, timeoutSeconds: 0).RunAsync(Input, _ => { }, default));
        Assert.Equal(504, e.Status);
    }

    [Fact]
    public async Task Unknown_status_throws()
    {
        var h = new FakeHandler((HttpStatusCode.OK, """{"status":"WEIRD"}"""));
        await Assert.ThrowsAsync<RunPodException>(() => Client(h).RunAsync(Input, _ => { }, default));
    }
}
