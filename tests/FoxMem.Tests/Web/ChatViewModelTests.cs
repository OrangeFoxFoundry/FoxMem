using System.Net;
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

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Put)
            {
                ModelChanges++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }

            object body = request.RequestUri!.AbsolutePath switch
            {
                "/api/models" => new ModelStatus([], Active, new ModelOptions(), [], 0, 0, Loading != null,
                    Loading == null ? null : new ModelLoad(Loading, DateTimeOffset.UnixEpoch), null, ""),
                "/v1/models" => new ChatModelList([new("small"), new("large")]),
                "/api/chat-sessions" => new[] { Session },
                _ => new ChatSessionDetailDto(Session, [])
            };
            var code = request.RequestUri.AbsolutePath == "/api/models" ? StatusCode : HttpStatusCode.OK;
            return Task.FromResult(new HttpResponseMessage(code) { Content = JsonContent.Create(body, body.GetType()) });
        }
    }
}
