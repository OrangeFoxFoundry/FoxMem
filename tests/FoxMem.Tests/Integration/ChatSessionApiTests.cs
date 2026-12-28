using System.Net;
using System.Net.Http.Json;
using FoxMem.Core.Models;

namespace FoxMem.Tests.Integration;

public sealed class ChatSessionApiTests
{
    [Fact]
    public async Task SessionsRequireKeyAndSupportLifecycle()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory();
        using var unauthenticated = factory.CreateClient();
        using var denied = await unauthenticated.GetAsync("/api/chat-sessions", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var client = factory.CreateAuthenticatedClient();
        using var created = await client.PostAsJsonAsync("/api/chat-sessions", new { model = "test-model" }, ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var session = await created.Content.ReadFromJsonAsync<ChatSession>(cancellationToken: ct);
        Assert.NotNull(session);
        var path = $"/api/chat-sessions/{session.Id}";

        using var user = await client.PostAsJsonAsync(path + "/messages",
            new { expectedCount = 0, role = "user", content = "Hello" }, ct);
        Assert.Equal(HttpStatusCode.OK, user.StatusCode);
        using var stale = await client.PostAsJsonAsync(path + "/messages",
            new { expectedCount = 0, role = "user", content = "Stale" }, ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var invalid = await client.PostAsJsonAsync(path + "/messages",
            new { expectedCount = 1, role = "system", content = "Invalid" }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var assistant = await client.PostAsJsonAsync(path + "/messages",
            new { expectedCount = 1, role = "assistant", content = "Hi" }, ct);
        Assert.Equal(HttpStatusCode.OK, assistant.StatusCode);

        var reply = await assistant.Content.ReadFromJsonAsync<ChatMessage>(ct);
        var replacement = new { previous = reply!.CreatedAt, content = "Hello again" };
        using var replaced = await client.PutAsJsonAsync(path + "/reply", replacement, ct);
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        using var replacedTwice = await client.PutAsJsonAsync(path + "/reply", replacement, ct);
        Assert.Equal(HttpStatusCode.Conflict, replacedTwice.StatusCode);
        using var unidentified = await client.PutAsJsonAsync(path + "/reply", new { content = "Hi" }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, unidentified.StatusCode);
        using var empty = await client.PutAsJsonAsync(path + "/reply", replacement with { content = " " }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        using var unknown = await client.PutAsJsonAsync($"/api/chat-sessions/{Guid.NewGuid()}/reply", replacement, ct);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        foreach (var question in new[] { " ", new string('x', 16001) })
        {
            using var badQuestion = await client.PutAsJsonAsync(path + "/reply",
                new { replacement.previous, question, replacement.content }, ct);
            Assert.Equal(HttpStatusCode.BadRequest, badQuestion.StatusCode);
        }
        var current = await replaced.Content.ReadFromJsonAsync<ChatMessage>(ct);
        using var edited = await client.PutAsJsonAsync(path + "/reply",
            new { previous = current!.CreatedAt, question = "Hello there", replacement.content }, ct);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);

        var detail = await client.GetFromJsonAsync<ChatSessionDetail>(path, ct);
        Assert.NotNull(detail);
        Assert.Equal(["Hello there", "Hello again"], detail.Messages.Select(m => m.Content));
        Assert.Equal(2, detail.Messages.Count);
        var change = new { previous = session.Model, model = "another-model" };
        using var switched = await client.PutAsJsonAsync(path + "/model", change, ct);
        Assert.Equal(HttpStatusCode.NoContent, switched.StatusCode);
        using var outdated = await client.PutAsJsonAsync(path + "/model", change, ct);
        Assert.Equal(HttpStatusCode.Conflict, outdated.StatusCode);
        using var blank = await client.PutAsJsonAsync(path + "/model", new { previous = change.model, model = " " }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);
        var reopened = await client.GetFromJsonAsync<ChatSessionDetail>(path, ct);
        Assert.NotNull(reopened);
        Assert.Equal(change.model, reopened.Session.Model);
        Assert.Equal(detail.Messages.ToArray(), reopened.Messages.ToArray());
        Assert.Equal(detail.Session.Title, reopened.Session.Title);

        using var renamed = await client.PutAsJsonAsync(path, new { title = "My chat" }, ct);
        Assert.Equal(HttpStatusCode.NoContent, renamed.StatusCode);
        var sessions = await client.GetFromJsonAsync<ChatSession[]>("/api/chat-sessions", ct);
        Assert.NotNull(sessions);
        Assert.Single(sessions);
        Assert.Equal("My chat", sessions[0].Title);
        using var deleted = await client.DeleteAsync(path, ct);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var missing = await client.GetAsync(path, ct);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task SavesTheModelAndTokensOfRepliesOnly()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory();
        using var client = factory.CreateAuthenticatedClient();
        using var created = await client.PostAsJsonAsync("/api/chat-sessions", new { model = "m" }, ct);
        var path = $"/api/chat-sessions/{(await created.Content.ReadFromJsonAsync<ChatSession>(ct))!.Id}";
        async Task<HttpStatusCode> AddAsync(object body)
        {
            using var response = await client.PostAsJsonAsync(path + "/messages", body, ct);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.BadRequest,
            await AddAsync(new { expectedCount = 0, role = "user", content = "Hi", model = "m" }));
        Assert.Equal(HttpStatusCode.OK, await AddAsync(new { expectedCount = 0, role = "user", content = "Hi" }));
        Assert.Equal(HttpStatusCode.BadRequest, await AddAsync(
            new { expectedCount = 1, role = "assistant", content = "Hi", tokens = new { input = -1, output = 2 } }));
        Assert.Equal(HttpStatusCode.BadRequest,
            await AddAsync(new { expectedCount = 1, role = "assistant", content = "Hi", model = " " }));
        Assert.Equal(HttpStatusCode.OK, await AddAsync(new
        {
            expectedCount = 1,
            role = "assistant",
            content = "Hi",
            model = "m",
            tokens = new { input = 5, output = 2, reasoning = 1 }
        }));

        var reply = (await client.GetFromJsonAsync<ChatSessionDetail>(path, ct))!.Messages[1];
        Assert.Equal(("m", new TokenUse(5, 2, 1)), (reply.Model, reply.Tokens));
        using var replaced = await client.PutAsJsonAsync(path + "/reply",
            new { previous = reply.CreatedAt, content = "Hello", model = "n", tokens = new { input = 6, output = 3 } }, ct);
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        reply = (await client.GetFromJsonAsync<ChatSessionDetail>(path, ct))!.Messages[1];
        Assert.Equal(("n", new TokenUse(6, 3)), (reply.Model, reply.Tokens));
    }

    [Fact]
    public async Task GatewayForwardsEntireStreamBeyondFirstBuffer()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory();
        using var client = factory.CreateAuthenticatedClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(new
            {
                model = "test-model",
                stream = true,
                messages = new[] { new { role = "user", content = "Hello" } }
            })
        };
        request.Headers.Add("X-FoxMem-Retrieve", "false");
        request.Headers.Add("X-FoxMem-Learn", "false");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var sse = await response.Content.ReadAsStringAsync(ct);
        Assert.Equal(FoxMemApiFactory.StubLlmProvider.StreamResponse, sse);
        Assert.EndsWith("data: [DONE]\n\n", sse);
    }
}
