using System.Text.RegularExpressions;
using Engram.Core.Models;
using StoredMemory = Engram.Core.Models.Memory;

namespace Engram.Application.Memory;

public sealed class MemoryExtractionPolicy
{
    public StoredMemory? Validate(
        string userId,
        string originalMessage,
        MemoryCandidate candidate)
    {
        var subject = candidate.Subject?.Trim()
            .ToLowerInvariant();

        var value = candidate.Value?.Trim();

        var evidence = candidate.Evidence;

        if (string.IsNullOrWhiteSpace(subject) ||
            string.IsNullOrWhiteSpace(value) ||
            string.IsNullOrWhiteSpace(evidence))
        {
            return null;
        }

        if (value.Length > 100 ||
            evidence.Length > 1000)
        {
            return null;
        }

        // Evidence must genuinely exist in the user message.
        if (!originalMessage.Contains(
                evidence,
                StringComparison.Ordinal))
        {
            return null;
        }

        // The extracted value must appear in that evidence.
        if (!evidence.Contains(
                value,
                StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return subject switch
        {
            "computer.ram" =>
                CreateRamMemory(userId, value),

            "preferences.programming_language" =>
                CreateLanguageMemory(userId, value),

            "preferences.editor" =>
                CreateEditorMemory(userId, value),

            _ => null
        };
    }

    private static StoredMemory? CreateRamMemory(
        string userId,
        string value)
    {
        var match = Regex.Match(
            value,
            @"^([1-9][0-9]{0,3})\s*GB$",
            RegexOptions.IgnoreCase |
            RegexOptions.CultureInvariant);

        if (!match.Success ||
            !int.TryParse(match.Groups[1].Value, out var gb) ||
            gb > 4096)
        {
            return null;
        }

        return CreateMemory(
            userId,
            "computer.ram",
            $"User has {gb} GB of RAM.",
            ["computer", "hardware", "ram", "memory"]);
    }

    private static StoredMemory? CreateLanguageMemory(
        string userId,
        string value)
    {
        var language = value.ToLowerInvariant() switch
        {
            "c#" => "C#",
            "rust" => "Rust",
            "python" => "Python",
            "javascript" => "JavaScript",
            "typescript" => "TypeScript",
            "java" => "Java",
            "c++" => "C++",
            "go" => "Go",
            "kotlin" => "Kotlin",
            _ => null
        };

        if (language is null)
            return null;

        return CreateMemory(
            userId,
            "preferences.programming_language",
            $"User prefers programming in {language}.",
            ["programming", "language", language]);
    }

    private static StoredMemory? CreateEditorMemory(
        string userId,
        string value)
    {
        var editor = value.ToLowerInvariant() switch
        {
            "rider" or "jetbrains rider" => "Rider",
            "vscode" or "vs code" or
                "visual studio code" => "Visual Studio Code",
            "visual studio" => "Visual Studio",
            "neovim" => "Neovim",
            "vim" => "Vim",
            "emacs" => "Emacs",
            "zed" => "Zed",
            _ => null
        };

        if (editor is null)
            return null;

        return CreateMemory(
            userId,
            "preferences.editor",
            $"User prefers using {editor}.",
            ["programming", "editor", "ide", editor]);
    }

    private static StoredMemory CreateMemory(
        string userId,
        string subject,
        string content,
        string[] tags)
    {
        return new StoredMemory
        {
            UserId = userId,
            Type = MemoryType.Semantic,
            Subject = subject,
            Content = content,
            Tags = tags,
            Importance = 0.8,
            Confidence = 0.8
        };
    }
}