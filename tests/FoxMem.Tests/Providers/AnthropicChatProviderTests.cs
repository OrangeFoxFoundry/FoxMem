using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FoxMem.Api;
using FoxMem.Core.Models;
using FoxMem.Providers;
using FoxMem.Tests.Integration;
using FoxMem.Web.Contracts;
using FoxMem.Web.Services;
using Microsoft.Extensions.Logging;

namespace FoxMem.Tests.Providers;

public sealed class AnthropicChatProviderTests : IDisposable
{
    private const string Key = "sk-ant-not-a-real-key-0123456789-0123456789";
    private const string Secret = "PROVIDER TEXT";
    private const string Start = """{"type":"message_start","message":{"id":"m","type":"message","role":"assistant","content":[],"model":"claude-opus-5-6","stop_reason":null,"stop_sequence":null,"usage":{"input_tokens":25,"cache_read_input_tokens":3,"cache_creation_input_tokens":2,"output_tokens":1}}}""";
    private const string Thinking = """{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":"","signature":""}}""";
    private const string Text = """{"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"Hello"}}""";
    private const string Stop = """{"type":"message_stop"}""";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "FoxMem.Tests", Guid.NewGuid().ToString("N"));
    private readonly StubNetwork _network = new();
    private readonly StubLogger _logger = new();
    private readonly OnlineAccess _access;
    private readonly OnlineSpending _spending;
    private readonly AnthropicChatProvider _provider;

    public AnthropicChatProviderTests()
    {
        _access = OnlineAccessTests.CreateWithoutEncryption(_folder);
        _access.SaveKey(OnlineProvider.Anthropic, Key);
        _spending = new OnlineSpending(_folder, TimeProvider.System);
        _provider = new AnthropicChatProvider(_network, _access, _spending, _logger);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    [Fact]
    public async Task SendsOnlyTheChatAndPassesOnTheReply()
    {
        _network.Reply = Events(Start, """{"type":"ping"}""", """{"type":"something_new","detail":1}""", Thinking, Text,
            End("end_turn"), Stop);

        var chunks = await ReadAsync(await ChatAsync("claude-opus-5-6",
            ("system", "Be brief"), ("user", "One"), ("assistant", " "), ("assistant", "Two"), ("user", "Three")));

        var (address, headers, body) = Assert.Single(_network.Requests);
        Assert.Equal("https://api.anthropic.com/v1/messages", address);
        Assert.Contains(Key, headers);
        var sent = JsonNode.Parse(body)!.AsObject();
        // Anything else, such as fallback models or sampling settings, would need a decision first.
        Assert.Equal(["cache_control", "max_tokens", "messages", "model", "output_config", "stream", "system"],
            sent.Select(p => p.Key).Order());
        Assert.Equal("claude-opus-5-6", sent["model"]!.GetValue<string>());
        Assert.Equal(25_000, sent["max_tokens"]!.GetValue<int>());
        Assert.Equal("Be brief", sent["system"]!.GetValue<string>());
        Assert.Equal("""{"effort":"medium"}""", sent["output_config"]!.ToJsonString());
        Assert.Equal(["user:One", "assistant:Two", "user:Three"],
            sent["messages"]!.AsArray().Select(m => $"{m!["role"]}:{m["content"]}"));

        Assert.Equal(3, chunks.Count);
        Assert.NotNull(chunks[0]["choices"]![0]!["delta"]!["reasoning_content"]);
        Assert.Equal("Hello", chunks[1]["choices"]![0]!["delta"]!["content"]!.GetValue<string>());
        Assert.Equal("stop", chunks[2]["choices"]![0]!["finish_reason"]!.GetValue<string>());
        // Cached tokens are charged too, so they count.
        Assert.Equal("""{"prompt_tokens":30,"completion_tokens":15,"completion_tokens_details":{"reasoning_tokens":4},"cost":0.00041060}""",
            chunks[2]["usage"]!.ToJsonString());
        Assert.Equal(0.0004106m, _spending.ThisMonth);
    }

    [Theory]
    [InlineData("max_tokens", "length")]
    [InlineData("model_context_window_exceeded", "length")]
    [InlineData("refusal", "content_filter")]
    [InlineData("something_new", "stop")]
    public async Task TranslatesWhyAReplyEnded(string reason, string expected)
    {
        _network.Reply = Events(Start, Text, End(reason), Stop);
        var chunks = await ReadAsync(await ChatAsync("claude-haiku-5-5", ("user", "Hi")));
        Assert.Equal(expected, chunks[^1]["choices"]![0]!["finish_reason"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(302, "rejected")]
    [InlineData(400, "spending limit")]
    [InlineData(401, "API key")]
    [InlineData(402, "billing")]
    [InlineData(403, "can't use this model")]
    [InlineData(404, "can't use this model")]
    [InlineData(413, "too long")]
    [InlineData(429, "limiting")]
    [InlineData(500, "problem at its end")]
    [InlineData(529, "very busy")]
    public async Task ExplainsErrorsWithoutRepeatingTheProvider(int status, string expected)
    {
        _network.Status = (HttpStatusCode)status;
        _network.Reply = $$$"""{"type":"error","error":{"type":"some_error","message":"{{{Secret}}} {{{Key}}}"}}""";
        using var response = await ChatAsync("claude-opus-5-6", ("user", "My private question"));
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        // A 401 from FoxMem would mean that its own key is wrong.
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Contains(expected, JsonNode.Parse(body)!["error"]!["message"]!.GetValue<string>());
        AssertPrivate(body);
        // Sending it again could be charged again.
        Assert.Single(_network.Requests);
    }

    [Fact]
    public async Task ExplainsTheMonthlySpendingCap()
    {
        _network.Status = HttpStatusCode.TooManyRequests;
        _network.Reply = """{"type":"error","error":{"type":"rate_limit_error","message":"x","details":{"error_code":"enforced_spend_limit_reached"}}}""";
        using var response = await ChatAsync("claude-opus-5-6", ("user", "Hi"));
        Assert.Contains("monthly spending cap",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReportsAnErrorInTheMiddleOfAReply()
    {
        _network.Reply = Events(Start, Text,
            $$$"""{"type":"error","error":{"type":"overloaded_error","message":"{{{Secret}}} {{{Key}}}"}}""");
        var chunks = await ReadAsync(await ChatAsync("claude-opus-5-6", ("user", "Hi")));
        Assert.Equal("Hello", chunks[0]["choices"]![0]!["delta"]!["content"]!.GetValue<string>());
        Assert.Equal("online_provider_error", chunks[^1]["error"]!["type"]!.GetValue<string>());
        AssertPrivate(chunks[^1].ToJsonString());
    }

    [Fact]
    public async Task DoesNotCallACutOffReplyFinished()
    {
        _network.Reply = Events(Start, Text);
        var chunks = await ReadAsync(await ChatAsync("claude-opus-5-6", ("user", "Hi")));
        Assert.DoesNotContain(chunks, c => c["choices"]?[0]?["finish_reason"] is not null);
    }

    [Fact]
    public async Task StoppingAReplyClosesTheConnection()
    {
        var upstream = new UnfinishedStream(Events(Start, Text));
        _network.Body = new StreamContent(upstream);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var response = await _provider.ChatAsync(CreateRequest("claude-opus-5-6", ("user", "Hi")), true, null, stop.Token);
        await using var stream = await response.Content.ReadAsStreamAsync(stop.Token);
        Assert.True(await stream.ReadAsync(new byte[1024], stop.Token) > 0);
        await stop.CancelAsync();
        await upstream.Closed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        // A stopped reply never reports its thinking, so it is charged the most it could have cost: the whole
        // prompt plus a reply at the token limit (10 prompt tokens and 25,000 output for Opus).
        Assert.True(SpinWait.SpinUntil(() => _spending.ThisMonth > 0, TimeSpan.FromSeconds(10)));
        Assert.Equal(0.50004m, _spending.ThisMonth);
    }

    [Theory]
    [InlineData("claude-opus-5-6", 100_000, 0.42)]
    [InlineData("claude-sonnet-5-6", 100_000, 0.21)]
    [InlineData("claude-fable-5-2", 100_000, 0.84)]
    [InlineData("claude-haiku-5-5", 100_000, 0.0105)]
    // Haiku costs five times as much once the prompt is longer than this.
    [InlineData("claude-haiku-5-5", 100_001, 0.0525005)]
    public async Task EstimatesWhatEachModelCosts(string model, int input, double expected)
    {
        _network.Reply = Events(
            $$$$$"""{"type":"message_start","message":{"id":"m","type":"message","role":"assistant","content":[],"model":"m","stop_reason":null,"stop_sequence":null,"usage":{"input_tokens":{{{{{input}}}}},"output_tokens":1}}}""",
            Text, """{"type":"message_delta","delta":{"stop_reason":"end_turn","stop_sequence":null},"usage":{"output_tokens":1000}}""", Stop);
        var chunks = await ReadAsync(await ChatAsync(model, ("user", "Hi")));
        Assert.Equal((decimal)expected, chunks[^1]["usage"]!["cost"]!.GetValue<decimal>());
    }

    [Fact]
    public async Task TheUserCanTurnOffReusingMessages()
    {
        _network.Reply = Events(Start, Text, End("end_turn"), Stop);
        using var response = await _provider.ChatAsync(CreateRequest("claude-opus-5-6", ("user", "Hi")), false, null,
            TestContext.Current.CancellationToken);
        Assert.DoesNotContain("cache_control", Assert.Single(_network.Requests).Body);
    }

    [Theory]
    [InlineData("claude-something-else", "user")]
    [InlineData("claude-opus-5-6", "tool")]
    [InlineData("claude-opus-5-6", "system")]
    public async Task SendsNothingItDoesNotUnderstand(string model, string role)
    {
        using var response = await ChatAsync(model, (role, "Hi"));
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Empty(_network.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SendsMemoriesAfterTheMessagesThatCanBeReused(bool reuse)
    {
        _network.Reply = Events(Start, Text, End("end_turn"), Stop);
        await ReadAsync(await _provider.ChatAsync(CreateRequest("claude-opus-5-6",
            ("system", "Be brief"), ("user", "One"), ("assistant", "Two"), ("user", "Three")), reuse, "Memories",
            TestContext.Current.CancellationToken));

        var sent = JsonNode.Parse(Assert.Single(_network.Requests).Body)!.AsObject();
        // Reuse for the whole request would store the memories too, and the next message would never match that.
        Assert.False(sent.ContainsKey("cache_control"));
        Assert.Equal("Be brief", sent["system"]!.GetValue<string>());
        var messages = sent["messages"]!.AsArray();
        Assert.Equal("One", messages[0]!["content"]!.GetValue<string>());
        var last = messages[2]!["content"]!.AsArray();
        Assert.Equal(["Three", "Memories"], last.Select(b => b!["text"]!.GetValue<string>()));
        Assert.Equal(reuse ? "ephemeral" : null, last[0]!["cache_control"]?["type"]!.GetValue<string>());
        Assert.Null(last[1]!["cache_control"]);
    }

    [Fact]
    public async Task RefusesToSendMemoriesWithoutAQuestion()
    {
        using var response = await _provider.ChatAsync(CreateRequest("claude-opus-5-6",
            ("user", "One"), ("assistant", "Two")), true, "Memories", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Empty(_network.Requests);
    }

    [Fact]
    public async Task ListsOnlyKnownModelsThatTheKeyCanUse()
    {
        _network.Reply = """{"data":[{"type":"model","id":"claude-haiku-5-5","display_name":"x","created_at":"2026-01-01T00:00:00Z"},{"type":"model","id":"claude-old","display_name":"x","created_at":"2025-01-01T00:00:00Z"},{"type":"model","id":"claude-opus-5-6","display_name":"x","created_at":"2026-01-01T00:00:00Z"}],"has_more":false,"first_id":"a","last_id":"b"}""";
        Assert.Equal([new("claude-opus-5-6", "Claude Opus 5.6", new(4, 20)),
            new("claude-haiku-5-5", "Claude Haiku 5.5", new(0.10m, 0.50m))],
            await _provider.GetModelsAsync(TestContext.Current.CancellationToken));

        _network.Status = HttpStatusCode.Unauthorized;
        _network.Reply = $$$"""{"type":"error","error":{"type":"authentication_error","message":"{{{Secret}}}"}}""";
        var error = await Assert.ThrowsAsync<HttpRequestException>(
            () => _provider.GetModelsAsync(TestContext.Current.CancellationToken));
        AssertPrivate(error.ToString());
    }

    [Theory]
    [InlineData("https://api.anthropic.com/v1/messages", true)]
    [InlineData("http://api.anthropic.com/v1/messages", false)]
    [InlineData("https://api.anthropic.com:8443/", false)]
    [InlineData("https://api.anthropic.com.example/", false)]
    [InlineData("https://api.anthropic.com@example.com/", false)]
    [InlineData("https://user@api.anthropic.com/", false)]
    [InlineData("http://127.0.0.1:8080/", false)]
    public async Task ConnectsOnlyToTheOfficialAddress(string address, bool allowed)
    {
        using var client = new HttpClient(new FixedAddressHandler("api.anthropic.com", _network));
        var send = client.GetAsync(new Uri(address), TestContext.Current.CancellationToken);
        if (allowed)
        {
            using var response = await send;
        }
        else
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => send);
        }

        Assert.Equal(allowed ? 1 : 0, _network.Requests.Count);
    }

    [Fact]
    public async Task TheChatPageCanReadAReplyThroughTheApi()
    {
        var ct = TestContext.Current.CancellationToken;
        _network.Reply = Events(Start, Thinking, Text, End("end_turn"), Stop);
        using var factory = new FoxMemApiFactory();
        using var client = OnlineChatTests.CreateClient(factory, _provider);
        // The web app's HttpClient carries the web key on every request; this stands in for that.
        client.DefaultRequestHeaders.Add("X-FoxMem-Web", FoxMemApiFactory.WebKey);
        var chunks = new List<ChatReplyChunk>();
        await foreach (var chunk in new ChatApiClient(client).StreamAsync("online:anthropic/claude-opus-5-6",
            "Claude Opus 5.6", [new ChatMessageDto(1, "user", "Hi", DateTimeOffset.UnixEpoch, false)], true, true, ct: ct))
        {
            chunks.Add(chunk);
        }

        Assert.Equal("Hello", string.Concat(chunks.Select(c => c.Text)));
        Assert.Contains(chunks, c => c.IsThinking);
        Assert.Contains(new TokenUseDto(30, 15, 4, 0.0004106m), chunks.Select(c => c.Tokens));

        _network.Status = HttpStatusCode.PaymentRequired;
        _network.Reply = "{}";
        var error = await Assert.ThrowsAsync<ChatReplyException>(async () =>
        {
            await foreach (var _ in new ChatApiClient(client).StreamAsync("online:anthropic/claude-opus-5-6",
                "Claude Opus 5.6", [new ChatMessageDto(1, "user", "Hi", DateTimeOffset.UnixEpoch, false)], true, true, ct: ct))
            {
            }
        });
        Assert.Contains("billing", error.Message);
    }

    private void AssertPrivate(string text)
    {
        foreach (var output in _logger.Lines.Append(text))
        {
            Assert.DoesNotContain(Secret, output);
            Assert.DoesNotContain(Key, output);
            Assert.DoesNotContain("My private question", output);
        }

        Assert.NotEmpty(_logger.Lines);
    }

    private Task<HttpResponseMessage> ChatAsync(string model, params (string Role, string Content)[] messages) =>
        _provider.ChatAsync(CreateRequest(model, messages), true, null, TestContext.Current.CancellationToken);

    private static JsonObject CreateRequest(string model, params (string Role, string Content)[] messages) => new()
    {
        ["model"] = model,
        ["max_tokens"] = 8192,
        ["stream"] = true,
        ["messages"] = new JsonArray([.. messages.Select(m =>
            new JsonObject { ["role"] = m.Role, ["content"] = m.Content })])
    };

    private static async Task<List<JsonNode>> ReadAsync(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
            var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            return text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
                .Select(line => JsonNode.Parse(line["data: ".Length..])!).ToList();
        }
    }

    private static string End(string reason) =>
        $$$$"""{"type":"message_delta","delta":{"stop_reason":"{{{{reason}}}}","stop_sequence":null},"usage":{"output_tokens":15,"output_tokens_details":{"thinking_tokens":4}}}""";

    private static string Events(params string[] events) => string.Concat(events.Select(data =>
        $"event: {JsonNode.Parse(data)!["type"]}\ndata: {data}\n\n"));

    private sealed class StubNetwork : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string Reply { get; set; } = "";
        public HttpContent? Body { get; set; }
        public List<(string Address, string Headers, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request.RequestUri!.ToString(), request.Headers.ToString(),
                request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
            return new HttpResponseMessage(Status)
            {
                Content = Body ?? new StringContent(Reply, Encoding.UTF8,
                    Reply.StartsWith('{') ? "application/json" : "text/event-stream")
            };
        }
    }

    /// <summary>Sends its text, then waits for more until it is closed.</summary>
    private sealed class UnfinishedStream(string text) : MemoryStream(Encoding.UTF8.GetBytes(text))
    {
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Closed => _closed.Task;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = await base.ReadAsync(buffer, cancellationToken);
            if (count == 0)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return count;
        }

        protected override void Dispose(bool disposing)
        {
            _closed.TrySetResult();
            base.Dispose(disposing);
        }
    }

    private sealed class StubLogger : ILogger<AnthropicChatProvider>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Lines.Add(formatter(state, exception) + exception);
    }
}
