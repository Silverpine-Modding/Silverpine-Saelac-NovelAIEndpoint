using System;
using System.Globalization;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace NovelAIEndpoint;

internal static class NovelAIRequestPolicy
{
    internal static float Temperature(float value) =>
        float.IsNaN(value) || float.IsInfinity(value) ? 0.3f : Math.Max(0.1f, value);
    internal static float TopP(float value) => value > 0f && value <= 1f ? value : 1f;

    internal static bool IsExpressionRequest(List<NovelAIPrompt.Message> messages)
    {
        for (int i = messages.Count - 1; i >= 0; --i)
            if (messages[i].role == "user")
            {
                const string question = "Question: ";
                const string prefix = "Which one of these expressions would ";
                string text = messages[i].content;
                int index = text.LastIndexOf(question, StringComparison.OrdinalIgnoreCase);
                int start = index < 0 ? 0 : index + question.Length;
                return string.Compare(text, start, prefix, 0, prefix.Length, StringComparison.OrdinalIgnoreCase) == 0;
            }
        return false;
    }

    internal static string[] ServerStops(string[] stops, bool broadcast)
    {
        var result = new List<string>(8);
        if (broadcast) { result.Add("."); result.Add("!"); result.Add("?"); }
        foreach (string stop in stops)
        {
            if (string.IsNullOrEmpty(stop) || stop.Length > 256 || result.Contains(stop)) continue;
            result.Add(stop);
            if (result.Count == 8) break;
        }
        return result.ToArray();
    }
    private static bool IsOpenRouterKey(string key) =>
        key?.TrimStart().StartsWith("sk-or-", StringComparison.OrdinalIgnoreCase) == true;

    internal static bool IsUsableToken(string token)
    {
        if (string.IsNullOrEmpty(token) || IsOpenRouterKey(token)) return false;
        foreach (char c in token)
            if (c < '!' || c > '~') return false;
        return true;
    }

    internal static bool ShouldMigrateKey(bool selected, string encrypted, string legacy) =>
        selected && string.IsNullOrWhiteSpace(encrypted) &&
        IsUsableToken(legacy?.Trim());

    // Only used on compact JSON objects just produced by our serializers.
    // Avoid parsing and reprinting the entire context for a single number.
    internal static string AddFrequencyPenalty(string json, float penalty)
    {
        if (!(penalty > 0f && penalty <= 1f)) return json;
        if (json.Length < 2 || json[0] != '{' || json[json.Length - 1] != '}')
            throw new InvalidOperationException("Invalid NovelAI request object.");
        string field = (json.Length == 2 ? "" : ",") + "\"frequency_penalty\":" +
            penalty.ToString("R", CultureInfo.InvariantCulture);
        return json.Insert(json.Length - 1, field);
    }

    internal static int CountRoles(string json)
    {
        const string key = "\"role\":";
        int count = 0;
        for (int pos = 0; (pos = json.IndexOf(key, pos, StringComparison.Ordinal)) >= 0; pos += key.Length)
            ++count;
        return count;
    }

    internal static string ErrorMessage(long status) => status switch
    {
        <= 0 => "NovelAI connection failed before a response was received.",
        400 or 422 => $"NovelAI rejected the generation parameters (HTTP {status}).",
        401 => "The NovelAI access token is invalid or expired.",
        402 or 403 => $"This NovelAI account cannot make this request (HTTP {status}).",
        429 => "NovelAI rate-limited the request.",
        >= 500 => $"NovelAI is temporarily unavailable (HTTP {status}).",
        _ => $"NovelAI request failed (HTTP {status})."
    };

    internal static bool IsBroadcast(string lastUser, string assistantPrefill) =>
        lastUser != null && lastUser.TrimStart().StartsWith("Summarize this conversation between ", StringComparison.OrdinalIgnoreCase) &&
        assistantPrefill != null && assistantPrefill.TrimEnd().EndsWith(" had a conversation about", StringComparison.OrdinalIgnoreCase);

    // Only Method Not Allowed is unambiguous without relying on provider error wording.
    internal static bool CacheChatFailure(long status) => status == 405;

    internal static double BackoffSeconds(string retryAfter, DateTimeOffset now, int consecutiveLimits)
    {
        retryAfter = retryAfter?.Trim();
        if (long.TryParse(retryAfter, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds) && seconds > 0)
            return seconds;
        if (DateTimeOffset.TryParseExact(retryAfter, "r", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var date) && date > now)
            return (date - now).TotalSeconds;
        return Math.Min(60, 2 * Math.Pow(2, Math.Min(5, Math.Max(0, consecutiveLimits - 1))));
    }
}

// State is valid only for one selection of provider, model and credential.
// Configuration changes invalidate queued/cooling work, not a live HTTP request
// which Unity must finish disposing on the game thread.
internal sealed class RequestSession
{
    private readonly CancellationTokenSource source = new();
    private readonly CancellationToken token;
    internal bool Validated { get; set; }
    internal bool ChatUnsupported { get; set; }
    internal bool LoggedChat { get; set; }
    internal bool LoggedText { get; set; }
    internal double ValidateAfter { get; set; }

    internal RequestSession() => token = source.Token;
    internal void Invalidate()
    {
        source.Cancel();
        source.Dispose();
    }
    internal void Check()
    {
        if (token.IsCancellationRequested)
            throw new InvalidOperationException("NovelAI settings changed while this request was pending.");
    }
    internal async Task Enter(SemaphoreSlim gate)
    {
        Check();
        try { await gate.WaitAsync(token); }
        catch (OperationCanceledException) { Check(); throw; }
    }
    internal async Task Delay(int milliseconds)
    {
        Check();
        try { await Task.Delay(milliseconds, token); }
        catch (OperationCanceledException) { Check(); throw; }
    }
}
