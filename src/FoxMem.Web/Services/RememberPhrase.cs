using System.Text.RegularExpressions;

namespace FoxMem.Web.Services;

/// <summary>
/// Finds requests to save a memory, such as "please remember that...". A match only makes FoxMem ask, so an extra one
/// costs a click. Text is always copied from the message, as rewording it could change a number or a unit.
/// </summary>
public static partial class RememberPhrase
{
    /// <summary>
    /// Returns the text to save, an empty string when the message only points at an earlier one ("save this"), or null
    /// when it does not ask for anything to be saved.
    /// </summary>
    public static string? Find(string message)
    {
        message = message.Replace("\r\n", "\n");
        var starts = FindSentences(message);

        for (var i = 0; i < starts.Count; i++)
        {
            var opening = Opening().Match(message, starts[i]);
            var start = opening.Index + opening.Length;

            if (List().Match(message, start) is { Success: true } list)
            {
                return message[(list.Index + list.Length)..].Trim();
            }

            if (Pointer().IsMatch(message, start))
            {
                var before = message[..starts[i]].Trim();
                return before.Length < 60 && Thanks().IsMatch(before) ? "" : before;
            }

            if (Clause().Match(message, start) is { Success: true } clause)
            {
                return Take(message, starts, i, clause.Index + clause.Length);
            }

            // Without "that", these words are more likely to be part of the task: "Please remember to add tests."
            var match = i == 0 ? Instruction().Match(message, start) : Match.Empty;
            if (!match.Success && (i == 0 || opening.Value.Contains("please", StringComparison.OrdinalIgnoreCase)))
            {
                match = Plain().Match(message, start);
            }

            if (match.Success && !IsQuestion(message, starts, i))
            {
                return Take(message, starts, i, match.Index + match.Length);
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the message asks for nothing except a memory: one sentence, or "save this:" and a list. Regenerate gives
    /// a reply from the model when this is wrong.
    /// </summary>
    public static bool IsOnlyRequest(string message)
    {
        if (Find(message) is null)
        {
            return false;
        }

        message = message.Replace("\r\n", "\n");
        var starts = FindSentences(message);
        var first = 0;

        while (first < starts.Count - 1 && starts[first + 1] < 60 && Thanks().IsMatch(message[..starts[first + 1]]))
        {
            first++;
        }

        if (first == starts.Count - 1)
        {
            return true;
        }

        var opening = Opening().Match(message, starts[first]);
        return List().IsMatch(message, opening.Index + opening.Length) &&
            !Enumerable.Range(first + 1, starts.Count - first - 1).Any(i => IsQuestion(message, starts, i));
    }

    /// <summary>Takes the rest of the paragraph, up to the next question.</summary>
    private static string Take(string message, List<int> starts, int sentence, int from)
    {
        var end = message.IndexOf("\n\n", from, StringComparison.Ordinal);
        end = end < 0 ? message.Length : end;

        for (var i = sentence + 1; i < starts.Count && starts[i] < end; i++)
        {
            if (IsQuestion(message, starts, i))
            {
                end = starts[i];
            }
        }

        var text = message[from..end].Trim();
        // "Can you remember that I like tea?" is a request, not a question to save.
        return IsQuestion(message, starts, sentence) && text.EndsWith('?') ? text.TrimEnd('?', ' ') : text;
    }

    private static bool IsQuestion(string message, List<int> starts, int sentence)
    {
        var end = sentence + 1 < starts.Count ? starts[sentence + 1] : message.Length;
        return message.AsSpan(starts[sentence], end - starts[sentence]).TrimEnd().EndsWith("?");
    }

    private static List<int> FindSentences(string message)
    {
        var starts = new List<int>();
        var isStart = true;

        for (var i = 0; i < message.Length; i++)
        {
            if (message[i] == '\n')
            {
                isStart = true;
            }
            else if (char.IsWhiteSpace(message[i]))
            {
                // A digit after a full stop usually follows an abbreviation, as in "approx. 88 Nm".
                isStart |= i > 0 && message[i - 1] is '.' or '!' or '?' &&
                    !(i + 1 < message.Length && char.IsDigit(message[i + 1]));
            }
            else if (isStart)
            {
                starts.Add(i);
                isStart = false;
            }
        }

        return starts;
    }

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Memory = @"(?:your |my |foxmem's )?memor(?:y|ies)";
    private const string Forget = @"(?:don['’]?t|do not) forget";
    private const string Later = @"(?:\s+(?:please|as a memory|(?:to|in) " + Memory +
        @"|for (?:me|later|next time|the future|future reference)))*";

    [GeneratedRegex(@"\G(?:(?:hey|hi|ok|okay|also|and|oh|so|foxmem|btw|by the way|please|pls|" +
        @"can you|could you|will you|would you|i want you to|i need you to|i['’]d like you to)\b[,\s]*){0,5}", Options)]
    private static partial Regex Opening();

    /// <summary>"Remember this: ..." covers everything that follows, including lists.</summary>
    [GeneratedRegex(@"\G(?:remember|save|store|" + Forget + @"|(?:make|take) a note|(?:save|add|store|commit) to " +
        Memory + @")(?:\s+(?:of\s+)?(?:this|that|the following))?" + Later + @"\s*:\s*(?=\S)", Options)]
    private static partial Regex List();

    [GeneratedRegex(@"\G(?:(?:remember|" + Forget + @"|(?:make|take) a note of)\s+(?:this|that|it)|" +
        @"(?:save|store)\s+(?:this|that)|(?:make|take) a note|(?:add|commit)\s+(?:this|that|it)\s+to " + Memory + @")" + Later +
        @"[ \t]*(?:[.!?,:]|\n|\z)", Options)]
    private static partial Regex Pointer();

    [GeneratedRegex(@"\G(?:(?:remember|" + Forget + @") that(?!\s+(?:time|day|night|conversation|chat)\b)|" +
        @"(?:make|take) a note (?:that|of)|(?:save|add|store|commit)(?: this| it)? to " + Memory + @" that|" +
        @"save that(?=\s+(?:i|i['’]m|my|we|our|the|it|it['’]s)\b))\s+(?=\S)", Options)]
    private static partial Regex Clause();

    [GeneratedRegex(@"\Gremember to\s+(?=\S)", Options)]
    private static partial Regex Instruction();

    [GeneratedRegex(@"\Gremember\s+(?!(?:this|that|to|when|what|where|who|whose|why|how|which|if|whether|me|us|" +
        @"any|anything|something)\b)(?=\w)", Options)]
    private static partial Regex Plain();

    /// <summary>Replies that lead into a request but hold nothing to save, as in "Great, thanks! Save this."</summary>
    [GeneratedRegex(@"\A(?:thanks|thank you|great|perfect|okay|ok|yes|nice|cool|brilliant|good|got it|[\s,.!])*\z",
        Options)]
    private static partial Regex Thanks();
}
