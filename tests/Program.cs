using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NovelAIEndpoint;

internal static class Program
{
    private static readonly string[] Others = { "Rosalyn", "Edgar", "Gareth" };
    private static int Passed;

    private static void Main()
    {
        // Historical validator regressions are kept for comparison only;
        // DialogueGuard is excluded from the production plugin assembly.
        // Valid initial speech must never be guessed to be narration.
        Accept("Hello there. *Kay smiles.*", "Hello there. *Kay smiles.*");
        Accept("*Kay smiles.* Hello there.", "*Kay smiles.* Hello there.");
        Accept("Kay:*Kay smiles.* Hello!", "*Kay smiles.* Hello!");
        Accept("Kay: *Kay smiles.* Hello!", "*Kay smiles.* Hello!");
        Accept("*Kay:* *Kay smiles.* Hello!", "*Kay smiles.* Hello!");
        Accept("**Kay:** *Kay smiles.* Hello!", "*Kay smiles.* Hello!");
        Accept("Kay: ** ** *Kay smiles.* Hello!", "*Kay smiles.* Hello!");
        Accept("Kay: - - - *Kay smiles.* Hello!", "*Kay smiles.* Hello!");
        Accept("Kay: - Hello!", "Hello!");
        Accept("Rosalyn's shop is across the road.", "Rosalyn's shop is across the road.");
        Accept("Rosalyn says hello whenever I visit.", "Rosalyn says hello whenever I visit.");
        Accept("*Kay points at Rosalyn's shop.* Shall we go?",
            "*Kay points at Rosalyn's shop.* Shall we go?");
        Accept("*Kay waves to Rosalyn.*", "*Kay waves to Rosalyn.*");
        Accept("*Kay shows you the sign. You see a flower on it.*",
            "*Kay shows you the sign. You see a flower on it.*");
        Accept("You follow the road north to find her.", "You follow the road north to find her.");
        Accept("*Kay wonders if you follow their meaning.*",
            "*Kay wonders if you follow their meaning.*");
        Accept("*Kay recalls the phrase \"you follow them\".*",
            "*Kay recalls the phrase \"you follow them\".*");
        Accept("*Kay smiles.* *They point across the road.* Shall we?",
            "*Kay smiles.* *They point across the road.* Shall we?");
        Accept("Day to you. *Kay turns away.*", "Day to you. *Kay turns away.*");

        Reject("Hello! *Kay waves.", "unbalanced action markers");
        Reject("Kay smiles.* Hello!", "unbalanced action markers");
        Reject("*Kay smiles.* Hello! *", "unbalanced action markers");
        Reject(@"*Kay smiles.\* Hello!", "escaped action marker");
        Reject("*Kay smiles.* Hello!**", "empty action span");
        Reject("* * Hello!", "empty action span");
        Reject("**Kay: *Kay smiles.* Hello!", "unbalanced speaker-label markup");
        Reject("Rosalyn: Hello!", "non-active speaker label");
        Reject("Hello! **Rosalyn:** Who's this?", "non-active speaker label");
        Reject("*Kay waves.*\nRosalyn : Hello!", "non-active speaker label");
        Reject("*Kay starts walking, and you follow them.*", "invented player action");
        Reject("*You enter the shop.*", "invented player action");
        Reject("*Kay points. You then nod.*", "invented player action");
        Reject("*Rosalyn looks up and smiles.* Hello!", "invented other-character action");
        Reject("*Kay waves, and Rosalyn replies.*", "invented other-character action");
        Reject("*Edgar follows Kay.*", "invented other-character action");
        Reject("", "empty response");
        Reject("Kay:", "empty response");

        // Exact continuation mode owns its opening star in the assistant prefill.
        Accept("Kay smiles.* Hello!", "Kay smiles.* Hello!", true);
        Reject("Kay smiles. Hello!", "unbalanced action markers", true);

        const string reported = @"Kay: *Kay smiles, and nods. Great! Come on, then. Rosalyn's shop is just across the road. She's the herbalist in town, and a good friend of mine. She'll be happy to meet you. They start walking, and you follow them. They lead you to a wooden building with a sign that says* Rosalyn's Herbs and Remedies. They open the door, and a bell rings. Inside, you see a cozy room with shelves full of jars, bottles, and bundles of dried plants. There's a counter with a register, and a door that leads to the back. A female fox with red fur and green eyes is standing behind the counter, arranging some flowers in a vase. She looks up as you enter, and smiles.\* Oh, Kay! Hello! And who is this? *She looks at you with curiosity and kindness.*\*";
        Reject(reported, "escaped action marker");
        Reject(reported.Replace(@"\*", "*"), "invented player action");
        // Fixing the punctuation alone cannot make a multi-character turn safe.
        Reject("*Kay smiles.* Great! Come on, then. *They start walking, and you follow them.*",
            "invented player action");
        Accept("*Kay smiles and points across the road.* Rosalyn's shop is over there. Would you like to meet her?",
            "*Kay smiles and points across the road.* Rosalyn's shop is over there. Would you like to meet her?");

        // First-attempt checks above remain strict. Only the final response
        // gets the permissive policy, retaining the reason for its warning.
        FinalAttempt("Kay: - Hello! *Kay waves.", "Hello! *Kay waves.",
            "unbalanced action markers");
        FinalAttempt(@"Kay: *Kay smiles.\* Hello!", @"*Kay smiles.\* Hello!",
            "escaped action marker");
        FinalAttempt("*You follow Kay.*", "*You follow Kay.*", "invented player action");
        FinalAttempt("*Rosalyn smiles.*", "*Rosalyn smiles.*", "invented other-character action");
        FinalAttempt("Rosalyn: Hello!", "Rosalyn: Hello!", "non-active speaker label");
        FinalAttempt("**Kay: Hello!", "**Kay: Hello!", "unbalanced speaker-label markup");
        FinalAttempt("Hello!**", "Hello!**", "empty action span");
        FinalAttempt("Kay smiles. Hello!", "Kay smiles. Hello!", "unbalanced action markers", true);
        FinalAttempt("Kay smiles.* Hello!", "Kay smiles.* Hello!", "", true);
        FinalAttempt("Kay: *Kay waves.* Hello!", "*Kay waves.* Hello!", "");
        // No fallback to the first attempt or to role-boundary-only text:
        // this API receives the current response after local stops.
        FinalAttempt("", "", "empty response");
        FinalAttempt(" \t", "", "empty response");
        FinalAttempt("Kay:", "", "empty response");
        FinalAttempt("Kay: - - ", "", "empty response");

        Metadata("Hello!\n  Emotion: happy", "Hello!", "happy");
        Metadata("Hello! Emotion: thinking", "Hello!", "thinking");
        Metadata("Emotion: happy", "", "happy");
        Metadata("Emotion: ___", "", "");
        Metadata("Hello. [Emotion: worried]", "Hello.", "worried");
        Metadata("Hello. (Emotion: neutral)", "Hello.", "neutral");
        Metadata("Hello. *Emotion: happy*", "Hello.", "happy");
        Metadata("Hello. **Emotion:** happy", "Hello.", "happy");
        Metadata("Hello. **Emotion: happy**", "Hello.", "happy");
        Metadata("*Kay smiles. Emotion: happy* Hello!", "*Kay smiles.* Hello!", "happy");
        Metadata("Hello! Emotion: happy. See you later.", "Hello!  See you later.", "happy");
        Metadata("After hearing the rumor, Kay said: \"Wonderful! Emotion: happy\".",
            "After hearing the rumor, Kay said: \"Wonderful!\".", "happy");
        Metadata("*Kay smiles.* I feel happy.", "*Kay smiles.* I feel happy.", "");
        Metadata("Emotion: physically pleasured", "", "physically pleasured");
        Metadata("Emotion: very worried", "", "very worried");
        Metadata("First. Emotion: sad\nSecond. Emotion: happy", "First.\nSecond.", "happy");
        Metadata("{\"emotion\":\"happy\"}", "{\"emotion\":\"happy\"}", "");
        Metadata("Emotion: happy.", "", "happy");
        Metadata("Hello. Emotion: \"happy\"", "Hello.", "happy");
        Metadata("Hello. Emotion: 'worried'", "Hello.", "worried");
        Metadata("Hello. Emotion: **happy**", "Hello.", "happy");
        Metadata("Hello. Emotion: *happy*", "Hello.", "happy");
        Metadata("*Kay nods.* Emotion: happy *She smiles.*", "*Kay nods.*  *She smiles.*", "happy");
        Metadata("**Emotion:** happy *Kay nods.*", "*Kay nods.*", "happy");
        Metadata("Hello. [Emotion: sad] [Emotion: happy]", "Hello.", "happy");
        Reply("Hello.\nEmotion: happy", "Hello.", "happy");
        Reply("Hello.\nMira: Bye.\nEmotion: sad", "Hello.", "");
        Reply("Hello.\nEmotion: happy\nMira: Bye.\nEmotion: sad", "Hello.", "happy");
        Reply("ASSISTANT: Hello.\nEmotion: happy", "Hello.", "happy");
        Reply("No abuser: just Joann: here. Ann: Bye", "No abuser: just Joann: here. ", "");
        Reply("Hello.\r\nOther text", "Hello.", "");
        Reply("Hello.USER: Not mine. Emotion: sad", "Hello.", "");
        Reply("Hello.<api_user>Not mine.", "Hello.", "");
        Reply("ASSISTANT: ", "", "");

        var cache = new EmotionHintCache();
        var kay = new object();
        var mira = new object();
        DateTime now = new DateTime(2026, 9, 9, 12, 0, 0, DateTimeKind.Utc);
        void Set(string hint) => cache.Complete(kay, cache.Begin(kay), hint, now);
        Set("happy");
        CacheResult(cache.Take(mira, now), "");
        CacheResult(cache.Take(kay, now), "happy");
        CacheResult(cache.Take(kay, now), "");
        Set("sad");
        Set("");
        CacheResult(cache.Take(kay, now), "");
        Set("sad");
        Set("happy");
        CacheResult(cache.Take(kay, now), "happy");
        Set("happy");
        CacheResult(cache.Take(kay, now.AddMinutes(4)), "");
        var old = cache.Begin(kay);
        var current = cache.Begin(kay);
        Check(!cache.IsCurrent(kay, old) && cache.IsCurrent(kay, current));
        CacheResult(cache.Take(kay, now), "");
        cache.Complete(kay, current, "happy", now);
        cache.Complete(kay, old, "sad", now);
        CacheResult(cache.Take(kay, now), "happy");
        var invalidated = cache.Begin(kay);
        cache.Clear();
        Check(!cache.IsCurrent(kay, invalidated));
        cache.Complete(kay, invalidated, "sad", now);
        CacheResult(cache.Take(kay, now), "");

        // Production no longer runs the legacy actor/formatting classifier.
        // Every nonempty reply passes cosmetic cleanup without semantic tests.
        Clean("Kay: *Kay smiles.* *Mira nods back.*", "*Kay smiles.* *Mira nods back.*");
        Clean("*Mira dips her head in greeting.*", "*Mira dips her head in greeting.*");
        Clean("*A visitor arrives.*", "*A visitor arrives.*");
        Clean("*You follow Kay.*", "*You follow Kay.*");
        Clean("Hello! *Kay smiles.", "Hello! *Kay smiles.");
        Clean("Kay smiles.* Hello!", "Kay smiles.* Hello!");
        Clean("Kay:*Kay smiles.* Hello!", "*Kay smiles.* Hello!");
        Clean("Kay: - - ** ** *Kay smiles.*", "*Kay smiles.*");
        Clean("Kay: ** ** *Kay smiles.*", "*Kay smiles.*");
        Clean("Kay: ** - ** — *Kay smiles.*", "*Kay smiles.*");
        Clean("*Kay pauses—then smiles.* Hello!", "*Kay pauses—then smiles.* Hello!");
        Clean("Hello there.", "Hello there.");
        Clean("Kay: - - ", "");
        Clean("**Kay:** *Kay smiles.*", "*Kay smiles.*");
        Clean(" - ** — Kay: – ** - *Kay smiles.*", "*Kay smiles.*");
        Clean("*Kay:", "*Kay:");
        Clean("Kay: -5 degrees.", "-5 degrees.");
        Check(DialogueTextCleanup.History("Kay: - ** — ** - *Hi.*") == "Kay: *Hi.*");
        Check(DialogueTextCleanup.History("Kay: -5 degrees.") == "Kay: -5 degrees.");
        Check(DialogueTextCleanup.Display("**Kay:** *Kay smiles.*") == "**Kay:** *Kay smiles.*");
        Check(DialogueTextCleanup.History("Kay: ** ** *Kay smiles.*") == "Kay: *Kay smiles.*");
        Check(DialogueTextCleanup.History("**Kay:** *Kay smiles.*") == "**Kay:** *Kay smiles.*");
        Check(DialogueTextCleanup.Display("Kay: - - *A.* *B.* Hi!") == "Kay: *A. B.* Hi!");
        Check(DialogueTextCleanup.History("- *A.*\r\nKay: — Hi!") == "*A.*\r\nKay: Hi!");
        Clean("**Kay: *Kay smiles.*", "**Kay: *Kay smiles.*");
        Clean("Kay: Emotion: happy", "Emotion: happy"); // Metadata handled separately.
        Clean("", "");
        Clean("Kay:", "");
        Clean("*Kay waits for your reply. Mira glances between you and Kay.*",
            "*Kay waits for your reply. Mira glances between you and Kay.*");
        Clean("*Kay looks up. Mira nods in response.* Hello. *Kay waits. Mira glances at the door.*",
            "*Kay looks up. Mira nods in response.* Hello. *Kay waits. Mira glances at the door.*");

        string groupPolicy = DialogueTurnPolicy.Build("Kay", new[] { "Kay", "Mira", " mira ", "" });
        Check(groupPolicy.Contains("Generate only Kay's contribution to this turn."));
        Check(groupPolicy.Contains("Other conversation participants: Mira (not a speaker for this generated turn)."));
        Check(groupPolicy.Contains("Other listed conversation NPCs may only make brief, observable, nonverbal reactions"));
        Check(groupPolicy.Contains("Only Kay may speak in this response."));
        Check(groupPolicy.Contains("Every spoken word must belong to Kay."));
        Check(groupPolicy.Contains("they do not need a separate pair from adjacent actions."));
        Check(groupPolicy.Contains("Do not write, quote, or paraphrase another NPC's speech, even inside asterisks or narration."));
        Check(groupPolicy.Contains("Keep only Kay's spoken words outside narration spans."));
        Check(groupPolicy.Contains("Consecutive actions and permitted reactions may share one pair across sentences or a change of actor."));
        Check(groupPolicy.Contains("Do not close and reopen it between consecutive actions."));
        Check(groupPolicy.Contains("Close the span before spoken dialogue or the end of the response; open a new span if narration resumes."));
        Check(!groupPolicy.Contains("Enclose each entire reaction"));
        Check(!groupPolicy.Contains("Torren"));
        Check(groupPolicy.Contains("unlisted character react"));
        Check(DialogueTurnPolicy.Build("Kay", null).Contains("Other conversation participants: none established."));
        Check(DialogueTurnPolicy.Build("Kay", null).Contains("Only Kay may speak in this response."));
        Check(groupPolicy.Contains("Every spoken sentence belongs to Kay, regardless of which character was most recently mentioned in narration."));
        Check(groupPolicy.Contains("brief, optional nonverbal reactions"));
        Check(groupPolicy.Contains("Do not generate their replies, including quotations inside asterisks."));
        Check(groupPolicy.Contains("These are text-generation boundaries, not events in the story."));
        Check(groupPolicy.Contains("Characters should not interrupt, silence, or redirect one another merely to satisfy these instructions."));
        Check(groupPolicy.Contains("*Kay gestures toward Mira, who nods in greeting.* This is Mira."));
        Check(!groupPolicy.Contains("Elian") && !groupPolicy.Contains("shop") && !groupPolicy.Contains("Silent participants"));
        string soloPolicy = DialogueTurnPolicy.Build("Kay", new[] { "kay", " Kay ", "" });
        Check(soloPolicy.Contains("Other conversation participants: none established."));
        Check(soloPolicy.Contains("*Kay looks up and nods in greeting.* Hello there."));
        Check(!soloPolicy.Contains("Mira") && !soloPolicy.Contains("gestures toward"));
        string multiPolicy = DialogueTurnPolicy.Build("Kay", new[] { "Kay", "Mira", "Gareth", "mira" });
        Check(multiPolicy.Contains("Other conversation participants: Mira, Gareth (not speakers for this generated turn)."));
        Check(!multiPolicy.Contains("Other conversation participants: Kay"));
        Check(DialogueTurnPolicy.Build("", null).Contains("Generate only the active NPC's contribution to this turn."));
        string close = DialogueTurnPolicy.ClosingCue("Kay");
        Check(close == "Write only Kay's immediate reaction. For a simple exchange, a few sentences are enough. " +
            "Respect the scene's word limit. React to what the player just did. " +
            "If your last warning or question still stands, give the player a chance to answer.");
        const string instruction = "Summarize this conversation between Kay and Mira in one sentence.";
        const string prefill = "Sure. Kay and Mira had a conversation about";
        Check(NovelAIRequestPolicy.IsBroadcast(instruction, prefill));
        Check(NovelAIRequestPolicy.IsBroadcast(instruction, prefill + " "));
        Check(!NovelAIRequestPolicy.IsBroadcast("Write a letter", prefill));
        Check(!NovelAIRequestPolicy.IsBroadcast(instruction, prefill + " supper. What happened next?"));
        Check(!NovelAIRequestPolicy.IsBroadcast(instruction, ""));
        foreach (long status in new long[] {400, 401, 403, 404, 422, 429, 502})
            Check(!NovelAIRequestPolicy.CacheChatFailure(status));
        Check(NovelAIRequestPolicy.CacheChatFailure(405));
        var receiptTime = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        Check(NovelAIRequestPolicy.BackoffSeconds("12", receiptTime, 1) == 12);
        Check(NovelAIRequestPolicy.BackoffSeconds(receiptTime.AddSeconds(20).ToString("r"), receiptTime, 1) == 20);
        Check(NovelAIRequestPolicy.BackoffSeconds(null, receiptTime, 1) == 2);
        Check(NovelAIRequestPolicy.BackoffSeconds("bad", receiptTime, 2) == 4);
        Check(NovelAIRequestPolicy.BackoffSeconds(null, receiptTime, 12) == 60);
        const string chunk = "data: {\"choices\":[{\"delta\":{\"content\":\"hello\"}}]}\n\n";
        const string finish = "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n";
        Check(NovelAIChatStream.Read(chunk + finish).Text == "hello");
        Check(NovelAIChatStream.Read(chunk + "data: [DONE]\n").Text == "hello");
        Check(NovelAIChatStream.Read(chunk + finish + "data: {\"choices\":[]}\n\ndata: [DONE]").FinishReason == "stop");
        Check(NovelAIChatStream.Read(": keep-alive\r\n\r\ndata: {\"choices\":\r\ndata: [{\"text\":\"OK\",\"finish_reason\":\"length\"}]}\r\n").Text == "OK");
        Check(NovelAIChatStream.Read(finish).Text == "");
        InvalidStream(chunk);
        InvalidStream(chunk + "data: {\"error\":{\"message\":\"interrupted\"}}\n\ndata: [DONE]");
        InvalidStream(chunk + "data: {broken}\n\ndata: [DONE]");
        InvalidStream(chunk + "event: error\n\ndata: [DONE]");
        InvalidStream(chunk + "data: {\"choices\":[{\"finish_reason\":\"error\"}]}\n\n");
        InvalidStream("data: [DONE]");
        Check(NovelAIChatStream.Read("\uFEFF" + chunk + "data:[DONE]").Text == "hello");
        Check(NovelAIChatStream.Read(chunk + "data: {\"choices\":[{\"delta\":{\"content\":null},\"finish_reason\":\"stop\"}]}").Text == "hello");
        InvalidStream(chunk + "data: {\"choices\":[{\"delta\":{\"content\":true}}]}\n\ndata:[DONE]");
        InvalidStream(chunk + "data: {\"choices\":[{\"error\":{\"message\":\"private\"}}]}\n\ndata: [DONE]");
        InvalidStream(chunk + "data: {\"choices\":[{\"delta\":{\"error\":\"private\"}}]}\n\ndata: [DONE]");
        InvalidStream(chunk + "data: {\"choices\":[{\"finish_reason\":\"ERROR\"}]}\n\n");
        InvalidStream(chunk + "data: {\"choices\":[null]}\n\ndata:[DONE]");
        Check(NovelAIChatStream.ReadCompletion("{\"choices\":[{\"text\":\" test \"}]}") == " test ");
        Check(NovelAIChatStream.ReadCompletion("{\"choices\":[{\"message\":{\"content\":\"hello\"}}]}") == "hello");
        foreach (var body in new[] { "", "[]", "{}", "{\"choices\":[]}", "{\"choices\":[null]}",
            "{\"choices\":[{\"text\":\"private\",\"finish_reason\":\"error\"}]}",
            "{\"error\":\"private\",\"choices\":[{\"text\":\"partial\"}]}" })
        {
            try { NovelAIChatStream.ReadCompletion(body); }
            catch (System.IO.InvalidDataException ex) when (!ex.Message.Contains("private")) { Passed++; continue; }
            throw new Exception("Accepted a damaged text completion.");
        }
        // The inputs mirror the game's order. Help belongs in its existing
        // instruction slots, including when the last assistant text is a prefill.
        var history = new List<NovelAIPrompt.Message> {
            new() {role="system", content="Write dialogue for Kay. Lore.\n\nBegin dialog."},
            new() {role="user", content="Location: town. Player: Hello."},
            new() {role="assistant", content="Kay: Hello there."},
            new() {role="user", content="Player: And now? (Kay's turn.) (No more than 100 words.)"}
        };
        NovelAIPrompt.ApplyInstructions(history, true, "", groupPolicy, close);
        Check(history.Count == 4 && history[0].role == "system" && history[0].content.StartsWith("Write dialogue for Kay. Lore."));
        Check(history[0].content.Contains(groupPolicy) && history[0].content.EndsWith("Begin dialog."));
        Check(history[1].content == "Location: town. Player: Hello." && history[2].content == "Kay: Hello there.");
        Check(history[3].content == "Player: And now? (Kay's turn.) (No more than 100 words.)\n\n(" + close + ")");
        string flattened = NovelAIPrompt.BuildCompletionPrompt(history);
        Check(flattened.EndsWith("ASSISTANT:\n") && flattened.IndexOf(groupPolicy) == flattened.LastIndexOf(groupPolicy));
        var summary = new List<NovelAIPrompt.Message> {
            new() {role="user", content=instruction}, new() {role="assistant", content=prefill}
        };
        NovelAIPrompt.ApplyInstructions(summary, false, "root ::= [a-z]+", "", "");
        Check(summary.Count == 2 && summary[0].content.Contains("root ::=") && summary[0].content.EndsWith(instruction));
        Check(summary[1].content == prefill && NovelAIPrompt.BuildCompletionPrompt(summary).EndsWith(prefill));
        Check(!summary[0].content.Contains(close));
        RequestChecks();
        Console.WriteLine($"Passed {Passed} dialogue, metadata and API regression checks.");
    }

    private static void Reply(string input, string expected, string expectedHint)
    {
        string output = DialogueTextCleanup.Completion(input, new[] { "\n", "Mira:", "Ann:", "<api_user>" },
            false, false, true, out var hint);
        if (output != expected || hint != expectedHint)
            throw new Exception($"Reply check {Passed + 1} failed: '{output}', hint='{hint}'");
        Passed++;
    }

    private static void RequestChecks()
    {
        Check(NovelAIRequestPolicy.ShouldMigrateKey(true, "", "legacy"));
        Check(!NovelAIRequestPolicy.ShouldMigrateKey(true, "", " sk-or-v1-example"));
        Check(!NovelAIRequestPolicy.ShouldMigrateKey(true, "existing", "legacy"));
        Check(!NovelAIRequestPolicy.ShouldMigrateKey(false, "", "legacy"));
        Check(!NovelAIRequestPolicy.ShouldMigrateKey(true, "", null));
        Check(NovelAIRequestPolicy.IsUsableToken("example-token_123="));
        Check(!NovelAIRequestPolicy.IsUsableToken("sk-or-foreign"));
        Check(!NovelAIRequestPolicy.IsUsableToken("invalid\r\ncredential"));
        Check(!NovelAIRequestPolicy.IsUsableToken("two words"));
        Check(NovelAIRequestPolicy.TopP(float.NaN) == 1 && NovelAIRequestPolicy.TopP(1.1f) == 1);
        Check(NovelAIRequestPolicy.TopP(0.6f) == 0.6f);
        Check(NovelAIRequestPolicy.Temperature(float.PositiveInfinity) == 0.3f);
        Check(NovelAIRequestPolicy.Temperature(0) == 0.1f);
        var now = DateTimeOffset.UtcNow;
        Check(NovelAIRequestPolicy.BackoffSeconds("0", now, 2) == 4);
        Check(NovelAIRequestPolicy.BackoffSeconds(now.AddSeconds(-5).ToString("r"), now, 1) == 2);
        Check(NovelAIRequestPolicy.BackoffSeconds(" 75 ", now, 1) == 75);
        var stops = NovelAIRequestPolicy.ServerStops(new[] { "", null, "\n", ".", "a", "a", new string('z',257),
            "b","c","d","e" }, true);
        Check(string.Join("|", stops) == ".|!|?|\n|a|b|c|d");
        Check(DialogueTextCleanup.Completion("news! And more.", stops, true, false, false, out _) == "news");
        Check(DialogueTextCleanup.Completion("a loaf! And more.", Array.Empty<string>(), true, false, false, out _) == "a loaf");
        var msgs = new List<NovelAIPrompt.Message> {
            new() {role="user", content="Conversation:\n\nQuestion: Which one of these expressions would Kay have in this excerpt?"}
        };
        Check(NovelAIRequestPolicy.IsExpressionRequest(msgs));
        msgs[0].content += "\n\nQuestion: Should she move?";
        Check(!NovelAIRequestPolicy.IsExpressionRequest(msgs));
        Check(DialogueTextCleanup.Completion("Emotion: happy", Array.Empty<string>(), false, true, false, out _) == "Emotion: happy");
        const string json = "{\"messages\":[{\"role\":\"user\",\"content\":\"\\\"role\\\": test\"}]}";
        Check(NovelAIRequestPolicy.CountRoles(json) == 1);
        Check(ReferenceEquals(json, NovelAIRequestPolicy.AddFrequencyPenalty(json, 0)));
        Check(ReferenceEquals(json, NovelAIRequestPolicy.AddFrequencyPenalty(json, float.NaN)));
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("fr-FR");
            Check(NovelAIRequestPolicy.AddFrequencyPenalty(json, 0.4f) == json[..^1] + ",\"frequency_penalty\":0.4}");
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
        string prompt = new string('x', 50000) + "\t\r\n!";
        Check(ReferenceEquals(prompt, NovelAIPrompt.SanitizeContent(prompt)));
        Check(NovelAIPrompt.SanitizeContent("a\0b\r\n\t\0c") == "ab\r\n\tc");
        using var gate = new SemaphoreSlim(0, 1);
        var old = new RequestSession();
        var waiting = old.Enter(gate);
        var cooling = old.Delay(60000);
        old.Invalidate();
        foreach (var task in new[] { waiting, cooling, old.Enter(gate), old.Delay(1) })
        {
            try { task.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult(); }
            catch (InvalidOperationException e) when (e.Message.Contains("settings changed")) { Passed++; continue; }
            throw new Exception("Stale request was not cancelled.");
        }
        gate.Release();
        var fresh = new RequestSession();
        fresh.Enter(gate).WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        Check(gate.CurrentCount == 0);
        gate.Release();
        fresh.Invalidate();
    }

    private static void InvalidStream(string data)
    {
        try { NovelAIChatStream.Read(data); }
        catch (System.IO.InvalidDataException) { Passed++; return; }
        throw new Exception("Accepted a damaged chat stream.");
    }

    private static void Accept(string input, string expected, bool prefill = false)
    {
        string output = DialogueGuard.Prepare(input, "Kay", Others, prefill, out string failure);
        if (output != expected || failure.Length != 0)
            throw new Exception($"Valid dialogue check {Passed + 1} failed: {failure}");
        Passed++;
    }

    private static void Reject(string input, string expectedReason, bool prefill = false)
    {
        string output = DialogueGuard.Prepare(input, "Kay", Others, prefill, out string failure);
        if (output.Length != 0 || failure != expectedReason)
            throw new Exception($"Invalid dialogue check {Passed + 1} failed: {failure}");
        Passed++;
    }

    private static void FinalAttempt(string input, string expected, string expectedReason,
        bool prefill = false)
    {
        string output = DialogueGuard.Prepare(input, "Kay", Others, prefill,
            out string failure, allowInvalid: true);
        if (output != expected || failure != expectedReason)
            throw new Exception($"Final-attempt check {Passed + 1} failed: {failure}");
        Passed++;
    }

    private static void Metadata(string input, string expected, string expectedHint)
    {
        string output = EmotionMetadata.Strip(input, out string hint);
        if (output != expected || hint != expectedHint)
            throw new Exception($"Metadata check {Passed + 1} failed: output={output}, hint={hint}");
        Passed++;
    }

    private static void CacheResult(string actual, string expected)
    {
        if (actual != expected) throw new Exception($"Hint-cache check {Passed + 1} failed.");
        Passed++;
    }

    private static void Clean(string input, string expected) => Check(DialogueTextCleanup.Clean(input, "Kay") == expected);

    private static void Check(bool result)
    {
        if (!result) throw new Exception($"Cleanup/policy check {Passed + 1} failed.");
        Passed++;
    }
}
