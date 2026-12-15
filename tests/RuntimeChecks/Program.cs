using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;

// Run in a disposable embedded Mono process, never inside a live save.
internal static class Program
{
    static int count;
    static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception("Failed: " + name);
        count++;
    }

    static int Main(string[] args)
    {
        try
        {
            Run(args[0]);
            Console.WriteLine($"Passed {count} NovelAI Mono integration checks.");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("Runtime checks failed: " + e);
            return 1;
        }
    }

    static void Run(string game)
    {
        var provider = Assembly.LoadFrom(Path.Combine(game, "Plugin Development", "NovelAIEndpoint",
            "bin", "Release", "netstandard2.1", "NovelAIEndpoint.dll"));
        Type Find(string name) => provider.GetType("NovelAIEndpoint." + name, true);
        var client = Find("NovelAIClient");
        var patches = new Harmony("test.silverpine.novelai");
        patches.PatchAll(provider);
        var targets = patches.GetPatchedMethods().ToArray();
        foreach (var target in new[] { "Awake", "Start", "OpenQuickAPISetup", "UpdateCurrentActiveModelLabel",
            "GetChatCompletion", "AnimateText", "AddThingThatHappened", "AddMemory",
            "AskListSelectionQuestion", "DisplayTextNoDialog" })
            Check(targets.Count(m => m.Name == target) == 1, target);
        Check(targets.Length == 10, "only intended patch targets");

        NeuralNPC.SYSTEM_TAG = "<api_system>";
        NeuralNPC.USER_TAG = "<api_user>";
        NeuralNPC.ASSISTANT_TAG = "<api_assistant>";
        var convert = AccessTools.Method(client, "ConvertMessages");
        IList ConvertPrompt(string raw) => (IList)convert.Invoke(null, new object[] { raw });
        string Field(object message, string name) => (string)AccessTools.Field(message.GetType(), name).GetValue(message);
        var messages = ConvertPrompt("<api_system>Lore<api_user>Hi<api_assistant>Kay: - *Kay smiles.* Emotion: happy" +
            "<api_user>What is \"role\": here?<api_assistant>");
        Check(messages.Count == 4 && Field(messages[0], "role") == "system", "game prompt conversion");
        Check(Field(messages[2], "content") == "Kay: *Kay smiles.*", "assistant history cleanup");
        Check(Field(messages[3], "role") == "user", "empty assistant marker");
        var prefill = ConvertPrompt("<api_user>Write a letter<api_assistant>Dear Kay,");
        Check(prefill.Count == 2 && Field(prefill[1], "content") == "Dear Kay,", "assistant prefill");
        var dash = ConvertPrompt("<api_user>Continue this list<api_assistant>-");
        Check(dash.Count == 2 && Field(dash[1], "content") == "-", "literal continuation prefix");
        var request = Find("NovelAIClient+ChatRequest");
        var payload = Activator.CreateInstance(request, true);
        AccessTools.Field(request, "messages").SetValue(payload, messages);
        var json = StringSerializationAPI.SerializeCompact(request, payload);
        var roles = AccessTools.Method(Find("NovelAIRequestPolicy"), "CountRoles");
        Check((int)roles.Invoke(null, new object[] { json }) == messages.Count, "actual FullSerializer roles");
        Check(json.Contains("\"stream\":true") && json.Contains("\"enable_thinking\":false"), "request options");
        var models = Find("NovelAIClient+ModelsResponse");
        var parsed = StringSerializationAPI.Deserialize(models, "{\"data\":[{\"id\":\"xialong-v1\"}]}");
        var data = (IList)AccessTools.Field(models, "data").GetValue(parsed);
        Check(data.Count == 1 && Field(data[0], "id") == "xialong-v1", "model list");
        var retryPath = Path.Combine(game, "BepInEx", "plugins", "DialogueReplyRetry", "DialogueReplyRetry.dll");
        if (!File.Exists(retryPath)) return;
        var retry = Assembly.LoadFrom(retryPath);
        var diagnostics = retry.GetType("DialogueReplyRetry.TransportDiagnostics", true);
        AccessTools.Method(diagnostics, "Install").Invoke(null, new object[] { patches });
        Check(patches.GetPatchedMethods().Count(m => m.DeclaringType == client) == 2, "retry hooks");
        Check(AccessTools.Property(Find("NovelAIClient+NovelAIRequestException"), "ResponseCode").PropertyType ==
            typeof(long), "retry response status");
    }
}
