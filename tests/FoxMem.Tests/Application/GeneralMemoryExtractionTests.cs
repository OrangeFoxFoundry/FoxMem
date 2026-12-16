using FoxMem.Application.Memory;
using Xunit;

namespace FoxMem.Tests.Application;

public sealed class GeneralMemoryExtractionTests
{
    private readonly GeneralMemoryExtractionPolicy _policy =
        new();

    [Theory]
    [InlineData(
        "equipment.3d_printer",
        "semantic",
        "I own a Creality Ender-3 V3.",
        "User owns a Creality Ender-3 V3.")]
    [InlineData(
        "travel.oslo",
        "episodic",
        "I visited Oslo in February.",
        "User visited Oslo in February.")]
    [InlineData(
        "workflows.testing",
        "procedural",
        "I always run tests before committing.",
        "User runs tests before committing.")]
    public void Validate_AcceptsDynamicMemorySubjects(
        string subject,
        string type,
        string message,
        string content)
    {
        var candidate = new GeneralMemoryCandidate(
            subject,
            content,
            type,
            ["example", "test"],
            message,
            0.8);

        var result = _policy.Validate(message, candidate);

        Assert.NotNull(result);
        Assert.Equal(subject, result.Subject);
        Assert.Equal(type, result.Type);
        Assert.Equal(content, result.Content);
        Assert.Equal(message, result.Evidence);
    }

    [Theory]
    [InlineData("subject")]
    [InlineData("type")]
    [InlineData("evidence")]
    [InlineData("importance")]
    [InlineData("secret")]
    public void Validate_RejectsInvalidCandidates(
        string invalidField)
    {
        const string message = "I own a Creality Ender-3 V3.";

        var candidate = new GeneralMemoryCandidate(
            "equipment.3d_printer",
            "User owns a Creality Ender-3 V3.",
            "semantic",
            ["3d printing", "creality"],
            message,
            0.8);

        candidate = invalidField switch
        {
            "subject" => candidate with
            {
                Subject = "invalid/subject"
            },

            "type" => candidate with
            {
                Type = "unknown"
            },

            "evidence" => candidate with
            {
                Evidence = "I own a Creality K1."
            },

            "importance" => candidate with
            {
                Importance = 1.5
            },

            "secret" => candidate with
            {
                Content = "User's password is example."
            },

            _ => throw new ArgumentOutOfRangeException(
                nameof(invalidField))
        };

        Assert.Null(_policy.Validate(message, candidate));
    }

    [Theory]
    [InlineData("My API key is an example.")]
    [InlineData("My password is an example.")]
    public void CanProcess_RejectsCredentialRelatedMessages(
        string message)
    {
        Assert.False(_policy.CanProcess(message));
    }
}
