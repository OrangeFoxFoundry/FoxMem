using System.Net;
using System.Text.Json.Nodes;
using FoxMem.ModelManagement;
using FoxMem.Web.Contracts;
using FoxMem.Web.Services;
using FoxMem.Web.ViewModels;

namespace FoxMem.Tests.Web;

public sealed class ChatViewModelTests
{
    private static readonly ChatSessionDto Session = new(Guid.NewGuid(), "Test", "small",
        DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

    [Theory]
    [InlineData("large", null, "large")]
    [InlineData(null, "large", "large")]
    [InlineData("small", null, null)]
    [InlineData(null, null, null)]
    public async Task PointsOutWhenTheServerHasAnotherModel(string? active, string? loading, string? expected)
    {
        var chat = Create(new StubApi { Active = active, Loading = loading });
        await chat.InitializeAsync();
        await chat.OpenAsync(Session.Id);
        Assert.Equal("small", chat.CurrentModel);
        Assert.Equal(expected, chat.OtherServerModel?.Id);
    }

    [Fact]
    public async Task SwitchingTheChatToTheLoadedModelClearsTheNotice()
    {
        var api = new StubApi { Active = "large" };
        var chat = Create(api);
        await chat.InitializeAsync();
        await chat.OpenAsync(Session.Id);
        await chat.ChangeModelAsync(chat.OtherServerModel!.Id);
        Assert.Equal("large", chat.CurrentModel);
        Assert.Null(chat.OtherServerModel);
        Assert.Equal(1, api.ModelChanges);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task ChatWorksWithoutModelStatus(HttpStatusCode code)
    {
        var chat = Create(new StubApi { Active = "large", StatusCode = code });
        await chat.InitializeAsync();
        await chat.OpenAsync(Session.Id);
        Assert.Null(chat.OtherServerModel);
        Assert.Null(chat.Error);
        Assert.True(chat.HasModel);
        Assert.False(chat.IsBusy);
    }

    [Fact]
    public async Task TellsTheModelItsNameAndFollowsASwitch()
    {
        var api = new StubApi();
        var chat = Create(api);
        await chat.InitializeAsync();
        await chat.OpenAsync(Session.Id);
        chat.Draft = "Which model are you?";
        await chat.SendAsync(() => Task.CompletedTask);
        await chat.ChangeModelAsync("large");
        chat.Draft = "And now?";
        await chat.SendAsync(() => Task.CompletedTask);

        Assert.Null(chat.Error);
        Assert.Equal(2, api.Requests.Count);
        AssertRequest(api.Requests[0], "small", "You are small,", "Which model are you?");
        AssertRequest(api.Requests[1], "large", "You are Large-Q4,", "And now?");
        // The instruction is sent with the request but never saved in the conversation.
        Assert.Equal(["user", "assistant", "user", "assistant"], api.SavedRoles);
    }

    [Fact]
    public async Task ReportsOmittedMessagesUntilTheChatIsReopened()
    {
        var api = new StubApi { Omitted = 4 };
        var chat = await SendAsync(api);
        Assert.Null(chat.Error);
        Assert.Equal(4, chat.OmittedMessages);
        await chat.OpenAsync(Session.Id);
        Assert.Equal(0, chat.OmittedMessages);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MarksAReplyThatReachedTheLimitAsPartial(bool stream)
    {
        var api = new StubApi { FinishReason = "length", Stream = stream };
        var chat = await SendAsync(api);
        Assert.Null(chat.Error);
        Assert.Contains("length limit", chat.Status);
        Assert.Equal([false, true], api.SavedPartial);
    }

    [Theory]
    [InlineData("reasoning_content", true)]
    [InlineData("reasoning", true)]
    [InlineData("reasoning_content", false)]
    public async Task ExplainsWhenThinkingUsesTheWholeReply(string field, bool stream)
    {
        var api = new StubApi { FinishReason = "length", Stream = stream, ReasoningField = field, Reply = "" };
        var chat = await SendAsync(api);
        Assert.Contains("while thinking", chat.Error);
        Assert.False(chat.IsThinking);
        Assert.Equal(["user"], api.SavedRoles);
        Assert.Equal(8192, api.Requests.Single()["max_tokens"]!.GetValue<int>());
    }

    [Fact]
    public async Task DoesNotBlameThinkingWhenThereWasNone()
    {
        var chat = await SendAsync(new StubApi { FinishReason = "length", Stream = true, Reply = "" });
        Assert.Contains("length limit", chat.Error);
        Assert.DoesNotContain("thinking", chat.Error);
    }

    [Fact]
    public async Task ShowsThinkingOnlyUntilTheAnswerStartsAndNeverSavesIt()
    {
        var api = new StubApi { Stream = true, ReasoningField = "reasoning_content" };
        var chat = Create(api);
        await chat.InitializeAsync();
        await chat.OpenAsync(Session.Id);
        chat.Draft = "Hello";
        var states = new List<bool>();
        await chat.SendAsync(() =>
        {
            states.Add(chat.IsThinking);
            return Task.CompletedTask;
        });

        Assert.Null(chat.Error);
        Assert.Contains(true, states);
        Assert.False(states[^1]);
        Assert.Equal(["Hello", "Reply"], api.SavedContents);
    }

    [Fact]
    public async Task LeavesACompleteReplyUnmarked()
    {
        var api = new StubApi { Stream = true };
        var chat = await SendAsync(api);
        Assert.Null(chat.Status);
        Assert.Equal(0, chat.OmittedMessages);
        Assert.Equal([false, false], api.SavedPartial);
    }

    [Theory]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, "foxmem_gateway_error", "The last message is too long")]
    [InlineData(HttpStatusCode.BadRequest, "exceed_context_size_error", "This conversation is too long")]
    [InlineData(HttpStatusCode.BadRequest, "invalid_request_error", "Request rejected")]
    public async Task ExplainsWhyARequestDoesNotFit(HttpStatusCode code, string type, string expected)
    {
        var api = new StubApi { ChatStatus = code, ErrorType = type };
        var chat = await SendAsync(api);
        Assert.StartsWith(expected, chat.Error);
        Assert.DoesNotContain("upstream detail", chat.Error);
        Assert.Equal(["user"], api.SavedRoles);
    }

    private static async Task<ChatViewModel> SendAsync(StubApi api)
    {
        var chat = Create(api);
        await chat.InitializeAsync();
        await chat.OpenAsync(Session.Id);
        chat.Draft = "Hello";
        await chat.SendAsync(() => Task.CompletedTask);
        return chat;
    }

    private static void AssertRequest(JsonNode request, string model, string identity, string text)
    {
        var messages = request["messages"]!.AsArray();
        Assert.Equal(model, request["model"]!.GetValue<string>());
        Assert.Equal("system", messages[0]!["role"]!.GetValue<string>());
        Assert.StartsWith(identity, messages[0]!["content"]!.GetValue<string>());
        Assert.Single(messages, m => m!["role"]!.GetValue<string>() == "system");
        Assert.Equal(text, messages[^1]!["content"]!.GetValue<string>());
    }

    private static ChatViewModel Create(StubApi api)
    {
        var client = new HttpClient(api) { BaseAddress = new Uri("http://127.0.0.1/") };
        return new ChatViewModel(new ChatApiClient(client), new ModelApiClient(client));
    }

    private sealed class StubApi : HttpMessageHandler
    {
        public string? Active { get; init; }
        public string? Loading { get; init; }
        public HttpStatusCode StatusCode { get; init; } = HttpStatusCode.OK;
        public HttpStatusCode ChatStatus { get; init; } = HttpStatusCode.OK;
        public string ErrorType { get; init; } = "";
        public string FinishReason { get; init; } = "stop";
        public bool Stream { get; init; }
        public string Reply { get; init; } = "Reply";
        public string? ReasoningField { get; init; }
        public int Omitted { get; init; }
        public List<bool> SavedPartial { get; } = [];
        public int ModelChanges { get; private set; }
        public List<JsonNode> Requests { get; } = [];
        public List<string> SavedRoles { get; } = [];
        public List<string> SavedContents { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Put)
            {
                ModelChanges++;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (request.Method == HttpMethod.Post)
            {
                var sent = (await request.Content!.ReadFromJsonAsync<JsonNode>(ct))!;
                if (request.RequestUri!.AbsolutePath == "/v1/chat/completions")
                {
                    Requests.Add(sent);
                    return CreateReply();
                }

                var role = sent["role"]!.GetValue<string>();
                SavedRoles.Add(role);
                SavedContents.Add(sent["content"]!.GetValue<string>());
                SavedPartial.Add(sent["isPartial"]!.GetValue<bool>());
                return new HttpResponseMessage
                {
                    Content = JsonContent.Create(new ChatMessageDto(SavedRoles.Count, role,
                        sent["content"]!.GetValue<string>(), DateTimeOffset.UnixEpoch, false))
                };
            }

            object body = request.RequestUri!.AbsolutePath switch
            {
                "/api/models" => new ModelStatus([], Active, new ModelOptions(), [], 0, 0, Loading != null,
                    Loading == null ? null : new ModelLoad(Loading, DateTimeOffset.UnixEpoch), null, ""),
                "/v1/models" => new ChatModelList([new("small"), new("large", "Large-Q4.gguf")]),
                "/api/chat-sessions" => new[] { Session },
                _ => new ChatSessionDetailDto(Session, [])
            };
            var code = request.RequestUri.AbsolutePath == "/api/models" ? StatusCode : HttpStatusCode.OK;
            return new HttpResponseMessage(code) { Content = JsonContent.Create(body, body.GetType()) };
        }

        private HttpResponseMessage CreateReply()
        {
            if (ChatStatus != HttpStatusCode.OK)
            {
                var error = new { error = new { type = ErrorType, message = "upstream detail" } };
                return new HttpResponseMessage(ChatStatus) { Content = JsonContent.Create(error) };
            }

            var message = new JsonObject { ["content"] = Reply };
            if (ReasoningField is not null)
            {
                message[ReasoningField] = "Private thoughts";
            }
            var reply = new { choices = new[] { new { message, finish_reason = FinishReason } } };
            var response = new HttpResponseMessage { Content = JsonContent.Create(reply) };
            if (Stream)
            {
                var thinking = ReasoningField is null ? "" :
                    "data: {\"choices\":[{\"delta\":{\"" + ReasoningField + "\":\"Private thoughts\"}}]}\n\n";
                response.Content = new StringContent(thinking +
                    "data: {\"choices\":[{\"delta\":{\"content\":\"" + Reply + "\"}}]}\n\n" +
                    "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"" + FinishReason + "\"}]}\n\n" +
                    "data: [DONE]\n\n", System.Text.Encoding.UTF8, "text/event-stream");
            }
            if (Omitted > 0)
            {
                response.Headers.Add("X-FoxMem-Omitted-Messages", Omitted.ToString());
            }
            return response;
        }
    }
}
