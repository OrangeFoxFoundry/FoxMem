using System.Net;
using System.Text.Json.Nodes;
using FoxMem.Core.Models;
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

    [Theory]
    [InlineData(true, """{"prompt_tokens":12,"completion_tokens":7,"completion_tokens_details":{"reasoning_tokens":4}}""", 4)]
    [InlineData(false, """{"prompt_tokens":12,"completion_tokens":7}""", null)]
    [InlineData(true, """{"prompt_tokens":12,"completion_tokens":7,"completion_tokens_details":null}""", null)]
    public async Task SavesTheModelAndTokensWithAReply(bool stream, string usage, int? reasoning)
    {
        var api = new StubApi { Stream = stream, Usage = usage };
        await SendAsync(api);
        Assert.Null(api.SavedMessages[0]["model"]);
        var reply = api.SavedMessages[1];
        Assert.Equal(Session.Model, reply["model"]!.GetValue<string>());
        Assert.Equal((12, 7, reasoning), (reply["tokens"]!["input"]!.GetValue<int>(),
            reply["tokens"]!["output"]!.GetValue<int>(), reply["tokens"]!["reasoning"]?.GetValue<int>()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData("""{"prompt_tokens":"many","completion_tokens":-1}""")]
    public async Task SavesAReplyWhenTheTokensAreUnknown(string? usage)
    {
        var api = new StubApi { Stream = true, Usage = usage };
        await SendAsync(api);
        Assert.Equal("Reply", api.SavedMessages[1]["content"]!.GetValue<string>());
        Assert.Null(api.SavedMessages[1]["tokens"]);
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

    [Theory]
    [InlineData(false, "false")]
    [InlineData(true, "true")]
    public async Task RegeneratingReplacesTheReplyWithoutSendingTheOldOne(bool wasPartial, string learn)
    {
        var api = new StubApi { Stream = true, History = CreateHistory(wasPartial) };
        var chat = await RegenerateAsync(api);

        Assert.Null(chat.Error);
        Assert.Null(chat.Status);
        Assert.Equal(["Question", "Reply"], chat.Messages.Select(m => m.Content));
        Assert.Equal(["Question", "Reply"], api.History.Select(m => m.Content));
        Assert.Equal("My draft", chat.Draft);
        AssertRequest(api.Requests.Single(), "small", "You are small,", "Question");
        Assert.DoesNotContain("Old reply", api.Requests.Single().ToJsonString());
        // A complete reply means the message was already used for learning.
        Assert.Equal([learn], api.LearnHeaders);
    }

    [Theory]
    [InlineData("stop", true, HttpStatusCode.OK, "The response could not be read")]
    [InlineData("length", false, HttpStatusCode.OK, null)]
    [InlineData("stop", false, HttpStatusCode.InternalServerError, "The API returned HTTP 500")]
    public async Task KeepsTheOldReplyWhenTheNewOneIsUnfinished(
        string finishReason, bool cutStream, HttpStatusCode code, string? error)
    {
        var api = new StubApi
        {
            Stream = true,
            FinishReason = finishReason,
            CutStream = cutStream,
            ChatStatus = code,
            History = CreateHistory(isPartial: false)
        };
        var chat = await RegenerateAsync(api);

        AssertOldReplyKept(chat, api);
        if (error is null)
        {
            Assert.Null(chat.Error);
        }
        else
        {
            Assert.StartsWith(error, chat.Error);
        }
    }

    [Fact]
    public async Task KeepsTheOldReplyWhenTheNewOneIsEmpty()
    {
        var api = new StubApi { Stream = true, Reply = "", History = CreateHistory(isPartial: false) };
        var chat = await RegenerateAsync(api);
        AssertOldReplyKept(chat, api);
        Assert.Contains("no visible text", chat.Error);
    }

    [Fact]
    public async Task StoppingARegeneratedReplyKeepsTheOldOne()
    {
        var api = new StubApi
        {
            Stream = true,
            ReasoningField = "reasoning_content",
            History = CreateHistory(isPartial: false)
        };
        var chat = Create(api);
        await chat.InitializeAsync();
        await chat.OpenAsync(Session.Id);
        await chat.RegenerateAsync(() =>
        {
            if (chat.IsThinking)
            {
                chat.Stop();
            }
            return Task.CompletedTask;
        });

        AssertOldReplyKept(chat, api);
        Assert.StartsWith("Response stopped.", chat.Status);
        Assert.Null(chat.Error);
        Assert.True(chat.CanRegenerate);
    }

    [Fact]
    public async Task ACutOffReplyCanReplaceAPartialOne()
    {
        var api = new StubApi { Stream = true, FinishReason = "length", History = CreateHistory(isPartial: true) };
        var chat = await RegenerateAsync(api);
        Assert.Equal("Reply", chat.Messages[^1].Content);
        Assert.True(chat.Messages[^1].IsPartial);
        Assert.Contains("length limit", chat.Status);
    }

    [Fact]
    public async Task ShowsTheOldReplyWhenAnotherTabChangedTheChat()
    {
        var api = new StubApi
        {
            Stream = true,
            ReplaceStatus = HttpStatusCode.Conflict,
            History = CreateHistory(isPartial: false)
        };
        var chat = await RegenerateAsync(api);
        Assert.Contains("another tab", chat.Error);
        Assert.Equal(["Question", "Old reply"], chat.Messages.Select(m => m.Content));
        // The new text stays visible, marked as not saved, so that it can be copied.
        Assert.Equal("Reply", chat.CurrentResponse);
    }

    [Fact]
    public async Task OnlyASavedReplyCanBeRegenerated()
    {
        var api = new StubApi { History = CreateHistory(isPartial: false)[..1] };
        var chat = await RegenerateAsync(api);
        Assert.False(chat.CanRegenerate);
        Assert.Empty(api.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EditingReplacesTheMessageAndItsReply(bool hasReply)
    {
        var api = new StubApi { Stream = true, History = CreateHistory(isPartial: false)[..(hasReply ? 2 : 1)] };
        var chat = await EditAsync(api);

        Assert.Null(chat.Error);
        Assert.Null(chat.EditText);
        Assert.Equal(["Edited", "Reply"], chat.Messages.Select(m => m.Content));
        Assert.Equal(["Edited", "Reply"], api.History.Select(m => m.Content));
        AssertRequest(api.Requests.Single(), "small", "You are small,", "Edited");
        Assert.DoesNotContain("Old reply", api.Requests.Single().ToJsonString());
        Assert.DoesNotContain("Question", api.Requests.Single().ToJsonString());
        // The edited text is new, so it can be used for learning.
        Assert.Equal(["true"], api.LearnHeaders);
    }

    [Theory]
    [InlineData("stop", true, "Reply")]
    [InlineData("length", false, "Reply")]
    [InlineData("stop", false, "")]
    public async Task AnUnfinishedEditKeepsTheOriginalAndTheNewText(string finishReason, bool cutStream, string reply)
    {
        var api = new StubApi
        {
            Stream = true,
            FinishReason = finishReason,
            CutStream = cutStream,
            Reply = reply,
            History = CreateHistory(isPartial: false)
        };
        var chat = await EditAsync(api);

        Assert.Equal(["Question", "Old reply"], chat.Messages.Select(m => m.Content));
        Assert.Equal(0, api.Replacements);
        Assert.Contains("Your original message and its reply were kept.", chat.Status);
        Assert.Equal(" Edited ", chat.EditText);
        Assert.True(chat.CanSendEdit);
    }

    [Fact]
    public async Task AFailedEditOfAnUnansweredMessageKeepsTheOriginal()
    {
        var api = new StubApi
        {
            ChatStatus = HttpStatusCode.RequestEntityTooLarge,
            History = CreateHistory(isPartial: false)[..1]
        };
        var chat = await EditAsync(api);
        Assert.Equal(["Question"], chat.Messages.Select(m => m.Content));
        Assert.StartsWith("The last message is too long", chat.Error);
        Assert.Equal("Your original message was kept.", chat.Status);
        Assert.Equal(" Edited ", chat.EditText);
    }

    [Fact]
    public async Task EditingBlocksOtherRepliesUntilItEnds()
    {
        var api = new StubApi { History = CreateHistory(isPartial: false) };
        var chat = Create(api);
        await chat.InitializeAsync();
        await chat.OpenAsync(Session.Id);
        chat.Draft = "Next";
        Assert.True(chat.CanEdit && chat.CanSend && chat.CanRegenerate);

        // Sending an unchanged or empty message would only regenerate the reply or fail.
        foreach (var text in new[] { "Question", " Question ", " ", new string('x', 16001) })
        {
            chat.EditText = text;
            Assert.False(chat.CanSendEdit || chat.CanSend || chat.CanRegenerate);
            await chat.SendEditAsync(() => Task.CompletedTask);
        }

        Assert.Empty(api.Requests);
        await chat.OpenAsync(Session.Id);
        Assert.Null(chat.EditText);
    }

    private const string OnlyRequest = "Please remember that the rear nut is 88 Nm";
    private const string Request = OnlyRequest + "\nWhat is chain slack?";
    private const string Asked = "the rear nut is 88 Nm";

    [Fact]
    public async Task ARequestWaitsForSaveAndTellsTheModel()
    {
        var api = new StubApi();
        var chat = await SendAsync(api, Request);

        Assert.Equal(Asked, chat.Proposal!.Text);
        Assert.Single(chat.Sessions);
        Assert.Empty(api.Requests);
        Assert.Empty(api.SavedMemories);
        Assert.False(chat.IsBusy || chat.CanSend || chat.CanEdit || chat.CanRegenerate);

        await chat.SaveProposalAsync(() => Task.CompletedTask);

        Assert.Null(chat.Error);
        Assert.Null(chat.Proposal);
        var memory = Assert.Single(api.SavedMemories);
        Assert.Equal(Asked, memory["content"]!.GetValue<string>());
        Assert.Equal(Session.Id.ToString(), memory["sourceConversationId"]!.GetValue<string>());
        Assert.Equal(Asked, chat.GetOutcome(chat.LastQuestion!)!.SavedText);
        Assert.Contains("this memory is saved", GetSystemText(api.Requests.Single()));
        // Learning is on, but would only suggest the same memory again.
        Assert.Equal(["false"], api.LearnHeaders);

        await chat.RegenerateAsync(() => Task.CompletedTask);
        Assert.Null(chat.Proposal);
        Assert.Contains("this memory is saved", GetSystemText(api.Requests[^1]));

        chat.Draft = "What is chain slack?";
        await chat.SendAsync(() => Task.CompletedTask);
        Assert.DoesNotContain("this memory is saved", GetSystemText(api.Requests[^1]));
        Assert.Contains("you cannot save them yourself", GetSystemText(api.Requests[^1]));
        Assert.Equal("true", api.LearnHeaders[^1]);
    }

    [Fact]
    public async Task CancellingSavesNothingAndTellsTheModel()
    {
        var api = new StubApi();
        var chat = await SendAsync(api, Request);
        await chat.DismissProposalAsync(() => Task.CompletedTask);

        Assert.Empty(api.SavedMemories);
        Assert.Null(chat.GetOutcome(chat.LastQuestion!)!.SavedText);
        Assert.Contains("Nothing was saved", GetSystemText(api.Requests.Single()));
        Assert.Equal(["false"], api.LearnHeaders);
    }

    [Theory]
    [InlineData(true, false, "Saved as a memory.")]
    [InlineData(false, false, "OK, I didn't save that.")]
    [InlineData(false, true, "That was already saved as a memory.")]
    public async Task FoxMemRepliesWhenThereIsNothingElseToAnswer(bool save, bool exists, string expected)
    {
        var existing = new MemoryDto(Guid.NewGuid(), null, Asked, "semantic", DateTimeOffset.UnixEpoch, null);
        var api = new StubApi { Similar = new(exists ? existing : null, [], false) };
        var chat = await SendAsync(api, OnlyRequest);
        await (save ? chat.SaveProposalAsync(() => Task.CompletedTask)
            : chat.DismissProposalAsync(() => Task.CompletedTask));

        Assert.Null(chat.Error);
        Assert.Empty(api.Requests);
        Assert.Equal(save ? 1 : 0, api.SavedMemories.Count);
        Assert.Equal([OnlyRequest, expected], api.History.Select(m => m.Content));
        Assert.Equal(expected, chat.Messages[^1].Content);
        Assert.True(chat.IsOwnReply(chat.Messages[^1]));
        Assert.Equal(save || exists, chat.GetOutcome(chat.LastQuestion!)!.SavedText is not null);

        // The model can still be asked, and its reply must not look like FoxMem's.
        await chat.RegenerateAsync(() => Task.CompletedTask);
        Assert.Single(api.Requests);
        Assert.Equal("Reply", chat.Messages[^1].Content);
        Assert.False(chat.IsOwnReply(chat.Messages[^1]));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Conflict)]
    public async Task FoxMemRepliesToAnEditedRequest(HttpStatusCode code)
    {
        var api = new StubApi { ReplaceStatus = code, History = CreateHistory(isPartial: false) };
        var chat = await EditAsync(api, OnlyRequest);
        await chat.SaveProposalAsync(() => Task.CompletedTask);

        Assert.Single(api.SavedMemories);
        Assert.Empty(api.Requests);
        if (code == HttpStatusCode.OK)
        {
            Assert.Null(chat.EditText);
            Assert.Equal([OnlyRequest, "Saved as a memory."], chat.Messages.Select(m => m.Content));
            Assert.Equal(Asked, chat.GetOutcome(chat.LastQuestion!)!.SavedText);
        }
        else
        {
            Assert.Equal(["Question", "Old reply"], chat.Messages.Select(m => m.Content));
            Assert.Contains("another tab", chat.Error);
            Assert.Equal("The memory was saved.", chat.Status);
            Assert.Null(chat.GetOutcome(chat.LastQuestion!));
        }
    }

    [Fact]
    public async Task ChangedTextIsCheckedAndShownBeforeSaving()
    {
        var api = new StubApi();
        var chat = await SendAsync(api, Request);
        chat.Proposal!.EditText = " the CB500X's rear nut is 88 Nm ";
        await chat.SaveProposalAsync(() => Task.CompletedTask);
        Assert.Empty(api.SavedMemories);

        await chat.ApplyProposalEditAsync(() => Task.CompletedTask);
        Assert.Equal("the CB500X's rear nut is 88 Nm", chat.Proposal.Text);
        Assert.Equal([Asked, chat.Proposal.Text], api.SimilarChecks);
        await chat.SaveProposalAsync(() => Task.CompletedTask);
        Assert.Equal("the CB500X's rear nut is 88 Nm", api.SavedMemories.Single()["content"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(true, "Question")]
    [InlineData(false, "")]
    public async Task SaveThisOffersTheUsersPreviousMessage(bool hasHistory, string expected)
    {
        var api = new StubApi { History = hasHistory ? CreateHistory(isPartial: false) : [] };
        var chat = await SendAsync(api, "Save this");
        Assert.Equal(expected, chat.Proposal!.Text);
        Assert.Equal(hasHistory, chat.Proposal.CanSave);
        Assert.Equal(hasHistory ? null : "", chat.Proposal.EditText);
    }

    [Fact]
    public async Task LongTextMustBeShortenedByTheUser()
    {
        var chat = await SendAsync(new StubApi(), "Remember this: " + new string('x', 1001));
        Assert.True(chat.Proposal!.IsTooLong);
        Assert.False(chat.Proposal.CanSave);
        Assert.Equal(1001, chat.Proposal.Text.Length);
    }

    [Fact]
    public async Task ASavedMemoryIsNotSavedTwice()
    {
        var existing = new MemoryDto(Guid.NewGuid(), null, Asked, "semantic", DateTimeOffset.UnixEpoch, null);
        var api = new StubApi { Similar = new(existing, [], false) };
        var chat = await SendAsync(api, Request);
        Assert.False(chat.Proposal!.CanSave);
        Assert.Equal(0, api.Comparisons);

        await chat.DismissProposalAsync(() => Task.CompletedTask);
        Assert.Empty(api.SavedMemories);
        Assert.Contains("this memory is saved", GetSystemText(api.Requests.Single()));
    }

    [Fact]
    public async Task ShowsOnlyWhatTheModelSaysIsRelated()
    {
        var checking = new TaskCompletionSource();
        var listed = new MemoryDto(Guid.NewGuid(), null, "Has a lathe", "semantic", DateTimeOffset.UnixEpoch, null);
        var api = new StubApi
        {
            CompareGate = checking.Task,
            Similar = new(null, [listed], false),
            Comparison = new([
                new(listed.Id, listed.Content, MemoryRelationship.Unrelated),
                new(Guid.NewGuid(), "The rear nut is 98 Nm", MemoryRelationship.Conflict)
            ], false)
        };
        var chat = await SendAsync(api, Request);
        Assert.Equal(ConflictCheck.Running, chat.Proposal!.Check);
        Assert.Empty(chat.Proposal.Similar);
        Assert.True(chat.Proposal.CanSave);
        checking.SetResult();
        await chat.Proposal.Comparison;

        Assert.Equal(ConflictCheck.Done, chat.Proposal.Check);
        Assert.Equal("The rear nut is 98 Nm", Assert.Single(chat.Proposal.Similar).Content);
        Assert.True(chat.Proposal.CanSave);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, ConflictCheck.NotAvailable)]
    [InlineData(HttpStatusCode.BadGateway, ConflictCheck.Failed)]
    public async Task SavingWorksWithoutTheConflictCheck(HttpStatusCode code, ConflictCheck expected)
    {
        var found = new MemoryDto(Guid.NewGuid(), null, "Has a lathe", "semantic", DateTimeOffset.UnixEpoch, null);
        var api = new StubApi { CompareStatus = code, Similar = new(null, [found], false) };
        var chat = await SendAsync(api, Request);
        await chat.Proposal!.Comparison;
        Assert.Equal(expected, chat.Proposal.Check);
        Assert.Equal("Has a lathe", Assert.Single(chat.Proposal.Similar).Content);
        await chat.SaveProposalAsync(() => Task.CompletedTask);
        Assert.Single(api.SavedMemories);
    }

    [Fact]
    public async Task AFailedSaveKeepsAskingAndSendsNothing()
    {
        var api = new StubApi { MemoryStatus = HttpStatusCode.InternalServerError };
        var chat = await SendAsync(api, Request);
        await chat.SaveProposalAsync(() => Task.CompletedTask);

        Assert.Equal("The memory was not saved. Try again.", chat.Proposal!.Error);
        Assert.Null(chat.GetOutcome(chat.LastQuestion!));
        Assert.Empty(api.Requests);
    }

    [Fact]
    public async Task ReopeningTheChatAsksAgain()
    {
        var api = new StubApi();
        var chat = await SendAsync(api, Request);
        await chat.OpenAsync(Session.Id);
        Assert.Null(chat.Proposal);
        Assert.True(chat.HasUnansweredPrompt);

        await chat.RetryAsync(() => Task.CompletedTask);
        Assert.Equal(Asked, chat.Proposal!.Text);
        Assert.Empty(api.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditingAMessageCanAskToo(bool cutStream)
    {
        var api = new StubApi { Stream = true, CutStream = cutStream, History = CreateHistory(isPartial: false) };
        var chat = await EditAsync(api, Request);
        Assert.Equal(Asked, chat.Proposal!.Text);
        Assert.Equal("Question", chat.LastQuestion!.Content);
        Assert.False(chat.CanSendEdit);

        await chat.SaveProposalAsync(() => Task.CompletedTask);
        Assert.Single(api.SavedMemories);
        Assert.Contains("this memory is saved", GetSystemText(api.Requests.Single()));
        if (cutStream)
        {
            Assert.Null(chat.GetOutcome(chat.LastQuestion!));
            Assert.EndsWith("The memory was saved.", chat.Status);
            Assert.Equal(Request, chat.EditText);
        }
        else
        {
            Assert.Equal(Request, chat.LastQuestion!.Content);
            Assert.Equal(Asked, chat.GetOutcome(chat.LastQuestion)!.SavedText);
        }
    }

    [Fact]
    public async Task CancellingAnEditDropsTheQuestion()
    {
        var api = new StubApi { History = CreateHistory(isPartial: false) };
        var chat = await EditAsync(api, Request);
        chat.CancelEdit();
        Assert.Null(chat.Proposal);
        Assert.Null(chat.EditText);
        Assert.True(chat.CanRegenerate);
    }

    private static string GetSystemText(JsonNode request) =>
        request["messages"]![0]!["content"]!.GetValue<string>();

    private static async Task<ChatViewModel> EditAsync(StubApi api, string text = " Edited ")
    {
        var chat = Create(api);
        await chat.InitializeAsync();
        await chat.OpenAsync(Session.Id);
        chat.EditText = text;
        await chat.SendEditAsync(() => Task.CompletedTask);
        return chat;
    }

    private static ChatMessageDto[] CreateHistory(bool isPartial) =>
    [
        new(1, "user", "Question", DateTimeOffset.UnixEpoch, false),
        new(2, "assistant", "Old reply", DateTimeOffset.UnixEpoch.AddTicks(1234567), isPartial)
    ];

    private static void AssertOldReplyKept(ChatViewModel chat, StubApi api)
    {
        Assert.Equal(["Question", "Old reply"], chat.Messages.Select(m => m.Content));
        Assert.Equal("Old reply", api.History[^1].Content);
        Assert.Contains("previous reply was kept", chat.Status);
        Assert.Empty(chat.CurrentResponse);
        Assert.Equal(0, api.Replacements);
    }

    private static async Task<ChatViewModel> RegenerateAsync(StubApi api)
    {
        var chat = Create(api);
        await chat.InitializeAsync();
        await chat.OpenAsync(Session.Id);
        chat.Draft = "My draft";
        await chat.RegenerateAsync(() => Task.CompletedTask);
        return chat;
    }

    [Fact]
    public async Task NeverChoosesAnOnlineModelForTheUser()
    {
        var chat = Create(new StubApi { Online = [OpenAi], NoLocalModels = true });
        await chat.InitializeAsync();
        Assert.Equal("", chat.CurrentModel);
        Assert.False(chat.CanSend);
        Assert.Null(chat.ProviderError);

        chat = Create(new StubApi { Online = [OpenAi] });
        await chat.InitializeAsync();
        Assert.Equal("small", chat.CurrentModel);
        Assert.Null(chat.Online);
        Assert.Equal(["small", "large", OpenAi.Id], chat.Models.Select(m => m.Id));
    }

    [Fact]
    public async Task LocalChatWorksWhenOnlineModelsCannotBeListed()
    {
        var chat = Create(new StubApi { FailedProviders = ["OpenAI"] });
        await chat.InitializeAsync();
        Assert.Contains("OpenAI", chat.OnlineError);
        Assert.Equal("small", chat.CurrentModel);
        Assert.Null(chat.ProviderError);
    }

    [Fact]
    public async Task AsksBeforeSendingAnExistingChatToANewProvider()
    {
        var api = new StubApi { Online = [OpenAi, OtherOpenAi, Anthropic], Active = "small" };
        var chat = await SendAsync(api);
        chat.Draft = "Next";
        Assert.True(chat.CanSend);

        await chat.ChangeModelAsync(OpenAi.Id);
        Assert.Equal(OpenAi.Id, chat.PendingModel?.Id);
        Assert.Equal("small", chat.CurrentModel);
        Assert.False(chat.CanSend);
        Assert.False(chat.CanRegenerate);
        Assert.Equal(0, api.ModelChanges);

        chat.CancelPendingModel();
        Assert.True(chat.CanSend);
        await chat.ChangeModelAsync(OpenAi.Id);
        await chat.ConfirmPendingModelAsync();
        Assert.Null(chat.PendingModel);
        Assert.Equal(OpenAi.Id, chat.CurrentModel);
        Assert.Equal("OpenAI", chat.Online?.ProviderName);
        // The loaded local model stays loaded, so there is nothing to warn about.
        Assert.Null(chat.OtherServerModel);
        Assert.Equal(1, api.ModelChanges);

        // The same provider already has the chat, but a different one does not.
        await chat.ChangeModelAsync(OtherOpenAi.Id);
        Assert.Null(chat.PendingModel);
        await chat.ChangeModelAsync(Anthropic.Id);
        Assert.Equal(Anthropic.Id, chat.PendingModel?.Id);
        await chat.ChangeModelAsync("small");
        Assert.Null(chat.PendingModel);
        Assert.Equal("small", chat.CurrentModel);
    }

    [Fact]
    public async Task ANewOnlineChatNeedsNoWarningAndAsksForNoMemories()
    {
        var api = new StubApi { Online = [OpenAi] };
        var chat = Create(api);
        await chat.InitializeAsync();
        await chat.ChangeModelAsync(OpenAi.Id);
        Assert.Null(chat.PendingModel);
        Assert.True(chat.RetrieveMemory && chat.LearnMemory);

        await foreach (var _ in new ChatApiClient(new HttpClient(api) { BaseAddress = new Uri("http://127.0.0.1/") })
            .StreamAsync(OpenAi.Id, "Model", [], true, true, new MemoryOutcome("Private detail"),
                ct: TestContext.Current.CancellationToken))
        {
        }

        Assert.Equal(["Learn=false", "Retrieve=false"], api.FoxMemHeaders[^1]);
        Assert.DoesNotContain("Private detail", api.Requests[^1].ToJsonString());
    }

    [Fact]
    public async Task LocalChatsAreNotMarkedAsOnline()
    {
        var api = new StubApi { Online = [OpenAi] };
        await SendAsync(api);
        Assert.DoesNotContain(api.FoxMemHeaders.Single(), h => h.StartsWith("Online"));
    }

    [Fact]
    public async Task SaysWhenAnOnlineChatCannotCheckAMemory()
    {
        var api = new StubApi { Online = [OpenAi], CompareStatus = HttpStatusCode.NotFound };
        var chat = Create(api);
        await chat.InitializeAsync();
        await chat.OpenAsync(Session.Id);
        await chat.ChangeModelAsync(OpenAi.Id);
        chat.Draft = "Please remember that I prefer tea";
        await chat.SendAsync(() => Task.CompletedTask);
        await chat.Proposal!.Comparison;
        Assert.Equal(ConflictCheck.NoLocalModel, chat.Proposal.Check);
        Assert.Empty(api.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DiscardsAReplyThatTheModelRefusedToFinish(bool regenerate)
    {
        var api = new StubApi { Online = [OpenAi], Stream = true, Reply = "Partial", FinishReason = "content_filter" };
        var chat = await OpenOnlineAsync(api, regenerate);
        await (regenerate ? chat.RegenerateAsync(() => Task.CompletedTask) : chat.SendAsync(() => Task.CompletedTask));

        Assert.StartsWith("Model A declined", chat.Error);
        Assert.Equal("", chat.CurrentResponse);
        Assert.DoesNotContain("assistant", api.SavedRoles);
        Assert.Equal(0, api.Replacements);
        Assert.Equal(!regenerate, chat.HasUnansweredPrompt);
        Assert.Equal(regenerate ? "The previous reply was kept." : null, chat.Status);
    }

    [Theory]
    [InlineData(true, "online_provider_error", true)]
    [InlineData(true, "other_error", false)]
    [InlineData(false, "online_provider_error", false)]
    public async Task ShowsOnlyErrorsThatFoxMemWrote(bool isOnline, string type, bool shown)
    {
        var api = new StubApi { Online = [OpenAi], ChatStatus = HttpStatusCode.BadGateway, ErrorType = type };
        var chat = isOnline ? await OpenOnlineAsync(api, false) : Create(api);
        if (!isOnline)
        {
            await chat.InitializeAsync();
            await chat.OpenAsync(Session.Id);
            chat.Draft = "Hello";
        }

        await chat.SendAsync(() => Task.CompletedTask);
        Assert.Equal(shown, chat.Error == "upstream detail");
        Assert.NotNull(chat.Error);
    }

    [Fact]
    public async Task SaysThatAStoppedOnlineReplyMayBeCharged()
    {
        var chat = await OpenOnlineAsync(new StubApi { Online = [OpenAi], Stream = true }, false);
        await chat.SendAsync(() =>
        {
            chat.Stop();
            return Task.CompletedTask;
        });
        Assert.Equal("Response stopped. OpenAI may still charge you for it.", chat.Status);
    }

    [Theory]
    [InlineData("send")]
    [InlineData("regenerate")]
    [InlineData("edit")]
    public async Task SendsAMessageOverTheBudgetOnlyIfTheUserAgrees(string action)
    {
        var api = new StubApi { Online = [OpenAi], BudgetUsed = true };
        var chat = await OpenOnlineAsync(api, action != "send");
        if (action == "edit")
        {
            chat.EditText = "Changed";
        }

        Func<Task> render = () => Task.CompletedTask;
        await (action switch
        {
            "send" => chat.SendAsync(render),
            "regenerate" => chat.RegenerateAsync(render),
            _ => chat.SendEditAsync(render)
        });
        Assert.True(chat.IsOverBudget);
        Assert.StartsWith("Nothing was sent", chat.Error);
        Assert.DoesNotContain("assistant", api.SavedRoles);
        Assert.Equal(0, api.Replacements);

        await chat.SendAnywayAsync(render);
        Assert.False(chat.IsOverBudget);
        Assert.Null(chat.Error);
        Assert.Equal("Reply", chat.Messages[^1].Content);
        if (action == "edit")
        {
            Assert.Equal("Changed", chat.LastQuestion!.Content);
        }

        // Agreeing covers one message only.
        await chat.RegenerateAsync(render);
        Assert.True(chat.IsOverBudget);
        await chat.OpenAsync(Session.Id);
        Assert.False(chat.IsOverBudget);
    }

    [Fact]
    public async Task ShowsWhatTheNextMessageAndTheChatCost()
    {
        var api = new StubApi { Online = [OpenAi with { Price = new OnlinePrice(4, 20) }] };
        api.History = [new(1, "user", new string('a', 25_000), DateTimeOffset.UnixEpoch, false),
            new(2, "assistant", "", DateTimeOffset.UnixEpoch, false, OpenAi.Id, new TokenUseDto(1, 1, null, 0.05m)),
            new(3, "user", "", DateTimeOffset.UnixEpoch, false),
            new(4, "assistant", "", DateTimeOffset.UnixEpoch, false, OpenAi.Id, new TokenUseDto(1, 1, null, 0.02m))];
        var chat = await OpenOnlineAsync(api, false);
        chat.Draft = "";
        Assert.Equal((new OnlineLimits(MonthlyBudget: 10), 8m), (chat.Limits!.Limits, chat.Limits.Spent));
        Assert.Equal(0.07m, chat.ChatCost);
        Assert.Equal(10_290, chat.NextTokens);
        Assert.Equal(0.04116m, chat.NextCost);

        // FoxMem leaves out old messages past the limit, so the cost stops rising there.
        chat.Draft = new string('a', 16_000);
        api.History = [];
        Assert.Equal(16_700, chat.NextTokens);
    }

    [Theory]
    [InlineData("small", "Checked")]
    [InlineData(null, "Unchecked")]
    public async Task SendsMemoriesOnlyAfterTheUserAgrees(string? localModel, string expected)
    {
        var api = new StubApi { Online = [OpenAi], Active = localModel };
        var chat = await OpenOnlineAsync(api, false);
        await chat.OfferMemoriesAsync();
        // The warning says so if no local model can check the memories.
        Assert.Equal(new MemoryOffer(HasLocalModel: localModel is not null, IsWaiting: false), chat.MemoryOffer);
        Assert.Equal(OnlineMemoryUse.Off, chat.OnlineMemories);
        Assert.False(chat.CanSend);

        chat.CancelMemories();
        await chat.SendAsync(NoRender);
        var tokens = chat.NextTokens;
        await chat.OfferMemoriesAsync();
        await chat.AcceptMemoriesAsync(NoRender);
        Assert.Single(api.Requests);
        Assert.Equal(tokens + OnlineLimits.MemoryTokens, chat.NextTokens);

        await chat.RegenerateAsync(NoRender);
        chat.StopMemories();
        Assert.Contains("Earlier replies may repeat", chat.Status);
        await chat.RegenerateAsync(NoRender);
        Assert.Equal(["Off", expected, "Off"], api.MemoryUse);
    }

    [Theory]
    [InlineData("new")]
    [InlineData("local")]
    [InlineData("provider")]
    [InlineData("other")]
    public async Task TheUsersAnswerAboutMemoriesDoesNotCarryOver(string action)
    {
        var other = new ChatProviderModel("online:anthropic/model", "Claude");
        var api = new StubApi { Online = [OpenAi, other] };
        var chat = await OpenOnlineAsync(api, false);
        await chat.OfferMemoriesAsync();
        await chat.AcceptMemoriesAsync(NoRender);
        Assert.Equal(OnlineMemoryUse.Unchecked, chat.OnlineMemories);
        await chat.RefreshAsync();
        Assert.Equal(OnlineMemoryUse.Unchecked, chat.OnlineMemories);

        switch (action)
        {
            case "new":
                chat.NewChat();
                await chat.ChangeModelAsync(OpenAi.Id);
                break;
            case "local":
                await chat.ChangeModelAsync("small");
                await chat.ChangeModelAsync(OpenAi.Id);
                break;
            case "provider":
                await chat.ChangeModelAsync(other.Id);
                break;
            default:
                await chat.OpenAsync(Guid.NewGuid());
                break;
        }

        Assert.NotNull(chat.Online);
        Assert.Equal(OnlineMemoryUse.Off, chat.OnlineMemories);
    }

    [Theory]
    [InlineData("send", true)]
    [InlineData("send", false)]
    [InlineData("regenerate", true)]
    [InlineData("edit", false)]
    public async Task AsksAgainIfTheLocalModelIsGone(string action, bool agree)
    {
        var api = new StubApi { Online = [OpenAi], Active = "small", CannotCheckMemories = true };
        var chat = await OpenOnlineAsync(api, action != "send");
        await chat.OfferMemoriesAsync();
        await chat.AcceptMemoriesAsync(NoRender);
        if (action == "edit")
        {
            chat.EditText = "Changed";
        }

        await (action switch
        {
            "send" => chat.SendAsync(NoRender),
            "regenerate" => chat.RegenerateAsync(NoRender),
            _ => chat.SendEditAsync(NoRender)
        });
        Assert.Equal(new MemoryOffer(HasLocalModel: false, IsWaiting: true), chat.MemoryOffer);
        Assert.Null(chat.Error);
        Assert.StartsWith("Nothing was sent.", chat.Status);
        Assert.DoesNotContain("assistant", api.SavedRoles);
        Assert.Equal(0, api.Replacements);

        await (agree ? chat.AcceptMemoriesAsync(NoRender) : chat.DeclineMemoriesAsync(NoRender));
        Assert.Null(chat.MemoryOffer);
        Assert.Equal("Reply", chat.Messages[^1].Content);
        Assert.Equal(["Checked", agree ? "Unchecked" : "Off"], api.MemoryUse);
        Assert.Equal(action == "edit" ? "Changed" : chat.LastQuestion!.Content, chat.LastQuestion!.Content);
    }

    [Fact]
    public async Task AWaitingMessageCanStayUnsent()
    {
        var api = new StubApi { Online = [OpenAi], Active = "small", CannotCheckMemories = true };
        var chat = await OpenOnlineAsync(api, false);
        await chat.OfferMemoriesAsync();
        await chat.AcceptMemoriesAsync(NoRender);
        await chat.SendAsync(NoRender);
        chat.CancelMemories();
        Assert.Null(chat.MemoryOffer);
        Assert.True(chat.HasUnansweredPrompt);
        Assert.Single(api.Requests);
    }

    [Fact]
    public async Task TheSettingThatAlwaysSendsMemoriesSkipsTheQuestions()
    {
        var api = new StubApi { Online = [OpenAi], Limits = new(new(), 0, ["openai"]) };
        var chat = await OpenOnlineAsync(api, false);
        Assert.Equal(OnlineMemoryUse.Always, chat.OnlineMemories);
        await chat.SendAsync(NoRender);
        Assert.Equal(["Always"], api.MemoryUse);

        await chat.ChangeModelAsync("small");
        Assert.Equal(OnlineMemoryUse.Off, chat.OnlineMemories);
        // The question about going online says that memories go too.
        await chat.ChangeModelAsync(OpenAi.Id);
        Assert.True(chat.AlwaysSendsMemories(OnlineModel.Parse(chat.PendingModel!.Id)!));
    }

    [Fact]
    public async Task SavesWhichMemoriesWereSentWithEachReply()
    {
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var api = new StubApi { Online = [OpenAi], Sent = string.Join(',', ids) };
        var chat = await OpenOnlineAsync(api, false);
        await chat.SendAsync(NoRender);
        Assert.Equal(ids, api.SavedMessages[^1]["memories"]!.AsArray().Select(id => id!.GetValue<Guid>()));

        api = new StubApi { Online = [OpenAi], Sent = "none" };
        chat = await OpenOnlineAsync(api, false);
        await chat.SendAsync(NoRender);
        Assert.Empty(api.SavedMessages[^1]["memories"]!.AsArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaysThatMemoriesWereSentEvenIfTheReplyIsNotSaved(bool regenerate)
    {
        var api = new StubApi
        {
            Online = [OpenAi],
            Sent = Guid.NewGuid().ToString(),
            ChatStatus = HttpStatusCode.BadGateway,
            ErrorType = "online_provider_error"
        };
        var chat = await OpenOnlineAsync(api, regenerate);
        await (regenerate ? chat.RegenerateAsync(NoRender) : chat.SendAsync(NoRender));
        Assert.Contains("OpenAI may already have received 1 memory", chat.Status);
    }

    private static readonly Func<Task> NoRender = () => Task.CompletedTask;

    /// <summary>Opens a chat of about 44,000 tokens, which is close to the limit of 50,000.</summary>
    private static Task<ChatViewModel> OpenLongAsync(StubApi api, int messages = 11)
    {
        api.History = [.. Enumerable.Range(1, messages).Select(i => new ChatMessageDto(i,
            i % 2 == 1 ? "user" : "assistant", $"Message {i}".PadRight(10_000), DateTimeOffset.UnixEpoch, false))];
        return OpenOnlineAsync(api, false);
    }

    [Fact]
    public async Task AsksBeforeSummarisingALongChatAndThenSendsTheMessage()
    {
        var api = new StubApi { Online = [OpenAi] };
        var chat = await OpenLongAsync(api, 10);
        Assert.True(chat.CanOfferSummary);
        await chat.SendAsync(NoRender);
        Assert.False(chat.SummaryOffer!.IsManual);
        Assert.False(chat.CanSend || chat.CanEdit || chat.CanRegenerate);
        Assert.Empty(api.Requests);
        Assert.Equal(0, api.Summaries);

        await chat.AcceptSummaryAsync(NoRender);
        Assert.Null(chat.Error);
        Assert.Null(chat.SummaryOffer);
        Assert.Equal((1, 8), (api.Summaries, chat.Summary!.Through));
        // The summary goes in place of the messages that it covers.
        var sent = Assert.Single(api.Requests)["messages"]!.AsArray();
        Assert.Equal(["system", "user", "assistant", "user"], sent.Select(m => m!["role"]!.GetValue<string>()));
        Assert.StartsWith("Message 9", sent[1]!["content"]!.GetValue<string>());
        Assert.Contains("- Nut: 88 Nm", GetSystemText(api.Requests[0]));
        Assert.Contains("they are right wherever they differ", GetSystemText(api.Requests[0]));
        Assert.Equal(12, chat.Messages.Count);
        Assert.InRange(chat.NextTokens, 8_000, 9_000);
        Assert.Equal(0.25m, chat.ChatCost);

        await chat.CorrectSummaryAsync("It is 98 Nm");
        chat.Draft = "Next";
        await chat.SendAsync(NoRender);
        Assert.Contains("It is 98 Nm", GetSystemText(api.Requests[1]));

        // Local models have not been tested with summaries, so they get the messages.
        await chat.ChangeModelAsync("small");
        Assert.Null(chat.Summary);
        Assert.True(chat.HasSummary);
        chat.Draft = "Local";
        await chat.SendAsync(NoRender);
        Assert.DoesNotContain("88 Nm", GetSystemText(api.Requests[2]));
        Assert.Equal(16, api.Requests[2]["messages"]!.AsArray().Count);
        Assert.Equal(1, api.Summaries);
    }

    [Theory]
    [InlineData(LongChatMode.Summarise, false, 1, false)]
    [InlineData(LongChatMode.Summarise, true, 0, true)]
    [InlineData(LongChatMode.Ask, false, 0, true)]
    [InlineData(LongChatMode.LeaveOut, false, 0, false)]
    public async Task FollowsTheSettingForLongChats(LongChatMode mode, bool budgetUsed, int summaries, bool asks)
    {
        var api = new StubApi { Online = [OpenAi], Limits = new(new(MonthlyBudget: 10, LongChats: mode), budgetUsed ? 10 : 0) };
        var chat = await OpenLongAsync(api, 10);
        await chat.SendAsync(NoRender);
        Assert.Equal(summaries, api.Summaries);
        Assert.Equal(asks, chat.SummaryOffer is not null);
        Assert.Equal(asks ? 0 : 1, api.Requests.Count);
        if (budgetUsed)
        {
            // The question said that the budget is used up, so agreeing covers the summary and the message.
            await chat.AcceptSummaryAsync(NoRender);
            Assert.Equal((1, 1), (api.Summaries, api.Requests.Count));
            Assert.Equal(["true", "true"], api.OverBudget);
        }
    }

    [Fact]
    public async Task AVeryLongChatAlwaysAsks()
    {
        var api = new StubApi { Online = [OpenAi], Limits = new(new(LongChats: LongChatMode.Summarise), 0) };
        var chat = await OpenLongAsync(api, 30);
        await chat.SendAsync(NoRender);
        Assert.NotNull(chat.SummaryOffer);
        Assert.True(chat.SummaryPlan!.Batches.Count > 1);
        Assert.Equal(0, api.Summaries);
    }

    [Fact]
    public async Task AsksOnceMoreWhenMessagesWouldBeLeftOut()
    {
        var api = new StubApi { Online = [OpenAi] };
        var chat = await OpenLongAsync(api, 10);
        await chat.SendAsync(NoRender);
        Assert.False(chat.IsOverLimit);
        await chat.DeclineSummaryAsync(NoRender);
        Assert.Single(api.Requests);

        async Task SendLongAsync()
        {
            chat.Draft = new string('b', 16_000);
            await chat.SendAsync(NoRender);
        }

        await SendLongAsync();
        Assert.Null(chat.SummaryOffer);
        await SendLongAsync();
        Assert.NotNull(chat.SummaryOffer);
        Assert.True(chat.IsOverLimit);
        await chat.DeclineSummaryAsync(NoRender);
        await SendLongAsync();
        Assert.Null(chat.SummaryOffer);
        Assert.Equal(0, api.Summaries);
        Assert.Null(chat.Summary);
    }

    [Fact]
    public async Task AFailedSummaryKeepsTheMessageWaiting()
    {
        var api = new StubApi { Online = [OpenAi], SummaryStatus = HttpStatusCode.BadGateway };
        var chat = await OpenLongAsync(api, 10);
        await chat.SendAsync(NoRender);
        await chat.AcceptSummaryAsync(NoRender);
        Assert.Equal(new SummaryOffer(false, "Refused."), chat.SummaryOffer);
        Assert.Null(chat.Summary);
        Assert.Empty(api.Requests);
        Assert.False(chat.IsBusy || chat.IsSummarising);

        api.SummaryStatus = HttpStatusCode.OK;
        await chat.AcceptSummaryAsync(NoRender);
        Assert.NotNull(chat.Summary);
        Assert.Single(api.Requests);
    }

    [Fact]
    public async Task StoppingASummaryAsksAgain()
    {
        var api = new StubApi { Online = [OpenAi] };
        var chat = await OpenLongAsync(api, 10);
        await chat.SendAsync(NoRender);
        await chat.AcceptSummaryAsync(() =>
        {
            chat.Stop();
            return Task.CompletedTask;
        });
        Assert.Equal("Summary stopped. OpenAI may still charge you for it.", chat.SummaryOffer!.Error);
        Assert.Empty(api.Requests);

        // Another model may not need a summary, so the question goes and Retry can ask again.
        await chat.ChangeModelAsync("small");
        Assert.Null(chat.SummaryOffer);
        await chat.RetryAsync(NoRender);
        Assert.Single(api.Requests);
    }

    [Fact]
    public async Task SummarisingByHandSendsNothingElse()
    {
        var api = new StubApi { Online = [OpenAi] };
        var chat = await OpenLongAsync(api, 6);
        chat.OfferSummary();
        await chat.DeclineSummaryAsync(NoRender);
        Assert.Null(chat.SummaryOffer);
        chat.OfferSummary();
        await chat.AcceptSummaryAsync(NoRender);
        Assert.Equal(4, chat.Summary!.Through);
        Assert.Empty(api.Requests);
        Assert.False(chat.CanOfferSummary);
        Assert.True(chat.CanSend);
    }

    [Theory]
    [InlineData(0, "$0.00")]
    [InlineData(0.00001, "less than $0.0001")]
    [InlineData(0.00035, "about $0.0004")]
    [InlineData(0.014, "about $0.01")]
    [InlineData(1234.5, "about $1,234.50")]
    public void DescribesCosts(double dollars, string expected) =>
        Assert.Equal(expected, Money.Describe((decimal)dollars));

    private static async Task<ChatViewModel> OpenOnlineAsync(StubApi api, bool hasHistory)
    {
        if (hasHistory)
        {
            api.History = [new(1, "user", "Hello", DateTimeOffset.UnixEpoch, false),
                new(2, "assistant", "Old reply", DateTimeOffset.UnixEpoch, false)];
        }

        var chat = Create(api);
        await chat.InitializeAsync();
        await chat.OpenAsync(Session.Id);
        await chat.ChangeModelAsync(OpenAi.Id);
        await chat.ConfirmPendingModelAsync();
        chat.Draft = "Hello";
        return chat;
    }

    private static readonly ChatProviderModel OpenAi = new("online:openai/a", "Model A");
    private static readonly ChatProviderModel OtherOpenAi = new("online:openai/b", "Model B");
    private static readonly ChatProviderModel Anthropic = new("online:anthropic/c", "Model C");

    private static async Task<ChatViewModel> SendAsync(StubApi api, string text = "Hello")
    {
        var chat = Create(api);
        await chat.InitializeAsync();
        await chat.OpenAsync(Session.Id);
        chat.Draft = text;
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
        return new ChatViewModel(new ChatApiClient(client), new ModelApiClient(client), new FoxMemApiClient(client));
    }

    private sealed class StubApi : HttpMessageHandler
    {
        private ChatSessionDto _session = Session;
        public string? Active { get; init; }
        public string? Loading { get; init; }
        public ChatProviderModel[] Online { get; init; } = [];
        public string[] FailedProviders { get; init; } = [];
        public bool NoLocalModels { get; init; }
        public bool BudgetUsed { get; init; }
        /// <summary>Whether the API finds that no local model can check the memories.</summary>
        public bool CannotCheckMemories { get; init; }
        /// <summary>The IDs of the memories that the API says it sent.</summary>
        public string? Sent { get; init; }
        public List<string> MemoryUse { get; } = [];
        public OnlineLimitStatus Limits { get; init; } = new(new OnlineLimits(MonthlyBudget: 10), 8);
        public HttpStatusCode SummaryStatus { get; set; } = HttpStatusCode.OK;
        public int Summaries { get; private set; }
        public List<string> OverBudget { get; } = [];
        private ChatSummary? _summary;
        public List<string[]> FoxMemHeaders { get; } = [];
        public HttpStatusCode StatusCode { get; init; } = HttpStatusCode.OK;
        public HttpStatusCode ChatStatus { get; init; } = HttpStatusCode.OK;
        public string ErrorType { get; init; } = "";
        public string FinishReason { get; init; } = "stop";
        public bool Stream { get; init; }
        public string Reply { get; init; } = "Reply";
        public string? ReasoningField { get; init; }
        public string? Usage { get; init; }
        public int Omitted { get; init; }
        public bool CutStream { get; init; }
        public HttpStatusCode ReplaceStatus { get; init; } = HttpStatusCode.OK;
        public ChatMessageDto[] History { get; set; } = [];
        public int Replacements { get; private set; }
        public SimilarMemoriesDto Similar { get; init; } = new(null, [], false);
        public MemoryComparisonReport Comparison { get; init; } = new([], false);
        public HttpStatusCode CompareStatus { get; init; } = HttpStatusCode.OK;
        public HttpStatusCode MemoryStatus { get; init; } = HttpStatusCode.OK;
        public Task CompareGate { get; init; } = Task.CompletedTask;
        public int Comparisons { get; private set; }
        public List<string> SimilarChecks { get; } = [];
        public List<JsonNode> SavedMemories { get; } = [];
        public List<string> LearnHeaders { get; } = [];
        public List<bool> SavedPartial { get; } = [];
        public int ModelChanges { get; private set; }
        public List<JsonNode> Requests { get; } = [];
        public List<JsonNode> SavedMessages { get; } = [];
        public List<string> SavedRoles { get; } = [];
        public List<string> SavedContents { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Put && request.RequestUri!.AbsolutePath.EndsWith("/reply"))
            {
                Replacements++;
                var sent = (await request.Content!.ReadFromJsonAsync<JsonNode>(ct))!;
                Assert.Equal(History[^1].CreatedAt, sent["previous"]!.GetValue<DateTimeOffset>());
                if (ReplaceStatus != HttpStatusCode.OK)
                {
                    return new HttpResponseMessage(ReplaceStatus);
                }

                var question = History.Last(m => m.Role == "user");
                var saved = new ChatMessageDto(question.Sequence + 1, "assistant", sent["content"]!.GetValue<string>(),
                    DateTimeOffset.UnixEpoch.AddDays(1), sent["isPartial"]!.GetValue<bool>());
                question = question with { Content = sent["question"]?.GetValue<string>() ?? question.Content };
                History = [.. History.Where(m => m.Sequence < question.Sequence), question, saved];
                return new HttpResponseMessage { Content = JsonContent.Create(saved) };
            }

            if (request.RequestUri!.AbsolutePath.EndsWith("/summary/corrections"))
            {
                var sent = (await request.Content!.ReadFromJsonAsync<JsonNode>(ct))!;
                _summary = _summary! with { Corrections = sent["corrections"]!.GetValue<string>() };
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (request.RequestUri.AbsolutePath.EndsWith("/summary"))
            {
                ct.ThrowIfCancellationRequested();
                OverBudget.Add(request.Headers.GetValues("X-FoxMem-Over-Budget").Single());
                if (SummaryStatus != HttpStatusCode.OK)
                {
                    return new HttpResponseMessage(SummaryStatus)
                    {
                        Content = JsonContent.Create(new { error = new { type = "online_provider_error", message = "Refused." } })
                    };
                }

                Summaries++;
                var plan = ChatSummaryPlan.Create(History.Select(m => new ChatPart(m.Sequence, m.Role, m.Content)),
                    _summary, Limits.Limits.SendTokens)!;
                _summary = new ChatSummary(plan.Through, "- Nut: 88 Nm", "", DateTimeOffset.UnixEpoch, OpenAi.Id, 0.25m);
                return new HttpResponseMessage { Content = JsonContent.Create(_summary) };
            }

            if (request.Method == HttpMethod.Put)
            {
                ModelChanges++;
                _session = _session with
                {
                    Model = (await request.Content!.ReadFromJsonAsync<JsonNode>(ct))!["model"]!.GetValue<string>()
                };
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (request.Method == HttpMethod.Post)
            {
                var sent = (await request.Content!.ReadFromJsonAsync<JsonNode>(ct))!;
                if (request.RequestUri!.AbsolutePath == "/v1/chat/completions")
                {
                    Requests.Add(sent);
                    if (request.Headers.TryGetValues("X-FoxMem-Over-Budget", out var agreed))
                    {
                        OverBudget.Add(agreed.Single());
                    }
                    FoxMemHeaders.Add([.. request.Headers
                        .Where(h => h.Key is "X-FoxMem-Learn" or "X-FoxMem-Online" or "X-FoxMem-Retrieve")
                        .Select(h => $"{h.Key["X-FoxMem-".Length..]}={h.Value.Single()}").Order()]);
                    LearnHeaders.Add(request.Headers.GetValues("X-FoxMem-Learn").Single());
                    if (request.Headers.TryGetValues("X-FoxMem-Online-Memories", out var use))
                    {
                        MemoryUse.Add(use.Single());
                    }
                    if (CannotCheckMemories && MemoryUse.LastOrDefault() == "Checked")
                    {
                        return new HttpResponseMessage(HttpStatusCode.PreconditionRequired)
                        {
                            Content = JsonContent.Create(new { error = new { type = "online_memories_unchecked" } })
                        };
                    }
                    return BudgetUsed && request.Headers.GetValues("X-FoxMem-Over-Budget").Single() != "true"
                        ? new HttpResponseMessage(HttpStatusCode.PreconditionRequired)
                        {
                            Content = JsonContent.Create(new { error = new { type = "online_budget_reached" } })
                        }
                        : CreateReply();
                }

                switch (request.RequestUri.AbsolutePath)
                {
                    case "/api/memories/similar":
                        SimilarChecks.Add(sent["content"]!.GetValue<string>());
                        return new HttpResponseMessage { Content = JsonContent.Create(Similar) };
                    case "/api/memories/compare":
                        Comparisons++;
                        await CompareGate;
                        return new HttpResponseMessage(CompareStatus) { Content = JsonContent.Create(Comparison) };
                    case "/api/memories":
                        if (MemoryStatus == HttpStatusCode.OK)
                        {
                            SavedMemories.Add(sent);
                        }
                        return new HttpResponseMessage(MemoryStatus) { Content = JsonContent.Create(sent) };
                }

                var role = sent["role"]!.GetValue<string>();
                SavedMessages.Add(sent);
                SavedRoles.Add(role);
                SavedContents.Add(sent["content"]!.GetValue<string>());
                SavedPartial.Add(sent["isPartial"]!.GetValue<bool>());
                var message = new ChatMessageDto(History.Length + 1, role,
                    sent["content"]!.GetValue<string>(), DateTimeOffset.UnixEpoch, sent["isPartial"]!.GetValue<bool>());
                History = [.. History, message];
                return new HttpResponseMessage { Content = JsonContent.Create(message) };
            }

            object body = request.RequestUri!.AbsolutePath switch
            {
                "/api/models" => new ModelStatus([], Active, new ModelOptions(), [], 0, 0, Loading != null,
                    Loading == null ? null : new ModelLoad(Loading, DateTimeOffset.UnixEpoch), null, ""),
                "/v1/models" => new ChatModelList(NoLocalModels ? [] : [new("small"), new("large", "Large-Q4.gguf")]),
                "/api/online/limits" => Limits,
                "/api/online/models" => new OnlineModelsDto(Online, FailedProviders),
                "/api/chat-sessions" => new[] { _session },
                _ => new ChatSessionDetailDto(_session, History, _summary)
            };
            var code = request.RequestUri.AbsolutePath == "/api/models" ? StatusCode : HttpStatusCode.OK;
            return new HttpResponseMessage(code) { Content = JsonContent.Create(body, body.GetType()) };
        }

        private HttpResponseMessage CreateReply()
        {
            var reply = CreateReplyCore();
            if (Sent is not null)
            {
                reply.Headers.Add("X-FoxMem-Memories", Sent);
            }
            return reply;
        }

        private HttpResponseMessage CreateReplyCore()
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
            var usage = Usage is null ? null : JsonNode.Parse(Usage);
            var reply = new { choices = new[] { new { message, finish_reason = FinishReason } }, usage };
            var response = new HttpResponseMessage { Content = JsonContent.Create(reply) };
            if (Stream)
            {
                var thinking = ReasoningField is null ? "" :
                    "data: {\"choices\":[{\"delta\":{\"" + ReasoningField + "\":\"Private thoughts\"}}]}\n\n";
                response.Content = new StringContent(thinking +
                    "data: {\"choices\":[{\"delta\":{\"content\":\"" + Reply + "\"}}]}\n\n" + (CutStream ? "" :
                    "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"" + FinishReason + "\"}]}\n\n" +
                    (Usage is null ? "" : "data: {\"choices\":[],\"usage\":" + Usage + "}\n\n") +
                    "data: [DONE]\n\n"), System.Text.Encoding.UTF8, "text/event-stream");
            }
            if (Omitted > 0)
            {
                response.Headers.Add("X-FoxMem-Omitted-Messages", Omitted.ToString());
            }
            return response;
        }
    }
}
