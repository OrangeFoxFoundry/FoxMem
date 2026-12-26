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
        public int ModelChanges { get; private set; }
        public List<JsonNode> Requests { get; } = [];
        public List<string> SavedRoles { get; } = [];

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
                    var reply = new { choices = new[] { new { message = new { content = "Reply" } } } };
                    return new HttpResponseMessage { Content = JsonContent.Create(reply) };
                }

                var role = sent["role"]!.GetValue<string>();
                SavedRoles.Add(role);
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
    }
}
