using System;
using System.Globalization;

namespace NovelAIEndpoint;

internal static class NovelAIRequestPolicy
{
    internal static bool IsBroadcast(string lastUser, string assistantPrefill) =>
        lastUser != null && lastUser.TrimStart().StartsWith("Summarize this conversation between ", StringComparison.OrdinalIgnoreCase) &&
        assistantPrefill != null && assistantPrefill.TrimEnd().EndsWith(" had a conversation about", StringComparison.OrdinalIgnoreCase);

    // Only Method Not Allowed is unambiguous without relying on provider error wording.
    internal static bool CacheChatFailure(long status) => status == 405;

    internal static double BackoffSeconds(string retryAfter, DateTimeOffset now, int consecutiveLimits)
    {
        if (long.TryParse(retryAfter, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds))
            return seconds;
        if (DateTimeOffset.TryParseExact(retryAfter, "r", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var date))
            return Math.Max(0, (date - now).TotalSeconds);
        return Math.Min(60, 2 * Math.Pow(2, Math.Min(5, Math.Max(0, consecutiveLimits - 1))));
    }
}
