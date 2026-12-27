using System.Net;

namespace FoxMem.Tests.Integration;

public sealed class ChatContextTests
{
    // The stub counts one token per character, so a context of 100 leaves 75 for the prompt.
    [Theory]
    [InlineData(75, 0)]
    [InlineData(76, 2)]
    [InlineData(95, 2)]
    [InlineData(96, 4)]
    public async Task DropsOnlyAsManyOldExchangesAsNeeded(int promptLength, int omitted)
    {
        using var factory = new FoxMemApiFactory();
        factory.Provider.ContextSize = 100;
        // The first five messages take 10 each. The last user message makes up the rest.
        string[] contents = [new('s', 10), "u1........", "a1........", "u2........", "a2........",
            new('q', promptLength - 50)];
        using var response = await SendAsync(factory, contents);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(omitted, GetOmitted(response));
        Assert.Equal([contents[0], .. contents[(1 + omitted)..]], GetSent(factory));
    }

    [Theory]
    [InlineData(20000, 15000, 0)]
    [InlineData(20000, 15001, 2)]
    [InlineData(40000, 31808, 0)]
    [InlineData(40000, 31809, 2)]
    public async Task LeavesRoomForAReasoningModelToThinkAndAnswer(int contextSize, int promptLength, int omitted)
    {
        using var factory = new FoxMemApiFactory();
        factory.Provider.ContextSize = contextSize;
        using var response = await SendAsync(factory, ["system", new('u', promptLength - 20), "answer", "question"]);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(omitted, GetOmitted(response));
    }

    [Fact]
    public async Task AlwaysKeepsTheNewestMessageEvenIfItUsesTheReplyReserve()
    {
        using var factory = new FoxMemApiFactory();
        factory.Provider.ContextSize = 100;
        var last = new string('q', 85);
        using var response = await SendAsync(factory, ["system", "question", "answer", last]);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, GetOmitted(response));
        Assert.Equal(["system", last], GetSent(factory));
    }

    [Fact]
    public async Task RejectsAMessageThatCannotFitWithoutCallingTheModel()
    {
        using var factory = new FoxMemApiFactory();
        factory.Provider.ContextSize = 100;
        using var response = await SendAsync(factory, ["system", "question", "answer", new string('q', 94)]);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(0, factory.Provider.ChatCalls);
    }

    [Theory]
    [InlineData(false, 100)]
    [InlineData(true, null)]
    public async Task SendsEverythingWithoutOptInOrAKnownContextSize(bool trim, int? contextSize)
    {
        using var factory = new FoxMemApiFactory();
        factory.Provider.ContextSize = contextSize;
        string[] contents = ["system", new('a', 200), "answer", "question"];
        using var response = await SendAsync(factory, contents, trim);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, GetOmitted(response));
        Assert.Equal(contents, GetSent(factory));
    }

    [Fact]
    public async Task CountsMemoriesAndKeepsThem()
    {
        using var factory = new FoxMemApiFactory();
        using var client = factory.CreateAuthenticatedClient();
        using var saved = await client.PostAsJsonAsync("/api/memories",
            new { content = "Prefers walnut desks", type = "semantic", subject = "desk" },
            TestContext.Current.CancellationToken);
        Assert.True(saved.IsSuccessStatusCode, saved.StatusCode.ToString());
        // Alone the chat fits. The memory text is what pushes it over.
        factory.Provider.ContextSize = 2000;
        string[] contents = ["system", new('u', 600), new('a', 600), "walnut desks"];
        using var response = await SendAsync(factory, contents, retrieve: true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, GetOmitted(response));
        var sent = GetSent(factory);
        Assert.Equal(2, sent.Length);
        Assert.Contains("Prefers walnut desks", sent[0]);
        Assert.Equal("walnut desks", sent[1]);
    }

    private static async Task<HttpResponseMessage> SendAsync(FoxMemApiFactory factory, string[] contents,
        bool trim = true, bool retrieve = false)
    {
        using var client = factory.CreateAuthenticatedClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(new
            {
                model = "test-model",
                messages = contents.Select((content, i) => new
                {
                    role = i == 0 ? "system" : i % 2 == 1 ? "user" : "assistant",
                    content
                })
            })
        };
        request.Headers.Add("X-FoxMem-Retrieve", retrieve ? "true" : "false");
        if (trim)
        {
            request.Headers.Add("X-FoxMem-Trim", "true");
        }
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static int GetOmitted(HttpResponseMessage response) =>
        response.Headers.TryGetValues("X-FoxMem-Omitted-Messages", out var values) ? int.Parse(values.Single()) : 0;

    private static string[] GetSent(FoxMemApiFactory factory) =>
        factory.Provider.LastRequest!["messages"]!.AsArray().Select(m => m!["content"]!.GetValue<string>()).ToArray();
}
