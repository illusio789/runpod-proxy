using System.Text.Json.Nodes;
using RunPodProxy;

namespace RunPodProxy.Tests;

public class PayloadTests
{
    private static JsonObject Obj(string json) => (JsonObject)JsonNode.Parse(json)!;

    [Fact]
    public void Messages_are_used_and_win_over_prompt()
    {
        var p = Payload.Build(Obj("""{"messages":[{"role":"user","content":"a"}],"prompt":"b"}"""))!;
        Assert.NotNull(p["messages"]);
        Assert.Null(p["prompt"]);
    }

    [Fact]
    public void Prompt_string_is_accepted() =>
        Assert.Equal("hi", Payload.Build(Obj("""{"prompt":"hi"}"""))!["prompt"]!.GetValue<string>());

    [Fact]
    public void Prompt_array_uses_first_string() =>
        Assert.Equal("hi", Payload.Build(Obj("""{"prompt":["hi","x"]}"""))!["prompt"]!.GetValue<string>());

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"messages":[]}""")]
    [InlineData("""{"prompt":[1,2,3]}""")]
    [InlineData("""{"prompt":5}""")]
    public void Unusable_bodies_return_null(string json) => Assert.Null(Payload.Build(Obj(json)));

    [Fact]
    public void Response_format_is_carried_into_the_secret() =>
        Assert.NotNull(Payload.Build(Obj("""{"prompt":"x","response_format":{"type":"json_object"}}"""))!["response_format"]);

    [Fact]
    public void Describe_reports_sizes_not_content()
    {
        var d = Payload.Describe(Payload.Build(Obj("""{"prompt":"secret text"}"""))!);
        Assert.Equal("prompt, 11 chars", d);
    }

    [Theory]
    [InlineData("""
        "\nUser:"
        """, "Hello\nUser: hi", "Hello")]
    [InlineData("""["B","A"]""", "xxAyyBzz", "xx")]
    [InlineData("null", "unchanged", "unchanged")]
    [InlineData("""["nomatch",""]""", "unchanged", "unchanged")]
    public void Stop_sequences_truncate_at_the_earliest_match(string stopJson, string text, string expected) =>
        Assert.Equal(expected, Payload.ApplyStop(text, JsonNode.Parse(stopJson)));
}
