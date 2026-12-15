using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace NovelAIEndpoint;

// Offline prototype. Call before ApplyInstructions, passing the game's actual
// turn owner and player name. It can abstain for an entire turn or a single facet.
internal static class DialogueFactSelector
{
    private const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static bool Has(string text, string pattern) => Regex.IsMatch(text, pattern, I);
    private sealed class Fact
    {
        public string Owner, Text;
        public Fact(string owner, string text) { Owner = owner; Text = text; }
        public string Label => (Owner == "" ? "World" : Owner) + ": ";
    }
    private enum Facet { Direction, Price, Home, Frequency, Purpose }
    private static readonly HashSet<string> Stop = new HashSet<string>(
        ("this that here there where which point please from want goes going trying left right looking across " +
         "road street have just tonight what charge much need could would should your their onto still there " +
         "them trying like know hear said home whom come does with tell these those night direction way " +
         "into been morning mean maybe building place again thanks asking can you the and for are was how " +
         "get find reach out why your mine tell trying point please could able from").Split(' '));

    private static HashSet<string> Terms(string text) => new HashSet<string>(
        Regex.Matches(text.ToLowerInvariant(), @"\b[a-z]{3,}\b").Cast<Match>()
            .Select(m => m.Value).Where(w => !Stop.Contains(w)).Select(w => w.TrimEnd('s')));

    private static IEnumerable<Facet> Intents(string question)
    {
        if (Has(question, @"\b(?:where|how far)\b.{0,45}\b(?:you live|your (?:home|cabin|house)|from here to your)\b")) yield return Facet.Home;
        else if (Has(question, @"\b(?:where (?:is|are)|where's|point .{0,40}out|how (?:do|can) I (?:find|get)|which way|how do I reach)\b")) yield return Facet.Direction;
        if (Has(question, @"\b(?:how much|what.{0,30}(?:charge|cost|price)|nightly rate)\b")) yield return Facet.Price;
        if (Has(question, @"\b(?:how often|how frequently|how many times)\b")) yield return Facet.Frequency;
        if (Has(question, @"\b(?:why|what brings you|what do you come .{0,20}for)\b") &&
            Has(question, @"\b(?:come|town|trip|journey|visit|travel|here|brings)\b")) yield return Facet.Purpose;
    }

    private static bool Fits(Facet intent, string t)
    {
        switch (intent)
        {
            case Facet.Direction: return Has(t, @"\b(?:across|opposite|beside|next to|north|south|east|west|behind|between|left of|right of)\b");
            case Facet.Price: return Has(t, @"\b(?:gold|coins?|coppers?|silver pieces?)\b") && Has(t, @"\b(?:\d+|one|two|five|ten|twenty|fifty|hundred|free)\b");
            case Facet.Home: return Has(t, @"\b(?:lives?|resides?|his home|her home|their home|his cabin|her cabin|their cabin)\b");
            case Facet.Frequency: return Has(t, @"\b(?:daily|weekly|monthly|every|(?:once|twice|times) (?:a|per|each))\b");
            case Facet.Purpose: return Has(t, @"\b(?:to (?:supply|sell|deliver|buy|collect|trade|visit|help|work)|because|in order to)\b");
            default: return false;
        }
    }

    private static IEnumerable<Fact> Sentences(string owner, string line)
    {
        foreach (string part in Regex.Split(line.Trim(), @"(?<=[.!?])\s+"))
            if (part.Length >= 10 && part.Length <= 300 && !part.Contains("<") && !part.Contains("*") &&
                !Has(part, @"\b(?:instructions?|ignore previous|POV)\b"))
                yield return new Fact(owner, part);
    }

    private static List<Fact> Sources(IReadOnlyList<NovelAIPrompt.Message> messages, string active, out string location)
    {
        var facts = new List<Fact>();
        location = "";
        var currentCard = new List<Fact>();
        foreach (var msg in messages)
        {
            if (msg.role == "system")
            {
                int begin = msg.content.IndexOf("Knowledge Base:", StringComparison.Ordinal);
                if (begin < 0) continue;
                var lore = msg.content.Substring(begin + "Knowledge Base:".Length);
                int end = lore.IndexOf("Begin dialog.", StringComparison.Ordinal);
                if (end >= 0) lore = lore.Substring(0, end);
                string owner = "";
                bool roster = false;
                foreach (string raw in lore.Split('\n'))
                {
                    string line = raw.Trim();
                    if (line.StartsWith("These are the other characters") || line.StartsWith("These are other characters")) { roster = true; continue; }
                    if (line.StartsWith("Name: ")) { owner = line.Substring(6).Trim(); roster = true; continue; }
                    if (line.StartsWith("Character description: ") && owner.Length > 0)
                        facts.AddRange(Sentences(owner, line.Substring("Character description: ".Length)));
                    else if (!roster && line.Length > 0)
                        facts.AddRange(Sentences("", line));
                }
            }
            if (msg.role != "user") continue;
            bool inCard = false;
            foreach (string raw in msg.content.Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("Current location: ")) location = Regex.Split(line.Substring(18), @"(?<=[.!?])\s+")[0].TrimEnd('.');
                if (line == "This is the character description of " + active + ":")
                { currentCard.Clear(); inCard = true; continue; }
                int traits = line.IndexOf("Personality:", StringComparison.Ordinal);
                if (inCard && traits > 0) line = line.Substring(0, traits).Trim();
                if (line.Length == 0 || line.Contains(":") || line.StartsWith("Write a single paragraph")) inCard = false;
                if (inCard) currentCard.AddRange(Sentences(active, line));
            }
        }
        facts.AddRange(currentCard);
        return facts;
    }

    // Split only conventional positive biographical clauses. Keep qualifications
    // and negation attached when cutting a sentence would risk changing its sense.
    private static string Detail(Fact fact, Facet facet)
    {
        string sentence = fact.Text;
        if (facet != Facet.Direction && facet != Facet.Price &&
            !Has(sentence, @"\b(?:never|not|unless|except|used to|formerly|only if|no longer|if|sometimes|instead)\b"))
        {
            var bits = Regex.Split(sentence.TrimEnd('.'), @",\s+(?:and\s+)?|(?=\bto (?:supply|deliver|sell|trade|collect|buy)\b)",
                I).Select(x => x.Trim()).Where(x => x.Length > 0 && Fits(facet, x)).ToArray();
            if (bits.Length == 1) return bits[0].TrimEnd('.') + ".";
        }
        return sentence;
    }

    private static string Speech(string content, string name)
    {
        var match = Regex.Matches(content, @"(?:^|\n)" + Regex.Escape(name) + @":[ \t]*([^\r\n]*)");
        return match.Count == 0 ? "" : Regex.Replace(match[match.Count - 1].Groups[1].Value,
            @"\([^()]*\)|\*[^*]*\*", " ").Trim();
    }

    internal static string[] Select(IReadOnlyList<NovelAIPrompt.Message> messages, string active, string player, bool multi)
    {
        if (messages.Count == 0 || string.IsNullOrWhiteSpace(active) || string.IsNullOrWhiteSpace(player)) return Array.Empty<string>();
        int last = messages.Count - 1;
        if (messages[last].role == "assistant") last--;
        if (last < 0 || messages[last].role != "user") return Array.Empty<string>();
        string question = Speech(messages[last].content, player);
        var facets = Intents(question).ToArray();
        if (facets.Length == 0) return Array.Empty<string>();
        var facts = Sources(messages, active, out var location);
        var now = Terms(question);
        // If the question names a different subject, the active character's
        // personal card is not evidence about that subject's schedule or habits.
        bool otherSubject = facts.Select(f => f.Owner).Append(player)
            .Where(n => n.Length > 0 && n != active).Distinct()
            .Any(n => Has(question, @"\b(?:does|did|is|are|do|has|have|often|frequently|why)\s+" + Regex.Escape(n) + @"\b"));
        // An explicit, newly priced item takes precedence over conversation
        // history. A bare “what do you charge?” can still use the prior topic.
        var item = Regex.Match(question, @"\b(?:for|price of|cost of)\s+([^?,.!;]+)", I);
        var requestedItem = Terms(item.Success ? item.Groups[1].Value : "");
        var recent = Terms(string.Join(" ", messages.Take(last).Reverse().Take(3)
            .Where(m => m.role == "user" || m.role == "assistant")
            .Select(m => Speech(m.content, m.role == "user" ? player : active))));
        var result = new List<string>();
        foreach (var facet in facets)
        {
            if (otherSubject && facet != Facet.Direction) continue;
            var ranked = facts.Where(f => Fits(facet, f.Text) &&
                (facet != Facet.Price || requestedItem.Count == 0 || requestedItem.Overlaps(Terms(f.Text))) &&
                (facet == Facet.Direction || f.Owner == active)).Select(f => {
                    var words = Terms(f.Text);
                    int currentHits = now.Count(words.Contains), priorHits = recent.Count(words.Contains);
                    if (facet == Facet.Direction && now.Count > 0 && currentHits == 0) priorHits = 0;
                    int anchor = currentHits * 5 + priorHits;
                    if (facet == Facet.Price && Has(question, @"\b(?:night|nightly)\b") && Has(f.Text, @"\b(?:night|nightly)\b")) anchor += 5;
                    return new { Fact = f, Score = anchor };
                }).Where(x => x.Score > 0 || (facet != Facet.Price && facet != Facet.Direction))
                .GroupBy(x => x.Fact.Owner + "|" + x.Fact.Text).Select(g => g.First())
                .OrderByDescending(x => x.Score).Take(2).ToArray();
            if (ranked.Length == 0 || (ranked.Length == 2 && ranked[0].Score == ranked[1].Score)) continue;
            var f = ranked[0].Fact;
            string label = multi && facets.Length > 1 ? $"{f.Label}{facet} — " : f.Label;
            string line = label + (multi ? Detail(f, facet) : f.Text);
            if (!result.Contains(line) && line.Length <= 240) result.Add(line);
            if (!multi && result.Count > 0) break;
            if (multi && facet == Facet.Direction && location.Length > 0 && location.Length <= 100 &&
                Has(question, @"\b(?:here|there|it)\b") && result.Count > 0)
                result.Insert(0, "Current location: " + location + ".");
            if (result.Count >= 3) break;
        }
        return result.Take(3).ToArray();
    }
}
