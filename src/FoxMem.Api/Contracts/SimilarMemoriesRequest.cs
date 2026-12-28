namespace FoxMem.Api.Contracts;

/// <summary>The text of a memory that is not saved yet. Model is only used to look for conflicts.</summary>
public sealed record SimilarMemoriesRequest(string? Content, string? Model = null)
{
    public Dictionary<string, string[]> Validate()
    {
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrWhiteSpace(Content))
        {
            errors["content"] = ["Content is required."];
        }
        else if (Content.Length > 16000)
        {
            errors["content"] = ["Content is too long."];
        }

        if (Model?.Length > 256)
        {
            errors["model"] = ["Model is too long."];
        }

        return errors;
    }
}
