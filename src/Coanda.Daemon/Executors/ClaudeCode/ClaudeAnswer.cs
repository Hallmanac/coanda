using System.Text.Json;

namespace Coanda.Daemon.Executors.ClaudeCode;

/// <summary>
/// Finds the answer in a session's final reply: the JSON object the reply ends with. When the reply,
/// trimmed of trailing white space, ends with a run of three or more backticks, that whole run is read
/// as a closing fence and dropped, and the object must end the text before it, so a document fenced as
/// <c>```json</c>, or under a longer fence, still counts as trailing. Nothing searches for the opening
/// fence, so a run of backticks inside one of the object's strings cannot be taken for it. A reply that
/// ends in anything other than a JSON object, inside or outside such a fence, has no answer.
/// </summary>
public static class ClaudeAnswer
{
    private const int FenceLength = 3;

    public static string? Trailing(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply))
        {
            return null;
        }

        string text = WithoutClosingFence(reply.TrimEnd());
        return text.EndsWith('}')
            ? Outermost(text)
            : null;
    }

    /// <summary>The text without the run of three or more backticks it ends with, trimmed again; the text itself when it ends with no such run.</summary>
    private static string WithoutClosingFence(string text)
    {
        int run = text.Length - text.TrimEnd('`').Length;
        return run >= FenceLength
            ? text[..^run].TrimEnd()
            : text;
    }

    /// <summary>
    /// The longest suffix of the text, starting at an opening brace, that parses as one JSON object.
    /// Starts are tried from the last brace backwards, so the first suffix that parses whole is the
    /// outermost object the text ends with: an inner object's suffix carries its parent's closing brace.
    /// </summary>
    private static string? Outermost(string text)
    {
        for (int start = text.LastIndexOf('{'); start >= 0; start = start == 0 ? -1 : text.LastIndexOf('{', start - 1))
        {
            string candidate = text[start..];
            if (IsObject(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static bool IsObject(string candidate)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(candidate);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
