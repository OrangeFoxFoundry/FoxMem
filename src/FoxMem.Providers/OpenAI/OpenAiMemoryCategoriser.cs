using System.Text.Json;
using System.Text.Json.Nodes;
using FoxMem.Application.Memory;
using FoxMem.Core.Models;
using FoxMem.Providers.Abstractions;

namespace FoxMem.Providers.OpenAI;

public sealed class OpenAiMemoryCategoriser : IMemoryCategoriser
{
    private readonly ILlmProvider _provider;
    private readonly MemoryResolverOptions _options;

    public OpenAiMemoryCategoriser(ILlmProvider provider, MemoryResolverOptions options)
    {
        _provider = provider;
        _options = options;
    }

    public async Task<MemoryCategories> SuggestAsync(string content, IReadOnlyList<string> subjects,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(content);

        var request = new JsonObject
        {
            ["model"] = _options.Model,
            ["temperature"] = 0,
            ["max_tokens"] = 512,
            ["stream"] = false,
            ["response_format"] = new JsonObject { ["type"] = "json_object" },
            ["messages"] = MemoryCategoryPrompt.CreateMessages(content, subjects)
        };

        if (_options.EnableThinking is { } enableThinking)
        {
            request["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = enableThinking };
        }

        using var response = await _provider.ChatAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        var choices = document.RootElement.GetProperty("choices");
        if (choices.GetArrayLength() == 0 ||
            !choices[0].TryGetProperty("finish_reason", out var reason) || reason.GetString() != "stop")
        {
            throw new InvalidDataException("The model did not finish its suggestion.");
        }

        return MemoryCategoryPrompt.Read(choices[0].GetProperty("message").GetProperty("content").GetString());
    }
}
