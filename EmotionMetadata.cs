using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace NovelAIEndpoint;

internal static class EmotionMetadata
{
    // Explicit metadata only, not ordinary descriptions of feelings. Limit
    // the value to a word or a short emotion phrase so following dialogue
    // cannot be swallowed by a greedy "rest of line" replacement.
    private static readonly Regex Label = new Regex(
        @"(?<![\p{L}\p{N}_])Emotion[ \t]*:[ \t]*(?:(?<colonStars>\*{1,2})[ \t]*)?" +
        @"(?<quote>[""'])?(?<value>(?:(?:very|slightly|somewhat|physically)[ \t]+)?[\p{L}][\p{L}-]{0,39}|_+)(?(quote)\k<quote>)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string Strip(string text) => Strip(text, out _);

    internal static string Strip(string text, out string hint)
    {
        hint = "";
        if (!MayContain(text)) return text ?? "";
        Match match = Label.Match(text);
        if (!match.Success) return text;
        var clean = new StringBuilder(text.Length);
        int cursor = 0;
        // Use original source indices and copy each surviving slice once.
        for (; match.Success; match = match.NextMatch())
        {
            hint = match.Groups["value"].Value.Trim();
            int start = match.Index;
            int end = match.Index + match.Length;
            string colonStars = match.Groups["colonStars"].Value;
            if (colonStars.Length > 0 && end + colonStars.Length <= text.Length &&
                text.Substring(end, colonStars.Length) == colonStars) end += colonStars.Length;
            int left = start;
            while (left > 0 && (text[left - 1] == ' ' || text[left - 1] == '\t')) left--;
            int right = end;
            while (right < text.Length && (text[right] == ' ' || text[right] == '\t')) right++;
            // Remove balanced wrappers around the metadata, never the star
            // that closes a real action beginning earlier in the sentence.
            if (left > 0 && right < text.Length &&
                ((text[left - 1] == '[' && text[right] == ']') ||
                 (text[left - 1] == '(' && text[right] == ')') ||
                 (text[left - 1] == '{' && text[right] == '}')))
            {
                start = left - 1;
                end = right + 1;
            }
            else
            {
                int stars = left;
                while (stars > 0 && text[stars - 1] == '*') stars--;
                int starCount = left - stars;
                if (starCount > 0 && starCount <= 2 && stars >= cursor &&
                    (stars == 0 || char.IsWhiteSpace(text[stars - 1]) || text[stars - 1] == ':'))
                {
                    // **Emotion:** happy already consumed the label's close.
                    bool closedAtColon = colonStars.Length == starCount;
                    bool closedAtEnd = !closedAtColon && right + starCount <= text.Length &&
                        text.Substring(right, starCount) == new string('*', starCount);
                    if (closedAtColon || closedAtEnd)
                    {
                        start = stars;
                        if (closedAtEnd) end = right + starCount;
                    }
                }
            }
            // A label's own sentence punctuation is not an empty extra sentence.
            if (end < text.Length && text[end] == '.') end++;
            while (start > 0 && (text[start - 1] == ' ' || text[start - 1] == '\t') &&
                (end == text.Length || "\r\n\"')]}*".IndexOf(text[end]) >= 0)) start--;
            if (start > cursor) clean.Append(text, cursor, start - cursor);
            cursor = end;
        }
        string result = clean.Append(text, cursor, text.Length - cursor).ToString().Trim();
        if (!result.Any(char.IsLetterOrDigit)) result = "";
        // Metadata is untrusted. Only a short plain phrase may enter the
        // separate expression prompt; never pass markup/instructions through.
        if (!Regex.IsMatch(hint, @"\A[A-Za-z][A-Za-z -]{0,63}\z")) hint = "";
        return result;
    }

    internal static bool MayContain(string text) => !string.IsNullOrEmpty(text) &&
        text.IndexOf(':') >= 0 && text.IndexOf("emotion", StringComparison.OrdinalIgnoreCase) >= 0;

}

// Ephemeral, per-owner and consumed once. No save serialization and no static
// dictionary retaining destroyed NPCs. Locking also protects queued calls.
internal sealed class EmotionHintCache
{
    private sealed class Entry
    {
        internal string Hint = "";
        internal DateTime CreatedUtc;
    }
    private ConditionalWeakTable<object, Entry> entries = new();
    private readonly object gate = new();

    internal void Clear()
    {
        lock (gate) entries = new ConditionalWeakTable<object, Entry>();
    }

    // An old queued reply must not overwrite a newer turn's hint for the
    // same NPC, even if the earlier request completes after a manual retry.
    internal object Begin(object owner)
    {
        lock (gate)
        {
            entries.Remove(owner);
            var turn = new Entry();
            entries.Add(owner, turn);
            return turn;
        }
    }

    internal void Complete(object owner, object turn, string hint, DateTime now)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(owner, out var entry) || !ReferenceEquals(entry, turn)) return;
            if (string.IsNullOrWhiteSpace(hint)) { entries.Remove(owner); return; }
            entry.Hint = hint;
            entry.CreatedUtc = now;
        }
    }

    internal bool IsCurrent(object owner, object turn)
    {
        lock (gate) return entries.TryGetValue(owner, out var entry) && ReferenceEquals(entry, turn);
    }

    internal string Take(object owner, DateTime now)
    {
        if (owner == null) return "";
        lock (gate)
        {
            if (!entries.TryGetValue(owner, out var entry) || entry.Hint.Length == 0) return "";
            entries.Remove(owner);
            return now >= entry.CreatedUtc && now - entry.CreatedUtc <= TimeSpan.FromMinutes(3)
                ? entry.Hint : "";
        }
    }
}
