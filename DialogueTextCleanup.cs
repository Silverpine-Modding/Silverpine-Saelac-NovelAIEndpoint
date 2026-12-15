using System;
using System.Text.RegularExpressions;

namespace NovelAIEndpoint;

// Cosmetic cleanup only. Never classify actor behavior or guess missing
// asterisks; quality issues must not create extra generation requests.
internal static class DialogueTextCleanup
{
    private static readonly string[] Roles = { "USER:", "ASSISTANT:", "SYSTEM:" };
    private static readonly char[] SentenceEnds = { '.', '!', '?' };
    private static readonly char[] Dashes = { '-', '\u2013', '\u2014' };
    private static readonly Regex PrefixNoise = new(
        @"(?m)^([^*\r\n:]{1,80}:(?>[ \t]*))?(?>[ \t]*)(?:(?:[-\u2013\u2014](?!\d)|\*\*(?=[ \t]|\r?$))[ \t]*)+");
    private static readonly Regex AdjacentActions = new(@"(?<!\*)\*[ \t]+\*(?!\*)");
    private static readonly Regex Speaker = new(@"\A(?<style>\*{1,2})?(?<name>[^*:\r\n]{1,80}):");

    internal static string History(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        return text.IndexOfAny(Dashes) < 0 && text.IndexOf("**", StringComparison.Ordinal) < 0
            ? text : PrefixNoise.Replace(text, "$1");
    }

    internal static string Display(string text)
    {
        text = History(text);
        return string.IsNullOrEmpty(text) || text.IndexOf('*') < 0 ? text : AdjacentActions.Replace(text, " ");
    }

    // A name like "Ann:" must not truncate "Joann:"; likewise for "user:"
    // in "abuser:". Actual control tokens still match at any offset.
    private static int Boundary(string text, string stop, int end)
    {
        if (string.IsNullOrEmpty(stop) || stop.Length > end) return end;
        bool label = stop[stop.Length - 1] == ':' && char.IsLetterOrDigit(stop[0]);
        int pos = 0;
        while (pos <= end - stop.Length)
        {
            int index = text.IndexOf(stop, pos, end - pos, StringComparison.OrdinalIgnoreCase);
            if (index < 0) break;
            if (!label || index == 0 || (!char.IsLetterOrDigit(text[index - 1]) && text[index - 1] != '_'))
                return index;
            pos = index + 1;
        }
        return end;
    }

    internal static string Completion(string raw, string[] stops, bool broadcast,
        bool expression, bool dialogue, out string hint)
    {
        hint = "";
        if (string.IsNullOrWhiteSpace(raw)) return "";
        const string marker = "ASSISTANT:";
        string trimmed = raw.TrimStart();
        if (trimmed.StartsWith(marker, StringComparison.OrdinalIgnoreCase))
            raw = trimmed.Substring(marker.Length).TrimStart();
        // Filter foreign turns before extracting metadata. A separate line
        // may contain this speaker's hint, so enforce newline stops afterward.
        int end = raw.Length;
        bool whitespaceStops = false;
        foreach (var role in Roles) end = Boundary(raw, role, end);
        foreach (var stop in stops)
        {
            if (string.IsNullOrWhiteSpace(stop)) whitespaceStops = true;
            else end = Boundary(raw, stop, end);
        }
        string output = end == raw.Length ? raw : raw.Substring(0, end);
        if (!expression)
        {
            output = EmotionMetadata.Strip(output, out var extracted);
            if (dialogue) hint = extracted;
        }
        end = output.Length;
        if (whitespaceStops)
            foreach (var stop in stops)
                if (string.IsNullOrWhiteSpace(stop)) end = Boundary(output, stop, end);
        if (broadcast)
        {
            int sentence = output.IndexOfAny(SentenceEnds, 0, end);
            if (sentence >= 0) end = sentence;
        }
        if (end < output.Length && end > 0 && output[end] == '\n' && output[end - 1] == '\r') --end;
        return end == output.Length ? output : output.Substring(0, end);
    }

    internal static string Clean(string output, string activeSpeaker)
    {
        if (string.IsNullOrWhiteSpace(output)) return "";
        output = RemoveSeparators(output);
        if (output.IndexOf(':') < 0) return output;
        Match label = Speaker.Match(output);
        if (label.Success && !string.IsNullOrEmpty(activeSpeaker) &&
            label.Groups["name"].Value.Trim().Equals(activeSpeaker, StringComparison.OrdinalIgnoreCase))
        {
            int end = label.Length;
            string style = label.Groups["style"].Value;
            if (style.Length == 0)
                output = output.Substring(end).TrimStart();
            else if (string.CompareOrdinal(output, end, style, 0, style.Length) == 0)
                output = output.Substring(end + style.Length).TrimStart();
            // Leave malformed label markup alone rather than guessing which
            // asterisk belongs to narration or forcing a retry.
        }
        // Consume mixed runs too, so cleanup cannot leave another removable
        // prefix to accumulate in the next turn. Single action stars survive.
        return RemoveSeparators(output);
    }

    private static string RemoveSeparators(string text)
    {
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == ' ' || c == '\t') i++;
            else if ((c == '-' || c == '\u2013' || c == '\u2014') &&
                (i + 1 == text.Length || !char.IsDigit(text[i + 1]))) i++;
            else if (c == '*' && i + 1 < text.Length && text[i+1] == '*' &&
                (i+2 == text.Length || text[i+2] == ' ' || text[i+2] == '\t')) i += 2;
            else break;
        }
        return i == 0 ? text : text.Substring(i);
    }
}
