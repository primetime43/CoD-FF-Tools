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

    [Theory]
    [InlineData("PS3")]
    [InlineData("Xbox 360")]
    [InlineData("PC")]
    [InlineData("Wii")]
    public void ChecksScriptReferencesAcrossProposedChanges(string platform)
    {
        var caller = Active with { Text = @"main() { maps\helper::helper(); }" };
        var project = new ScriptProject([caller, Other], GameVersion.WaW, platform);
        Assert.Throws<InvalidDataException>(() => project.Propose("", [new(1, "helper()", "renamed()")]));
        var reply = project.Propose("", [new(1, "helper()", "renamed()"), new(0, "helper()", "renamed()")]);
        Assert.Equal(2, reply.Updates.Count);
    }

    [Fact]
    public void WorkspaceChecksEachScriptsUtf8BudgetBeforeReturningABatch()
    {
        var fixedScript = Other with { Allocation = Other.Text.Length, Text = Other.Text + "\0\0" };
        var project = new ScriptProject([Active, fixedScript], GameVersion.WaW, "PC");
        var grow = new ScriptEdit(0, "= 1", "= 123");
        var error = Assert.Throws<InvalidDataException>(() => project.Propose("", [grow, new(1, "1", "é")]));
        Assert.Contains(Other.Name, error.Message);
        var reply = project.Propose("", [grow, new(1, "1", "2")]);
        Assert.Equal(2, reply.Updates.Count);
        Assert.Equal(fixedScript.Text.Replace("1", "2"), reply.Updates[1].Pending);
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

    [Theory]
    [InlineData(AssistantProvider.OpenAI)]
    [InlineData(AssistantProvider.Claude)]
    public async Task StreamsTextAndKeepsFollowUpsWithinScope(AssistantProvider provider)
    {
        bool claude = provider == AssistantProvider.Claude;
        var chat = new ScriptChat();
        var project = new ScriptProject([Active], GameVersion.WaW, "PS3");
        var selection = new ScriptProject([Active with { Start = Script.IndexOf("level", StringComparison.Ordinal), Length = 16 }],
            GameVersion.WaW, "PS3");
        var turn = ScriptChat.Resolve("question", "Found [[0:1]] and invalid [[2:8]]", selection, 1);
        Assert.Equal("Found maps/test.gsc:3 and invalid [[2:8]]", turn.Answer);
        Assert.Equal(3, Assert.Single(turn.Links).Line);
        chat.Add(turn);
        chat.Add(ScriptChat.Resolve("hidden prompt", "hidden answer", project, 1));
        var progress = new Deltas();
        using var http = new HttpClient(new MockProvider(async request =>
        {
            var json = await request.Content!.ReadFromJsonAsync<JsonElement>();
            Assert.True(json.GetProperty("stream").GetBoolean());
            Assert.DoesNotContain("hidden", json.ToString());
            var messages = json.GetProperty(claude ? "messages" : "input");
            Assert.EndsWith("question", messages[0].GetProperty("content").GetString());
            Assert.Equal(turn.Answer, messages[1].GetProperty("content").GetString());
            Assert.Equal(3, messages.GetArrayLength());
            object[] events = claude ?
            [
                new { type = "content_block_start", index = 0, content_block = new { type = "text", text = "" } },
                new { type = "content_block_delta", index = 0, delta = new { type = "text_delta", text = "One" } },
                new { type = "content_block_delta", index = 0, delta = new { type = "text_delta", text = " two" } },
                new { type = "content_block_stop", index = 0 },
                new { type = "message_delta", delta = new { stop_reason = "end_turn" } },
                new { type = "message_stop" }
            ] :
            [
                new { type = "response.output_text.delta", delta = "One" },
                new { type = "response.output_text.delta", delta = " two" },
                new { type = "response.completed", response = new { status = "completed", output = new[] {
                    new { type = "message", content = new[] { new { type = "output_text", text = "One two" } } } } } }
            ];
            return StreamResponse(events);
        }));
        var response = await new AssistantClient(provider, "test", http)
            .RunAsync("model", selection, "What next?", AssistantMode.Ask, default, chat.Turns, progress);
        Assert.Equal(["One", " two"], progress);
        Assert.Equal("One two", response.Message);
        chat.Clear();
        Assert.Empty(chat.Turns);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClaudeRequiresCompleteStreamBeforeEditing(bool complete)
    {
        string arguments = JsonSerializer.Serialize(new { message = "Done", edits = new[] { new { file = 0, before = "1", after = "3" } } });
        List<object> events =
        [
            new { type = "content_block_start", index = 0, content_block = new { type = "tool_use", id = "id", name = "propose_edits", input = new { } } },
            new { type = "content_block_delta", index = 0, delta = new { type = "input_json_delta", partial_json = arguments[..18] } },
            new { type = "content_block_delta", index = 0, delta = new { type = "input_json_delta", partial_json = arguments[18..] } },
            new { type = "content_block_stop", index = 0 },
            new { type = "message_delta", delta = new { stop_reason = "tool_use" } }
        ];
        if (complete) events.Add(new { type = "message_stop" });
        using var http = new HttpClient(new MockProvider(_ => Task.FromResult(StreamResponse(events))));
        var progress = new Deltas();
        var task = new AssistantClient(AssistantProvider.Claude, "test", http).RunAsync("model",
            new([Active], GameVersion.WaW, "PS3"), "Change score", AssistantMode.Automatic, default, progress: progress);
        if (complete) Assert.Equal(Script.Replace("1", "3"), Assert.Single((await task).Updates).Pending);
        else await Assert.ThrowsAsync<InvalidDataException>(() => task);
        Assert.Empty(progress);
    }

    [Fact]
    public async Task StopDuringStreamingDoesNotDispatchFinalToolCall()
    {
        using var stop = new CancellationTokenSource();
        using var http = new HttpClient(new MockProvider(_ => Task.FromResult(StreamResponse([
            new { type = "response.output_text.delta", delta = "Working" },
            new { type = "response.completed", response = new { status = "completed", output = new[]
            {
                new { type = "function_call", name = "propose_edits", call_id = "id",
                    arguments = JsonSerializer.Serialize(new { message = "Done", edits = new[] { new { file = 0, before = "1", after = "2" } } }) }
            } } }
        ]))));
        var client = new AssistantClient(AssistantProvider.OpenAI, "test", http);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.RunAsync("model",
            new([Active], GameVersion.WaW, "PS3"), "Edit", AssistantMode.Automatic, stop.Token, progress: new CancelOnText(stop)));
    }

    [Fact]
    public async Task ConversationSurvivesActiveScriptChangeButExcludesCompanionHistory()
    {
        var chat = new ScriptChat();
        var original = new ScriptProject([Active, Other], GameVersion.WaW, "PS3");
        var switched = new ScriptProject([Other, Active], GameVersion.WaW, "PS3");
        var companions = new ScriptProject([Active, Other with { ReadOnly = true }], GameVersion.WaW, "PS3");
        for (int i = 0; i < 30; i++) chat.Add(ScriptChat.Resolve($"prompt {i}", "Look at [[1:1]].", original, 2));
        chat.Add(ScriptChat.Resolve("private", "Read only [[1:1]]", companions, 1));
        Assert.Equal(24, chat.Turns.Count);
        Assert.True(chat.Turns.Last().Links.Single().Companion);
        using var http = new HttpClient(new MockProvider(async request =>
        {
            var messages = (await request.Content!.ReadFromJsonAsync<JsonElement>()).GetProperty("messages");
            Assert.Equal(13, messages.GetArrayLength());
            Assert.Contains("prompt 24", messages[0].GetProperty("content").GetString());
            Assert.DoesNotContain("private", messages.ToString());
            return Ok(new { stop_reason = "end_turn", content = new[] { new { type = "text", text = "Answer" } } });
        }));
        await new AssistantClient(AssistantProvider.Claude, "test", http)
            .RunAsync("model", switched, "Explain", AssistantMode.Ask, default, chat.Turns);
    }

    [Theory]
    [InlineData(AssistantProvider.Ollama, 11434)]
    [InlineData(AssistantProvider.LMStudio, 1234)]
    public async Task LocalProvidersDiscoverModelsAndStreamWithoutCredentials(AssistantProvider provider, int expectedPort)
    {
        using var http = new HttpClient(new MockProvider(async request =>
        {
            Assert.Equal("127.0.0.1", request.RequestUri!.Host);
            Assert.Equal(expectedPort, request.RequestUri.Port);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("x-api-key"));
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal("/v1/models", request.RequestUri.AbsolutePath);
                return Ok(new { data = new[] { new { id = "code:7b" } } });
            }
            Assert.Equal("/v1/responses", request.RequestUri.AbsolutePath);
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("code:7b", body.GetProperty("model").GetString());
            Assert.True(body.GetProperty("stream").GetBoolean());
            Assert.Empty(body.GetProperty("tools").EnumerateArray());
            Assert.False(body.TryGetProperty("include", out _));
            Assert.DoesNotContain("never-forward", body.ToString());
            return StreamResponse([
                new { type = "response.output_text.delta", delta = "Answer" },
                new { type = "response.completed", response = new { status = "completed", output = new[] {
                    new { type = "message", content = new[] { new { type = "output_text", text = "Answer" } } } } } }
            ]);
        }));
        var client = new AssistantClient(provider, http: http);
        var model = Assert.Single(await client.ListModelsAsync(default));
        var deltas = new Deltas();
        var reply = await new AssistantClient(provider, "never-forward", http).RunAsync(model,
            new([Active], GameVersion.CoD4, "PC"), "Explain", AssistantMode.Ask, default, progress: deltas);
        Assert.Equal("Answer", Assert.Single(deltas));
        Assert.Equal("Answer", reply.Message);
    }

    [Theory]
    [InlineData(AssistantProvider.Ollama)]
    [InlineData(AssistantProvider.LMStudio)]
    public async Task LocalToolsReadWorkspaceAndProposeCheckedEditsOnCustomPort(AssistantProvider provider)
    {
        int calls = 0;
        using var http = new HttpClient(new MockProvider(async request =>
        {
            Assert.Equal("http://127.0.0.1:16412/v1/responses", request.RequestUri!.AbsoluteUri);
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>();
            Assert.Contains("propose_edits", body.GetProperty("tools").ToString());
            if (calls++ == 0) return Tool(false, "read_script", new { file = 1, line = 1 });
            Assert.Contains("function_call_output", body.ToString());
            Assert.Contains("return 1", body.ToString());
            return Tool(false, "propose_edits", new { message = "Done", edits = new[] { new { file = 1, before = "1", after = "9" } } });
        }));
        var client = new AssistantClient(provider, http: http, localPort: 16412);
        var reply = await client.RunAsync("local", new([Active, Other], GameVersion.WaW, "PS3"),
            "Update helper", AssistantMode.Review, default);
        Assert.Equal(Other.Text.Replace("1", "9"), Assert.Single(reply.Updates).Pending);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task OllamaExcludesCloudTagsAndRejectsManualCloudIdsBeforeSending()
    {
        using var http = new HttpClient(new MockProvider(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            return Task.FromResult(Ok(new { data = new[] { new { id = "remote:cloud" }, new { id = "remote:20b-cloud" },
                new { id = "local:latest" } } }));
        }));
        var client = new AssistantClient(AssistantProvider.Ollama, http: http);
        Assert.Equal("local:latest", Assert.Single(await client.ListModelsAsync(default)));
        await Assert.ThrowsAsync<ArgumentException>(() => client.RunAsync("remote:CLOUD", new([Active], GameVersion.WaW, "PS3"),
            "Edit", AssistantMode.Review, default));
    }

    [Fact]
    public async Task LocalFailuresDoNotRetryOrFallBackToCloud()
    {
        int attempts = 0;
        using var http = new HttpClient(new MockProvider(request =>
        {
            attempts++;
            Assert.True(request.RequestUri!.IsLoopback);
            throw new HttpRequestException("server unavailable");
        }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            new AssistantClient(AssistantProvider.Ollama, http: http, localPort: 65536).ListModelsAsync(default));
        foreach (var provider in new[] { AssistantProvider.OpenAI, AssistantProvider.Claude })
            await Assert.ThrowsAsync<ArgumentException>(() => new AssistantClient(provider, http: http).ListModelsAsync(default));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new AssistantClient(AssistantProvider.LMStudio, http: http).ListModelsAsync(default));
        Assert.Contains("1234", error.Message);
        Assert.Equal(1, attempts);
    }

    private sealed class CancelOnText(CancellationTokenSource source) : IProgress<string>
    {
        public void Report(string value) => source.Cancel();
    }

    private sealed class Deltas : List<string>, IProgress<string>
    {
        public void Report(string value) => Add(value);
    }

    private static HttpResponseMessage StreamResponse(IEnumerable<object> events) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(string.Concat(events.Select(e => $"data: {JsonSerializer.Serialize(e)}\n\n")),
            System.Text.Encoding.UTF8, "text/event-stream")
    };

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
