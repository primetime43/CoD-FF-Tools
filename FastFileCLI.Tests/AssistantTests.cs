using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FastFileLib;
using FastFileLib.AI;
using Xunit;

namespace FastFileCLI.Tests;

public sealed class AssistantTests
{
    private const string Script = "main()\r\n{\r\n    level.score = 1;\r\n}\r\n";
    private static readonly ScriptSource Active = new("maps/test.gsc", Script);
    private static readonly ScriptSource Other = new("maps/helper.gsc", "helper() { return 1; }");

    [Fact]
    public void MultipleFilesUseOriginalOffsetsAndPreserveNewlinesAndPadding()
    {
        var project = new ScriptProject([Active with { Text = Script + "\0\0" }, Other], GameVersion.WaW, "PS3");
        var reply = project.Propose("Changed", [new(0, "main()\n{", "main()\n{\n    // test"),
            new(0, "= 1", "= 23"), new(1, "return 1", "return 2")]);
        Assert.Equal(2, reply.Updates.Count);
        Assert.Equal("main()\r\n{\r\n    // test\r\n    level.score = 23;\r\n}\r\n\0\0", reply.Updates[0].Pending);
        Assert.Equal("helper() { return 2; }", reply.Updates[1].Pending);
    }

    [Fact]
    public void ChecksScriptReferencesAcrossProposedChanges()
    {
        var caller = Active with { Text = @"main() { maps\helper::helper(); }" };
        var project = new ScriptProject([caller, Other], GameVersion.WaW, "PS3");
        Assert.Throws<InvalidDataException>(() => project.Propose("", [new(1, "helper()", "renamed()")]));
        var reply = project.Propose("", [new(1, "helper()", "renamed()"), new(0, "helper()", "renamed()")]);
        Assert.Equal(2, reply.Updates.Count);
    }

    [Theory]
    [InlineData(GameVersion.CoD4, "PC")]
    [InlineData(GameVersion.MW2, "Xbox 360")]
    [InlineData(GameVersion.WaW, "Wii")]
    public async Task UsesDetectedTargetAndRestrictsWorkspaceToCurrentScript(GameVersion game, string platform)
    {
        var project = new ScriptProject([Active, Other with { ReadOnly = true }], game, platform);
        Assert.Throws<InvalidDataException>(() => project.Propose("", [new(1, "1", "3")]));
        using var http = new HttpClient(new MockProvider(async request =>
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>();
            string instructions = body.GetProperty("instructions").GetString()!;
            Assert.Contains($"{game} on {platform}", instructions);
            Assert.DoesNotContain("PS3", instructions);
            return Tool(false, "propose_edits", new { message = "Ready", edits = new[] { new { file = 0, before = "1", after = "2" } } });
        }));
        var reply = await new AssistantClient(AssistantProvider.OpenAI, "secret-key", http)
            .RunAsync("model", project, "Set score", AssistantMode.Review, default);
        Assert.Equal(Script.Replace("1", "2"), Assert.Single(reply.Updates).Pending);
        Assert.Equal(game != GameVersion.WaW, reply.Diagnostics.Any());
    }

    [Fact]
    public async Task ReadOnlyGamesNeverOfferEdits()
    {
        var project = new ScriptProject([Active], GameVersion.Ghosts, "PS3");
        Assert.Throws<InvalidDataException>(() => project.Propose("", [new(0, "1", "2")]));
        using var http = new HttpClient(new MockProvider(async request =>
        {
            Assert.DoesNotContain("propose_edits", await request.Content!.ReadAsStringAsync());
            return Ok(new { stop_reason = "end_turn", content = new[] { new { type = "text", text = "Answer" } } });
        }));
        var reply = await new AssistantClient(AssistantProvider.Claude, "secret-key", http)
            .RunAsync("model", project, "Explain", AssistantMode.Automatic, default);
        Assert.Empty(reply.Updates);
        Assert.Equal("Answer", reply.Message);
    }

    [Fact]
    public void RejectsInvalidBatches()
    {
        var project = new ScriptProject([Active, Other with { ReadOnly = true }], GameVersion.WaW, "PS3");
        void Reject(params ScriptEdit[] edits) => Assert.Throws<InvalidDataException>(() => project.Propose("", edits));
        Reject(new ScriptEdit(2, "1", "2"));
        Reject(new ScriptEdit(0, "1", "2"), new ScriptEdit(1, "1", "2"));
        Reject(new ScriptEdit(0, "level.score = 1", "x"), new ScriptEdit(0, "1", "2"));
        Reject(new ScriptEdit(0, "e", "2"));
        Reject(new ScriptEdit(0, "stale", "2"));
        Reject(new ScriptEdit(0, "1", "2\0"));
        Reject(new ScriptEdit(0, "}", ""));
        Reject(new ScriptEdit(0, "1", "1"));
        var fixedSize = new ScriptProject([Active with { Allocation = Script.Length }], GameVersion.WaW, "PS3");
        Assert.Throws<InvalidDataException>(() => fixedSize.Propose("", [new(0, "1", "22")]));
        Assert.Throws<ArgumentException>(() => new ScriptProject([new("image.png", Script)], GameVersion.WaW, "PS3"));
    }

    [Theory]
    [InlineData(AssistantProvider.OpenAI)]
    [InlineData(AssistantProvider.Claude)]
    public async Task ScopeLimitsInitialRequestSearchReadAndEdits(AssistantProvider provider)
    {
        bool claude = provider == AssistantProvider.Claude;
        string text = Script + "// private_suffix";
        var project = new ScriptProject([Active with { Text = text, Start = Script.IndexOf("level", StringComparison.Ordinal), Length = 16 }], GameVersion.WaW, "PS3");
        Assert.Throws<InvalidDataException>(() => project.Propose("", [new(0, "main", "other")]));
        int step = 0;
        using var http = new HttpClient(new MockProvider(async request =>
        {
            CheckRequest(request, provider, claude ? "messages" : "responses");
            string json = await request.Content!.ReadAsStringAsync();
            Assert.DoesNotContain("secret-key", json);
            Assert.DoesNotContain("private_suffix", json);
            Assert.DoesNotContain("main()", json);
            Assert.Contains("level.score", json);
            Assert.Contains("propose_edits", json);
            if (step > 0) Assert.Contains(claude ? "tool_result" : "function_call_output", json);
            return step++ switch
            {
                0 => Tool(claude, "search_scripts", new { query = "level" }),
                1 => Tool(claude, "read_script", new { file = 0, line = 1 }),
                _ => Tool(claude, "propose_edits", new { message = "Done", edits = new[] { new { file = 0, before = "1", after = "5" } } })
            };
        }));
        var reply = await new AssistantClient(provider, "secret-key", http).RunAsync("model", project, "Set score",
            AssistantMode.Review, default);
        Assert.Equal(3, step);
        Assert.Equal(text.Replace("1", "5"), Assert.Single(reply.Updates).Pending);
    }

    [Theory]
    [InlineData(AssistantProvider.OpenAI)]
    [InlineData(AssistantProvider.Claude)]
    public async Task AskOnlyRejectsUnexpectedEdits(AssistantProvider provider)
    {
        using var http = new HttpClient(new MockProvider(async request =>
        {
            Assert.DoesNotContain("propose_edits", await request.Content!.ReadAsStringAsync());
            return Tool(provider == AssistantProvider.Claude, "propose_edits", new { });
        }));
        var client = new AssistantClient(provider, "secret-key", http);
        await Assert.ThrowsAsync<InvalidDataException>(() => client.RunAsync("model", new([Active], GameVersion.WaW, "PS3"), "Explain", AssistantMode.Ask, default));
    }

    [Theory]
    [InlineData(AssistantProvider.OpenAI)]
    [InlineData(AssistantProvider.Claude)]
    public async Task KeyTestListsModelsWithoutSendingScriptData(AssistantProvider provider)
    {
        using var http = new HttpClient(new MockProvider(request =>
        {
            CheckRequest(request, provider, "models");
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            return Task.FromResult(Ok(new { data = new[] { new { id = "example" } } }));
        }));
        var client = new AssistantClient(provider, "secret-key", http);
        Assert.Equal("example", Assert.Single(await client.ListModelsAsync(default)));
    }

    [Fact]
    public async Task RejectsIncompleteAndCancelledRequestsAndHidesErrorBodies()
    {
        int calls = 0;
        using var http = new HttpClient(new MockProvider(_ => Task.FromResult(calls++ == 0
            ? Ok(new { status = "incomplete" })
            : new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("private") })));
        var client = new AssistantClient(AssistantProvider.OpenAI, "secret-key", http);
        Task Run(CancellationToken token) => client.RunAsync("model", new([Active], GameVersion.WaW, "PS3"), "Edit", AssistantMode.Automatic, token);
        await Assert.ThrowsAsync<InvalidDataException>(() => Run(default));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Run(default));
        Assert.DoesNotContain("private", error.Message);
        Assert.DoesNotContain("secret-key", error.Message);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(new(true)));
        Assert.Equal(2, calls);
    }

    private static void CheckRequest(HttpRequestMessage request, AssistantProvider provider, string endpoint)
    {
        bool claude = provider == AssistantProvider.Claude;
        Assert.Equal("https", request.RequestUri!.Scheme);
        Assert.Equal(claude ? "api.anthropic.com" : "api.openai.com", request.RequestUri.Host);
        Assert.Equal("/v1/" + endpoint, request.RequestUri.AbsolutePath);
        if (claude)
        {
            Assert.Null(request.Headers.Authorization);
            Assert.Equal("secret-key", request.Headers.GetValues("x-api-key").Single());
            Assert.True(request.Headers.Contains("anthropic-version"));
        }
        else
        {
            Assert.Equal("Bearer secret-key", request.Headers.Authorization!.ToString());
            Assert.False(request.Headers.Contains("x-api-key"));
        }
    }

    private static HttpResponseMessage Tool(bool claude, string name, object input) => claude
        ? Ok(new { stop_reason = "tool_use", content = new[] { new { type = "tool_use", id = name, name, input } } })
        : Ok(new { status = "completed", output = new[] { new { type = "function_call", call_id = name, name, arguments = JsonSerializer.Serialize(input) } } });

    private static HttpResponseMessage Ok(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };

    private sealed class MockProvider(Func<HttpRequestMessage, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => reply(request);
    }
}
