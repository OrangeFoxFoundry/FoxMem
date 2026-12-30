using System.Net;
using System.Text.Json.Nodes;
using FoxMem.Api;
using FoxMem.Core.Models;
using FoxMem.Providers;
using FoxMem.Tests.Integration;
using FoxMem.Web.Contracts;
using FoxMem.Web.Services;
using static FoxMem.Tests.Providers.OnlineStubs;

namespace FoxMem.Tests.Providers;

public sealed class OpenAiChatProviderTests : IDisposable
{
    private const string Key = "sk-proj-not-a-real-key-0123456789-0123456789";
    private const string Secret = "PROVIDER TEXT";
    private const string Start = """{"type":"response.created","response":{"id":"r","status":"in_progress","usage":null},"sequence_number":0}""";
    private const string Thinking = """{"type":"response.output_item.added","output_index":0,"item":{"id":"a","type":"reasoning","summary":[]},"sequence_number":1}""";
    private const string Message = """{"type":"response.output_item.added","output_index":1,"item":{"id":"b","type":"message","role":"assistant","content":[]},"sequence_number":2}""";
    private const string Text = """{"type":"response.output_text.delta","item_id":"b","output_index":1,"content_index":0,"delta":"Hello","logprobs":[],"obfuscation":"abc","sequence_number":3}""";
    private const string Refusal = """{"type":"response.refusal.delta","item_id":"b","output_index":1,"content_index":0,"delta":"I can't","sequence_number":3}""";
    private const string Usage = """{"input_tokens":3000,"input_tokens_details":{"cached_tokens":2000,"cache_write_tokens":400},"output_tokens":150,"output_tokens_details":{"reasoning_tokens":40},"total_tokens":3150}""";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "FoxMem.Tests", Guid.NewGuid().ToString("N"));
    private readonly StubNetwork _network = new();
    private readonly StubLogger<OpenAiChatProvider> _logger = new();
    private readonly OnlineAccess _access;
    private readonly OnlineSpending _spending;
    private readonly OpenAiChatProvider _provider;

    public OpenAiChatProviderTests()
    {
        _access = OnlineAccessTests.CreateWithoutEncryption(_folder);
        _access.SaveKey(OnlineProvider.OpenAi, Key);
        _spending = new OnlineSpending(_folder, TimeProvider.System);
        _provider = new OpenAiChatProvider(_network, _access, _spending, _logger);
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
        _network.Reply = Events(Start, """{"type":"something.new","detail":1}""", Thinking, Message, Text, End("completed"));

        var chunks = await ReadAsync(await ChatAsync("gpt-6.3-astra",
            ("system", "Be brief"), ("user", "One"), ("assistant", " "), ("assistant", "Two"), ("user", "Three")));

        var (address, headers, body) = Assert.Single(_network.Requests);
        Assert.Equal("https://api.openai.com/v1/responses", address);
        Assert.Equal($"Authorization: Bearer {Key}", headers.Trim());
        var sent = JsonNode.Parse(body)!.AsObject();
        // Anything else, such as tools or an identifier for the user, would need a decision first.
        Assert.Equal(["input", "max_output_tokens", "model", "prompt_cache_options", "reasoning", "service_tier", "store", "stream"],
            sent.Select(p => p.Key).Order());
        Assert.Equal("gpt-6.3-astra", sent["model"]!.GetValue<string>());
        Assert.Equal(25_000, sent["max_output_tokens"]!.GetValue<int>());
        Assert.Equal("""{"effort":"medium"}""", sent["reasoning"]!.ToJsonString());
        Assert.False(sent["store"]!.GetValue<bool>());
        Assert.Equal("default", sent["service_tier"]!.GetValue<string>());
        Assert.Equal(["developer:Be brief", "user:One", "assistant:Two", "user:Three"], sent["input"]!.AsArray().Select(m =>
            $"{m!["role"]}:{(m["content"] is JsonArray blocks ? Assert.Single(blocks)!["text"] : m["content"])}"));

        Assert.Equal(3, chunks.Count);
        Assert.NotNull(chunks[0]["choices"]![0]!["delta"]!["reasoning_content"]);
        Assert.Equal("Hello", chunks[1]["choices"]![0]!["delta"]!["content"]!.GetValue<string>());
        Assert.Equal("stop", chunks[2]["choices"]![0]!["finish_reason"]!.GetValue<string>());
        // 600 new at $8, 400 stored at $10, 2,000 read at $0.40 and 150 written at $40, for a million tokens each.
        var usage = chunks[2]["usage"]!;
        Assert.Equal(3000, usage["prompt_tokens"]!.GetValue<long>());
        Assert.Equal(150, usage["completion_tokens"]!.GetValue<long>());
        Assert.Equal(40, usage["completion_tokens_details"]!["reasoning_tokens"]!.GetValue<long>());
        Assert.Equal(0.0156m, usage["cost"]!.GetValue<decimal>());
        Assert.Equal(0.0156m, _spending.ThisMonth);
    }

    [Theory]
    [InlineData("completed", null, "stop")]
    [InlineData("incomplete", "max_output_tokens", "length")]
    [InlineData("incomplete", "something_new", "length")]
    [InlineData("incomplete", "content_filter", "content_filter")]
    public async Task TranslatesWhyAReplyEnded(string status, string? reason, string expected)
    {
        _network.Reply = Events(Start, Message, Text, End(status, reason));
        var chunks = await ReadAsync(await ChatAsync("gpt-6-luna", ("user", "Hi")));
        Assert.Equal(expected, chunks[^1]["choices"]![0]!["finish_reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task ARefusalIsNotShownAsAnAnswer()
    {
        _network.Reply = Events(Start, Message, Refusal, End("completed"));
        var chunk = Assert.Single(await ReadAsync(await ChatAsync("gpt-6.2-sol", ("user", "Hi"))));
        Assert.Equal("content_filter", chunk["choices"]![0]!["finish_reason"]!.GetValue<string>());
        // It is still charged.
        Assert.True(_spending.ThisMonth > 0);
    }

    [Fact]
    public async Task SeparatesTwoMessagesInOneReply()
    {
        _network.Reply = Events(Start, Message, Text, Thinking, Message, Text, End("completed"));
        var chunks = await ReadAsync(await ChatAsync("gpt-6.2-sol", ("user", "Hi")));
        Assert.Equal("Hello\n\nHello",
            string.Concat(chunks.Select(c => c["choices"]![0]!["delta"]!["content"]?.GetValue<string>())));
    }

    [Theory]
    [InlineData(302, null, "rejected")]
    [InlineData(400, "context_length_exceeded", "too long")]
    [InlineData(400, "invalid_prompt", "declined")]
    [InlineData(400, null, "rejected")]
    [InlineData(401, "invalid_api_key", "API key")]
    [InlineData(403, "unsupported_country_region_territory", "country")]
    [InlineData(404, "model_not_found", "can't use this model")]
    [InlineData(429, "credit_balance_exhausted", "no credit")]
    [InlineData(429, "project_spend_limit_exceeded", "spending or usage limit")]
    [InlineData(429, "rate_limit_exceeded", "limiting")]
    [InlineData(429, "something_new", "limiting")]
    [InlineData(500, null, "problem at its end")]
    [InlineData(503, "server_is_overloaded", "very busy")]
    public async Task ExplainsErrorsWithoutRepeatingTheProvider(int status, string? code, string expected)
    {
        _network.Status = (HttpStatusCode)status;
        _network.Reply = new JsonObject
        {
            ["error"] = new JsonObject { ["message"] = $"{Secret} {Key}", ["type"] = Secret, ["code"] = code }
        }.ToJsonString();
        using var response = await ChatAsync("gpt-6.3-astra", ("user", "My private question"));
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        // A 401 from FoxMem would mean that its own key is wrong.
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Contains(expected, JsonNode.Parse(body)!["error"]!["message"]!.GetValue<string>());
        AssertPrivate(body);
        // Sending it again could be charged again.
        Assert.Single(_network.Requests);
        Assert.Equal(0, _spending.Committed);
    }

    [Theory]
    [InlineData("""{"error":{"message":"x","type":"insufficient_quota","code":"brand_new_code"}}""", "no credit")]
    [InlineData("""{"error":"x"}""", "limiting")]
    [InlineData("{not json", "limiting")]
    public async Task UnderstandsUnusualErrors(string reply, string expected)
    {
        _network.Status = HttpStatusCode.TooManyRequests;
        _network.Reply = reply;
        using var response = await ChatAsync("gpt-6.3-astra", ("user", "Hi"));
        Assert.Contains(expected, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("""{"type":"response.failed","response":{"status":"failed","error":{"code":"server_error","message":"PROVIDER TEXT"},"usage":null}}""", "problem at its end")]
    [InlineData("""{"type":"error","code":"rate_limit_exceeded","message":"PROVIDER TEXT","param":null}""", "limiting")]
    [InlineData("""{"type":"error","error":{"type":"insufficient_quota","code":"insufficient_quota","message":"PROVIDER TEXT","param":null}}""", "no credit")]
    [InlineData("""{"type":"error","error":{"type":"insufficient_quota","code":null,"message":"PROVIDER TEXT"}}""", "no credit")]
    [InlineData("""{"type":"error","status":429,"error":{"type":"something_new","code":"something_new","message":"PROVIDER TEXT"}}""", "limiting")]
    [InlineData("""{"type":"error","error":"PROVIDER TEXT"}""", "could not finish")]
    [InlineData("""{"type":"error","code":"PROVIDER TEXT","message":"PROVIDER TEXT","param":null}""", "could not finish")]
    public async Task ReportsAnErrorInTheMiddleOfAReply(string error, string expected)
    {
        _network.Reply = Events(Start, Message, Text, error);
        var chunks = await ReadAsync(await ChatAsync("gpt-6.3-astra", ("user", "Hi")));
        Assert.Equal("Hello", chunks[0]["choices"]![0]!["delta"]!["content"]!.GetValue<string>());
        Assert.Equal("online_provider_error", chunks[^1]["error"]!["type"]!.GetValue<string>());
        Assert.Contains(expected, chunks[^1]["error"]!["message"]!.GetValue<string>());
        AssertPrivate(chunks[^1].ToJsonString());
        Assert.True(_spending.ThisMonth > 1);
    }

    [Fact]
    public async Task AnErrorBeforeTheModelStartsCostsNothing()
    {
        _network.Reply = Events(Start, """{"type":"error","code":"server_is_overloaded","message":"x","param":null}""");
        var chunk = Assert.Single(await ReadAsync(await ChatAsync("gpt-6.3-astra", ("user", "Hi"))));
        Assert.Contains("very busy", chunk["error"]!["message"]!.GetValue<string>());
        Assert.Equal(0, _spending.Committed);
    }

    [Theory]
    [InlineData("something_new", true)]
    [InlineData("PROVIDER TEXT", false)]
    [InlineData("sk-proj-abc123", false)]
    public async Task LogsAnUnknownCodeOnlyIfItLooksLikeOne(string code, bool logged)
    {
        _network.Reply = Events(Start, new JsonObject
        {
            ["type"] = "error",
            ["error"] = new JsonObject { ["code"] = code, ["message"] = Secret }
        }.ToJsonString());
        await ReadAsync(await ChatAsync("gpt-6.3-astra", ("user", "Hi")));
        var line = Assert.Single(_logger.Lines);
        Assert.Equal(logged, line.Contains(code));
        Assert.DoesNotContain(Secret, line);
    }

    [Fact]
    public async Task DoesNotCallACutOffReplyFinished()
    {
        _network.Reply = Events(Start, Message, Text);
        var chunks = await ReadAsync(await ChatAsync("gpt-6.3-astra", ("user", "Hi")));
        Assert.DoesNotContain(chunks, c => c["choices"]?[0]?["finish_reason"] is not null);
        Assert.Equal(1.0001m, _spending.ThisMonth);
    }

    [Fact]
    public async Task StoppingAReplyClosesTheConnection()
    {
        var upstream = new UnfinishedStream(Events(Start, Message, Text));
        _network.Body = new StreamContent(upstream);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var response = await _provider.ChatAsync(CreateRequest("gpt-6.3-astra", ("user", "Hi")), true, null, stop.Token);
        await using var stream = await response.Content.ReadAsStreamAsync(stop.Token);
        Assert.True(await stream.ReadAsync(new byte[1024], stop.Token) > 0);
        await stop.CancelAsync();
        await upstream.Closed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        // OpenAI only reports use at the end, so a stopped reply is charged the most it could have cost: 10 prompt
        // tokens stored for reuse and 25,000 output.
        Assert.True(SpinWait.SpinUntil(() => _spending.ThisMonth > 0, TimeSpan.FromSeconds(10)));
        Assert.Equal(1.0001m, _spending.ThisMonth);
    }

    [Theory]
    [InlineData("gpt-6.3-astra", 0.84)]
    [InlineData("gpt-6.2-sol", 0.21)]
    [InlineData("gpt-6.1-terra", 0.105)]
    [InlineData("gpt-6-luna", 0.0105)]
    public async Task EstimatesWhatEachModelCosts(string model, double expected)
    {
        _network.Reply = Events(Message, Text,
            """{"type":"response.completed","response":{"usage":{"input_tokens":100000,"output_tokens":1000}}}""");
        var chunks = await ReadAsync(await ChatAsync(model, ("user", "Hi")));
        Assert.Equal((decimal)expected, chunks[^1]["usage"]!["cost"]!.GetValue<decimal>());
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(true, "Memories")]
    [InlineData(false, null)]
    [InlineData(false, "Memories")]
    public async Task OnlyKeepsTheChatForReuseIfTheUserAllowsIt(bool reuse, string? memories)
    {
        _network.Reply = Events(Start, Message, Text, End("completed"));
        await ReadAsync(await _provider.ChatAsync(CreateRequest("gpt-6.3-astra",
            [("system", "Be brief"), .. Enumerable.Range(1, 6).SelectMany(i => new[] { ("user", $"Q{i}"), ("assistant", $"A{i}") }),
                ("user", "Q7")]), reuse, memories, TestContext.Current.CancellationToken));

        var sent = JsonNode.Parse(Assert.Single(_network.Requests).Body)!;
        // Without this, OpenAI would choose what to keep, and that would include the memories.
        Assert.Equal("""{"mode":"explicit"}""", sent["prompt_cache_options"]!.ToJsonString());
        var blocks = sent["input"]!.AsArray().Select(m => m!["content"]).OfType<JsonArray>().SelectMany(c => c).ToArray();
        Assert.Equal(reuse ? ["Q4", "Q5", "Q6", "Q7"] : [],
            blocks.Where(b => b!["prompt_cache_breakpoint"] is not null).Select(b => b!["text"]!.GetValue<string>()));

        var last = sent["input"]!.AsArray()[^1]!["content"]!.AsArray().Select(b => b!["text"]!.GetValue<string>());
        Assert.Equal(memories is null ? ["Q7"] : ["Q7", "Memories"], last);
    }

    [Theory]
    [InlineData("gpt-something-else", "user", null)]
    [InlineData("gpt-6.3-astra", "tool", null)]
    [InlineData("gpt-6.3-astra", "system", null)]
    [InlineData("gpt-6.3-astra", "assistant", "Memories")]
    public async Task SendsNothingItDoesNotUnderstand(string model, string role, string? memories)
    {
        using var response = await _provider.ChatAsync(CreateRequest(model, (role, "Hi")), true, memories,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Empty(_network.Requests);
    }

    [Fact]
    public async Task ListsOnlyKnownModelsThatTheKeyCanUse()
    {
        _network.Reply = """{"object":"list","data":[{"id":"gpt-6-luna","object":"model"},{"id":"gpt-old","object":"model"},{"id":"gpt-6.3-astra","object":"model"}]}""";
        Assert.Equal([new("gpt-6.3-astra", "GPT-6.3 Astra", new(8, 40)), new("gpt-6-luna", "GPT-6 Luna", new(0.10m, 0.50m))],
            await _provider.GetModelsAsync(TestContext.Current.CancellationToken));
        Assert.Equal("https://api.openai.com/v1/models", Assert.Single(_network.Requests).Address);

        _network.Status = HttpStatusCode.Unauthorized;
        _network.Reply = $$$"""{"error":{"code":"invalid_api_key","message":"{{{Secret}}}"}}""";
        var error = await Assert.ThrowsAsync<HttpRequestException>(
            () => _provider.GetModelsAsync(TestContext.Current.CancellationToken));
        AssertPrivate(error.ToString());

        _network.Status = HttpStatusCode.OK;
        _network.Reply = "{not json";
        await Assert.ThrowsAsync<HttpRequestException>(
            () => _provider.GetModelsAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TheChatPageCanReadAReplyThroughTheApi()
    {
        var ct = TestContext.Current.CancellationToken;
        _network.Reply = Events(Start, Thinking, Message, Text, End("completed"));
        using var factory = new FoxMemApiFactory();
        using var client = OnlineChatTests.CreateClient(factory, _provider);
        client.DefaultRequestHeaders.Add("X-FoxMem-Web", FoxMemApiFactory.WebKey);
        var chunks = new List<ChatReplyChunk>();
        await foreach (var chunk in new ChatApiClient(client).StreamAsync("online:openai/gpt-6.3-astra",
            "GPT-6.3 Astra", [new ChatMessageDto(1, "user", "Hi", DateTimeOffset.UnixEpoch, false)], true, true, ct: ct))
        {
            chunks.Add(chunk);
        }

        Assert.Equal("Hello", string.Concat(chunks.Select(c => c.Text)));
        Assert.Contains(chunks, c => c.IsThinking);
        Assert.Contains(new TokenUseDto(3000, 150, 40, 0.0156m), chunks.Select(c => c.Tokens));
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

    private static string End(string status, string? reason = null) => new JsonObject
    {
        ["type"] = "response." + status,
        ["response"] = new JsonObject
        {
            ["status"] = status,
            ["incomplete_details"] = reason is null ? null : new JsonObject { ["reason"] = reason },
            ["usage"] = JsonNode.Parse(Usage)
        }
    }.ToJsonString();
}
