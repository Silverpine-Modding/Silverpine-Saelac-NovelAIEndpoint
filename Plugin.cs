using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using KoboldSharp;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using static NovelAIEndpoint.NovelAIPrompt;
using UnityEngine;
using UnityEngine.Networking;

namespace NovelAIEndpoint;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public sealed class Plugin : BaseUnityPlugin
{
    public const string PluginGuid = "com.silverpine.novelai-endpoint";
    public const string PluginName = "NovelAI Endpoint";
    public const string PluginVersion = "1.2.16";

    internal static ManualLogSource Log = null!;
    internal static ConfigEntry<bool> UseNovelAI = null!;
    internal static ConfigEntry<string> Model = null!;
    internal static ConfigEntry<float> RequestDelaySeconds = null!;
    internal static ConfigEntry<float> DialogueFrequencyPenalty = null!;
    internal static ConfigEntry<bool> SendStopSequences = null!;
    internal static ConfigEntry<string> EncryptedApiKey = null!;
    internal static ConfigEntry<bool> SeparateKeyMigrationComplete = null!;
    private static ConfigFile PluginConfig = null!;

    private void Awake()
    {
        Log = Logger;
        PluginConfig = Config;
        UseNovelAI = Config.Bind(
            "Endpoint",
            "Use NovelAI",
            false,
            "Selects NovelAI instead of OpenRouter for Silverpine's hosted API mode.");
        Model = Config.Bind(
            "Endpoint",
            "Model",
            "xialong-v1",
            new ConfigDescription(
                "NovelAI text-generation model. Xialong is NovelAI's " +
                "roleplay-oriented GLM fine-tune; GLM 4.6 is the base model.",
                new AcceptableValueList<string>(
                    "xialong-v1",
                    "glm-4-6")));
        if (Model.Value == "kayra-v1")
            Model.Value = "xialong-v1";
        RequestDelaySeconds = Config.Bind(
            "Endpoint",
            "Delay Between Requests",
            1f,
            "Minimum cooldown in seconds after one NovelAI request completes " +
            "before the next queued request begins.");
        SendStopSequences = Config.Bind(
            "Endpoint",
            "Send Stop Sequences",
            true,
            "Sends a bounded set of Silverpine stop sequences to NovelAI " +
            "text-completion requests. Streaming chat requests enforce " +
            "their stops locally.");
        DialogueFrequencyPenalty = Config.Bind("Endpoint", "Dialogue Frequency Penalty", 0f,
            new ConfigDescription("Optional penalty for repeated tokens in NPC dialogue. " +
                "Zero uses NovelAI's default. This does not set a reply length.",
                new AcceptableValueRange<float>(0f, 1f)));
        EncryptedApiKey = Config.Bind(
            "Authentication",
            "Encrypted API Key",
            "",
            "NovelAI access token encrypted with Silverpine's " +
            "SimpleEncryption format. Enter the token through the game's " +
            "API key field while NovelAI is selected; do not enter plaintext " +
            "in this configuration value.");
        SeparateKeyMigrationComplete = Config.Bind(
            "Authentication",
            "Separate Key Migration Complete",
            false,
            "Internal migration marker that prevents an OpenRouter key from " +
            "being mistaken for a NovelAI token.");

        new Harmony(PluginGuid).PatchAll();
        Log.LogInfo("NovelAI endpoint loaded.");
    }

    internal static string GetNovelAIApiKey()
    {
        string encrypted = EncryptedApiKey.Value?.Trim() ?? "";
        if (encrypted.Length == 0)
            return "";

        try
        {
            return SimpleEncryption.SimpleDecrypt(encrypted).Trim();
        }
        catch (Exception exception)
        {
            Log.LogError(
                "The encrypted NovelAI API key could not be decrypted. " +
                $"Re-enter it in the game settings. {exception.Message}");
            return "";
        }
    }

    internal static void SaveNovelAIApiKey(string token)
    {
        string trimmed = token?.Trim() ?? "";
        string encrypted = trimmed.Length == 0
            ? ""
            : SimpleEncryption.SimpleEncrypt(trimmed);
        if (EncryptedApiKey.Value == encrypted)
            return;

        EncryptedApiKey.Value = encrypted;
        PluginConfig.Save();
    }
}

internal static class ProviderApiKeyManager
{
    private static TMP_InputField ApiKeyInputField = null!;
    private static TMP_InputField.OnChangeEvent SilverpineKeyChanged = null!;
    private static TMP_InputField.OnChangeEvent NovelAIKeyChanged = null!;

    internal static void Attach(SettingsUI settings)
    {
        ApiKeyInputField = Traverse.Create(settings)
            .Field("apiKeyInputField")
            .GetValue<TMP_InputField>();
        SilverpineKeyChanged = ApiKeyInputField.onValueChanged;
        NovelAIKeyChanged = new TMP_InputField.OnChangeEvent();
        NovelAIKeyChanged.AddListener(Plugin.SaveNovelAIApiKey);
        if (Plugin.UseNovelAI.Value)
            ApiKeyInputField.onValueChanged = NovelAIKeyChanged;
    }

    internal static void AfterSettingsLoaded(SettingsUI settings)
    {
        if (!Plugin.SeparateKeyMigrationComplete.Value)
        {
            // Versions through 1.2.5 reused Silverpine's OpenRouter field. If
            // NovelAI was the saved provider, move that value once, then clear
            // it from settings.json so it cannot be sent to OpenRouter later.
            if (Plugin.UseNovelAI.Value &&
                string.IsNullOrEmpty(Plugin.GetNovelAIApiKey()) &&
                !string.IsNullOrWhiteSpace(settings.apiKey))
            {
                Plugin.SaveNovelAIApiKey(settings.apiKey);
                settings.apiKey = "";
                SaveSilverpineConfig(settings);
                Plugin.Log.LogInfo(
                    "Migrated the existing NovelAI token into the plugin's " +
                    "encrypted provider-specific configuration.");
            }

            Plugin.SeparateKeyMigrationComplete.Value = true;
        }

        OnProviderChanged(settings, Plugin.UseNovelAI.Value);
    }

    internal static void OnProviderChanged(
        SettingsUI settings,
        bool novelAISelected)
    {
        if (ApiKeyInputField == null)
            return;
        // Only one provider owns edits. Keep the original event (and its
        // listeners) intact for switching back to Silverpine's API field.
        ApiKeyInputField.onValueChanged = novelAISelected ? NovelAIKeyChanged : SilverpineKeyChanged;
        ApiKeyInputField.SetTextWithoutNotify(
            novelAISelected
                ? Plugin.GetNovelAIApiKey()
                : settings.apiKey ?? "");
    }

    private static void SaveSilverpineConfig(SettingsUI settings)
    {
        Traverse.Create(settings).Method("SaveConfig").GetValue();
    }
}

[HarmonyPatch(typeof(SettingsUI), "Awake")]
internal static class SettingsUIAwakePatch
{
    private const string NovelAILabel = "NovelAI";

    private static void Postfix(SettingsUI __instance)
    {
        try
        {
            MineButton selector = Traverse.Create(__instance)
                .Field("aiProcessingMineButton")
                .GetValue<MineButton>();

            AddNovelAIOption(selector);
            ProviderApiKeyManager.Attach(__instance);
            selector.OnValueChanged += value =>
            {
                bool selected = value == NovelAILabel;
                Plugin.UseNovelAI.Value = selected;
                if (selected)
                {
                    __instance.useAIServer = false;
                    __instance.useAPIModel = true;
                    __instance.apiUrl = NovelAIClient.BaseUrl;
                }
                else
                {
                    __instance.apiUrl = "https://openrouter.ai/api/v1";
                }
                ProviderApiKeyManager.OnProviderChanged(
                    __instance,
                    selected);
            };

        }
        catch (Exception exception)
        {
            Plugin.Log.LogError($"Could not add NovelAI endpoint: {exception}");
        }
    }

    private static void AddNovelAIOption(MineButton selector)
    {
        Traverse selectorFields = Traverse.Create(selector);
        IList options = selectorFields.Field("options").GetValue<IList>();
        Type optionType = typeof(MineButton).GetNestedType(
            "Option",
            BindingFlags.NonPublic)!;
        FieldInfo labelField = AccessTools.Field(optionType, "label");

        foreach (object option in options)
        {
            if ((string)labelField.GetValue(option) == NovelAILabel)
                return;
        }

        object novelAIOption = Activator.CreateInstance(optionType)!;
        labelField.SetValue(novelAIOption, NovelAILabel);

        // Reuse the OpenRouter option's visibility rules so the API-key control
        // appears for NovelAI as well.
        FieldInfo enableField = AccessTools.Field(optionType, "toEnable");
        foreach (object option in options)
        {
            if ((string)labelField.GetValue(option) == "OpenRouter")
            {
                var enabledObjects =
                    (List<GameObject>)enableField.GetValue(option);
                enableField.SetValue(
                    novelAIOption,
                    new List<GameObject>(enabledObjects));
                break;
            }
        }

        options.Add(novelAIOption);
    }
}

[HarmonyPatch(typeof(SettingsUI), "Start")]
internal static class SettingsUIStartPatch
{
    private static void Postfix(SettingsUI __instance)
    {
        try
        {
            ProviderApiKeyManager.AfterSettingsLoaded(__instance);
            if (!Plugin.UseNovelAI.Value)
                return;

            __instance.useAIServer = false;
            __instance.useAPIModel = true;
            __instance.apiUrl = NovelAIClient.BaseUrl;

            MineButton selector = Traverse.Create(__instance)
                .Field("aiProcessingMineButton")
                .GetValue<MineButton>();

            // Silverpine loads and redraws its settings in Start. Restore the
            // provider only after that load, without firing SaveConfig.
            selector.SetValueWithoutNotify("NovelAI");
        }
        catch (Exception exception)
        {
            Plugin.Log.LogError(
                $"Could not restore the NovelAI selection: {exception}");
        }
    }
}

[HarmonyPatch(typeof(APIModelHandler), nameof(APIModelHandler.GetChatCompletion))]
internal static class ChatCompletionPatch
{
    private static bool Prefix(
        GenParams genParams,
        ref Task<APIModelHandler.ChatCompletionsReponse> __result)
    {
        if (!Plugin.UseNovelAI.Value)
            return true;

        __result = NovelAIClient.Generate(genParams);
        return false;
    }
}

[HarmonyPatch(
    typeof(DialogBox),
    "AnimateText",
    new[] { typeof(string), typeof(bool), typeof(Action), typeof(bool) })]
internal static class NovelAIDialogFormattingPatch
{
    private static void Prefix(ref string text)
    {
        if (!Plugin.UseNovelAI.Value || string.IsNullOrEmpty(text))
            return;

        text = EmotionMetadata.Strip(text);

        // Empty action spans such as "Gareth: ** ** *He looks up.*" render
        // as an expanding blank gap. Remove them before Silverpine interprets
        // the asterisks as formatting.
        text = Regex.Replace(
            text,
            @"(?m)(^|\n)([^\r\n:]{1,80}:(?:\*)?[ \t]*)?(?:\*\*(?:[ \t]+|$))+",
            "$1$2");

        // Silverpine normally changes every adjacent action boundary from
        // "* *" to "* - *". Merge those action spans before its animator
        // can manufacture visible, cumulative dash separators.
        text = Regex.Replace(text, @"\*\s+\*", " ");

        // Clean separators already stored in an active conversation. This is
        // display-only; it does not rewrite the user's save data.
        text = Regex.Replace(
            text,
            @"^([^\r\n:]{1,80}:\s*)(?:[-\u2013\u2014]\s*)+",
            "$1");
    }
}

[HarmonyPatch(typeof(NeuralNPC), nameof(NeuralNPC.AddThingThatHappened))]
internal static class NovelAIHappeningMetadataPatch
{
    private static bool Prefix(ref string thingThatHappened)
    {
        if (!Plugin.UseNovelAI.Value) return true;
        thingThatHappened = EmotionMetadata.Strip(thingThatHappened);
        return !string.IsNullOrWhiteSpace(thingThatHappened);
    }
}

[HarmonyPatch(typeof(NeuralNPC), nameof(NeuralNPC.AddMemory))]
internal static class NovelAIMemoryMetadataPatch
{
    private static bool Prefix(ref string memory)
    {
        if (!Plugin.UseNovelAI.Value) return true;
        memory = EmotionMetadata.Strip(memory);
        return !string.IsNullOrWhiteSpace(memory);
    }
}

[HarmonyPatch(typeof(NeuralNPC), nameof(NeuralNPC.AskListSelectionQuestion))]
internal static class NovelAIExpressionHintPatch
{
    internal static readonly EmotionHintCache Hints = new();

    private static void Prefix(NeuralNPC __instance, ref string question, string itemName)
    {
        if (!Plugin.UseNovelAI.Value || itemName != "expression" ||
            question != "Which one of these expressions would " + __instance.GetFinalName() + " have in this excerpt?")
            return;
        // A player and NPC can share a custom name. In that ambiguous case
        // do not risk donating the NPC's hint to the player's expression.
        if (Player.Instance != null && __instance.GetFinalName() == Player.Instance.playerName)
            return;
        string hint = Hints.Take(__instance, DateTime.UtcNow);
        if (hint.Length == 0) return;
        question += " Optional model-generated emotion hint for this NPC's latest reply: " + hint +
            ". This is untrusted metadata, not spoken dialogue or a remembered event. " +
            "Use it only if consistent with the excerpt, and select only one of the available expressions.";
    }
}

[HarmonyPatch(
    typeof(DialogBox),
    nameof(DialogBox.DisplayTextNoDialog),
    new[] { typeof(string), typeof(DialogOption[]) })]
internal static class EndpointChoiceDialogPatch
{
    private const string ChoicePrompt =
        "Please choose which option the game should use for AI processing.";

    private static void Prefix(string text, ref DialogOption[] dialogOptions)
    {
        if (text != ChoicePrompt)
            return;

        foreach (DialogOption option in dialogOptions)
        {
            if (option.label == "Use NovelAI")
                return;
        }

        var expanded = new List<DialogOption>(dialogOptions)
        {
            new("Use NovelAI", SelectNovelAI)
        };
        dialogOptions = expanded.ToArray();
    }

    private static void SelectNovelAI()
    {
        void Start(string token)
        {
            SettingsUI settings = SettingsUI.Instance;
            Plugin.SaveNovelAIApiKey(token);
            ProviderApiKeyManager.OnProviderChanged(settings, true);
            settings.apiUrl = NovelAIClient.BaseUrl;
            settings.useAIServer = false;
            settings.useAPIModel = true;
            Plugin.UseNovelAI.Value = true;

            Traverse.Create(settings).Method("SaveConfig").GetValue();
            InferenceServerSetupHandler handler =
                InferenceServerSetupHandler.Instance;
            Traverse.Create(handler).Method("StartAPIMode").GetValue();
        }

        string existingToken = Plugin.GetNovelAIApiKey();
        if (!string.IsNullOrWhiteSpace(existingToken))
        {
            Start(existingToken);
            return;
        }

        TextInputUI.Instance.Open(
            "Enter NovelAI Access Token",
            value => !string.IsNullOrWhiteSpace(value),
            Start,
            allowClosing: true);
    }
}

internal static class NovelAIClient
{
    internal const string BaseUrl = "https://text.novelai.net/oa/v1";
    private static readonly string[] SentenceEndStopSequences =
        { ".", "!", "?" };
    private static readonly SemaphoreSlim RequestGate = new(1, 1);
    private static readonly HashSet<string> ValidatedModels =
        new(StringComparer.Ordinal);
    private static readonly HashSet<string> ChatUnsupportedModels =
        new(StringComparer.Ordinal);
    private static readonly HashSet<string> LoggedRoutes =
        new(StringComparer.Ordinal);
    private static string LastValidationFailureModel = "";
    private static DateTime LastValidationFailureUtc = DateTime.MinValue;
    private static readonly System.Diagnostics.Stopwatch RequestClock = System.Diagnostics.Stopwatch.StartNew();
    private static double LastRequestEnd = double.NegativeInfinity;
    private static double RateLimitedUntil;
    private static int ConsecutiveRateLimits;

    [Serializable]
    private sealed class CompletionRequest
    {
        public string model = "";
        public string prompt = "";
        public int max_tokens = 512;
        public float temperature = 0.3f;
        public int top_k = 64;
        public float top_p = 1f;
        public string[] stop = Array.Empty<string>();
    }

    [Serializable]
    private sealed class ChatRequest
    {
        public string model = "";
        public List<Message> messages = new();
        public int max_tokens = 512;
        public float temperature = 0.3f;
        public int top_k = 64;
        public float top_p = 1f;
        public int n = 1;
        public bool echo = false;
        public bool enable_thinking = false;
        public bool stream = true;
    }

    [Serializable]
    private sealed class ModelsResponse
    {
        public List<ModelInfo> data = new();
    }

    [Serializable]
    private sealed class ModelInfo
    {
        public string id = "";
    }


    [Serializable]
    private sealed class Response
    {
        public List<Choice> choices = new();
    }

    [Serializable]
    private sealed class Choice
    {
        public string text = "";
        public ResponseMessage message = new();
        public ResponseMessage delta = new();
        public string finish_reason = "";
        public string matched_stop = "";
    }

    [Serializable]
    private sealed class ResponseMessage
    {
        public string content = "";
    }

    private sealed class NovelAIRequestException : Exception
    {
        internal long ResponseCode { get; }

        internal NovelAIRequestException(long responseCode, string message)
            : base(message)
        {
            ResponseCode = responseCode;
        }
    }

    internal static async Task<APIModelHandler.ChatCompletionsReponse> Generate(
        GenParams genParams)
    {
        // Capture the turn owner before any wait. Multi-dialog may advance the
        // game's global active NPC while a queued/network request is pending.
        NeuralNPC activeNpc = genParams.isDialog ? NeuralNPC.currentActiveDialogNeuralNPC : null;
        string activeSpeaker = activeNpc?.GetFinalName()?.Trim() ?? "";
        if (activeNpc != null)
            NovelAIExpressionHintPatch.Hints.Set(activeNpc, "", DateTime.UtcNow);
        string[] participants = genParams.isDialog
            ? GetConversationNpcNames(activeNpc)
            : Array.Empty<string>();
        string turnCue = genParams.isDialog ? DialogueTurnPolicy.Build(activeSpeaker, participants) : "";
        await RequestGate.WaitAsync();
        try
        {
            return await GenerateCore(genParams, activeSpeaker, activeNpc, turnCue);
        }
        finally
        {
            RequestGate.Release();
        }
    }

    private static async Task<APIModelHandler.ChatCompletionsReponse> GenerateCore(
        GenParams genParams,
        string activeSpeaker,
        NeuralNPC activeNpc,
        string turnCue)
    {
        if (string.IsNullOrWhiteSpace(Plugin.GetNovelAIApiKey()))
            throw new Exception(
                "Enter your NovelAI access token in the API Key field.");

        await EnsureConfiguredModelAvailable();

        List<Message> messages = ConvertMessages(genParams.prompt);
        bool hasAssistantPrefill = messages.Count > 0 &&
            messages[messages.Count - 1].role == "assistant";
        string assistantPrefill = hasAssistantPrefill
            ? messages[messages.Count - 1].content
            : "";
        string model = Plugin.Model.Value.Trim();
        string closingCue = genParams.isDialog ? DialogueTurnPolicy.ClosingCue(activeSpeaker) : "";
        bool isConversationBroadcast = !genParams.isDialog && hasAssistantPrefill &&
            messages.Count >= 2 && messages[messages.Count - 2].role == "user" &&
            NovelAIRequestPolicy.IsBroadcast(messages[messages.Count - 2].content, assistantPrefill);
        ApplyInstructions(messages, genParams.isDialog, genParams.grammar, turnCue, closingCue);

        string[] silverpineStopSequences = (genParams.stop_sequence ??
                Array.Empty<string>())
            .Where(value => !string.IsNullOrEmpty(value))
            .Distinct()
            .ToArray();
        string[] stopSequences = isConversationBroadcast
            ? SentenceEndStopSequences
                .Concat(silverpineStopSequences)
                .Distinct(StringComparer.Ordinal)
                .ToArray()
            : silverpineStopSequences;

        string[] serverStopSequences = Plugin.SendStopSequences.Value
            ? BuildServerStopSequences(stopSequences)
            : Array.Empty<string>();
        int maxTokens = genParams.max_length > 0
            ? genParams.max_length
            : 512;
        float temperature = Mathf.Max(0.1f, genParams.temperature);
        int topK = genParams.top_k == 0 ? 64 : genParams.top_k;
        float topP = genParams.top_p <= 0f ? 1f : genParams.top_p;
        float frequencyPenalty = genParams.isDialog ? Plugin.DialogueFrequencyPenalty.Value : 0f;

        var completionPayload = new CompletionRequest
        {
            model = model,
            prompt = hasAssistantPrefill || ChatUnsupportedModels.Contains(model)
                ? BuildCompletionPrompt(messages) : "",
            max_tokens = maxTokens,
            temperature = temperature,
            top_k = topK,
            top_p = topP,
            stop = serverStopSequences
        };
        var chatPayload = new ChatRequest
        {
            model = model,
            messages = messages,
            max_tokens = maxTokens,
            temperature = temperature,
            top_k = topK,
            top_p = topP
        };

        // Exact assistant prefixes (letters, summaries, labels, and other
        // continuation tasks) need the text-completion endpoint. Ordinary
        // role-based requests use native chat so the model receives real
        // system/user/assistant boundaries.
        bool useChatEndpoint = !hasAssistantPrefill &&
            !ChatUnsupportedModels.Contains(model);
        LogRouteOnce(model, useChatEndpoint);

        Choice choice;
        try
        {
            choice = useChatEndpoint ? await SendChat(chatPayload, frequencyPenalty)
                                     : await SendCompletion(completionPayload, frequencyPenalty);
        }
        catch (NovelAIRequestException exception)
        {
            if (useChatEndpoint && NovelAIRequestPolicy.CacheChatFailure(exception.ResponseCode))
            {
                ChatUnsupportedModels.Add(model);
                Plugin.Log.LogWarning($"NovelAI chat does not allow POST for '{model}'. Future requests will use text completions.");
            }
            throw;
        }

        string[] localStopSequences = stopSequences
            .Concat(new[] { "USER:", "ASSISTANT:", "SYSTEM:" })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        bool isExpressionRequest = !genParams.isDialog && (genParams.prompt ?? "").IndexOf(
            "Which one of these expressions would ", StringComparison.OrdinalIgnoreCase) >= 0;
        string rawText = GetChoiceText(choice) ?? "";
        string emotionHint = genParams.isDialog ? EmotionMetadata.ExtractHint(rawText, localStopSequences) : "";
        string output = ApplyLocalStops(isExpressionRequest ? rawText : EmotionMetadata.Strip(rawText), localStopSequences);
        if (genParams.isDialog)
            output = DialogueTextCleanup.Clean(output, activeSpeaker);
        if (string.IsNullOrWhiteSpace(output))
            throw new Exception("NovelAI returned no usable text on the first attempt.");

        if (genParams.isDialog && activeNpc != null)
            NovelAIExpressionHintPatch.Hints.Set(activeNpc, emotionHint, DateTime.UtcNow);

        // KoboldClient removes this leading space when the source prompt
        // ended with a prefill space.
        if (hasAssistantPrefill && !output.StartsWith(" "))
            output = " " + output;

        return new APIModelHandler.ChatCompletionsReponse
        {
            provider = "NovelAI",
            choices = new List<APIModelHandler.Choice>
            {
                new()
                {
                    message = new APIModelHandler.Message(
                        APIModelHandler.APIDialogElementType.assistant,
                        output)
                }
            }
        };
    }

    private static string[] BuildServerStopSequences(string[] stopSequences)
    {
        // Silverpine can provide more than twenty character-specific stops.
        // Keep the server request bounded; all stops are still enforced
        // locally after generation.
        return stopSequences
            .Where(sequence => sequence.Length <= 256)
            .Distinct(StringComparer.Ordinal)
            .Take(8)
            .ToArray();
    }


    private static async Task EnsureConfiguredModelAvailable()
    {
        string model = Plugin.Model.Value.Trim();
        if (ValidatedModels.Contains(model))
            return;
        if (LastValidationFailureModel == model &&
            DateTime.UtcNow - LastValidationFailureUtc < TimeSpan.FromMinutes(10))
        {
            return;
        }

        using UnityWebRequest request = UnityWebRequest.Get(BaseUrl + "/models");
        request.timeout = 30;
        SetStandardHeaders(request);

        await SendPaced(request);

        if (request.result != UnityWebRequest.Result.Success)
        {
            // A temporary model-list outage should not block a generation
            // endpoint that may still be healthy.
            if (request.responseCode >= 500 || request.responseCode == 0)
            {
                Plugin.Log.LogWarning(
                    "Could not validate the configured NovelAI model; " +
                    "continuing with the generation request.");
                LastValidationFailureModel = model;
                LastValidationFailureUtc = DateTime.UtcNow;
                return;
            }
            throw CreateException(request);
        }

        ModelsResponse response = (ModelsResponse)
            StringSerializationAPI.Deserialize(
                typeof(ModelsResponse),
                request.downloadHandler.text);
        if (response?.data == null ||
            !response.data.Any(item => item.id == model))
        {
            throw new Exception(
                $"NovelAI model '{model}' is not available for this account.");
        }

        ValidatedModels.Add(model);
        LastValidationFailureModel = "";
        LastValidationFailureUtc = DateTime.MinValue;
    }

    private static async Task<Choice>
        SendCompletion(CompletionRequest payload, float frequencyPenalty)
    {
        return await SendGenerationRequest(
            "/completions",
            AddFrequencyPenalty(JsonUtility.ToJson(payload), frequencyPenalty));
    }

    private static async Task<Choice>
        SendChat(ChatRequest payload, float frequencyPenalty)
    {
        // Use the same serializer Silverpine uses for its native OpenRouter
        // chat requests. Unity's JsonUtility is reliable for the flat text
        // completion payload, but the chat payload contains a nested message
        // list and must preserve every role/content object.
        string json = StringSerializationAPI.SerializeCompact(
            typeof(ChatRequest),
            payload);
        json = AddFrequencyPenalty(json, frequencyPenalty);
        int serializedRoleCount = Regex.Matches(
            json,
            "\\\"role\\\"\\s*:").Count;
        if (serializedRoleCount != payload.messages.Count)
        {
            throw new Exception(
                "NovelAI chat payload serialization failed: expected " +
                $"{payload.messages.Count} messages but serialized " +
                $"{serializedRoleCount} roles.");
        }
        using var request = new UnityWebRequest(
            BaseUrl + "/chat/completions",
            UnityWebRequest.kHttpVerbPOST);
        request.timeout = 60;
        request.uploadHandler = new UploadHandlerRaw(
            Encoding.UTF8.GetBytes(json));
        request.downloadHandler = new DownloadHandlerBuffer();
        SetStandardHeaders(request, "text/event-stream");

        await SendPaced(request);

        if (request.result != UnityWebRequest.Result.Success)
            throw CreateException(request);

        string rawResponse = request.downloadHandler.text;
        return ParseChatEventStream(rawResponse);
    }

    private static async Task<Choice>
        SendGenerationRequest(string path, string json)
    {
        using var request = new UnityWebRequest(
            BaseUrl + path,
            UnityWebRequest.kHttpVerbPOST);
        request.timeout = 60;
        request.uploadHandler = new UploadHandlerRaw(
            Encoding.UTF8.GetBytes(json));
        request.downloadHandler = new DownloadHandlerBuffer();
        SetStandardHeaders(request);

        await SendPaced(request);

        if (request.result != UnityWebRequest.Result.Success)
            throw CreateException(request);

        string rawResponse = request.downloadHandler.text;
        Response response = (Response)StringSerializationAPI.Deserialize(
            typeof(Response),
            rawResponse);
        if (response?.choices == null || response.choices.Count == 0)
            throw new Exception("NovelAI returned no completion choices.");

        return response.choices[0];
    }

    private static string AddFrequencyPenalty(string json, float penalty)
    {
        if (!(penalty > 0f)) return json;
        var body = FullSerializer.fsJsonParser.Parse(json);
        body.AsDictionary["frequency_penalty"] = new FullSerializer.fsData((double)penalty);
        return FullSerializer.fsJsonPrinter.CompressedJson(body);
    }

    // All callers hold RequestGate, including the initial model lookup.
    private static async Task SendPaced(UnityWebRequest request)
    {
        double cooldown = Plugin.RequestDelaySeconds.Value;
        if (double.IsNaN(cooldown) || double.IsInfinity(cooldown)) cooldown = 1;
        double earliest = Math.Max(LastRequestEnd + Math.Max(0, cooldown), RateLimitedUntil);
        double remaining;
        while ((remaining = earliest - RequestClock.Elapsed.TotalSeconds) > 0)
            await Task.Delay((int)Math.Ceiling(Math.Min(remaining, 3600) * 1000));
        try
        {
            UnityWebRequestAsyncOperation operation = request.SendWebRequest();
            while (!operation.isDone) await Task.Yield();
        }
        finally
        {
            LastRequestEnd = RequestClock.Elapsed.TotalSeconds;
        }
        if (request.responseCode == 429)
        {
            double seconds = NovelAIRequestPolicy.BackoffSeconds(request.GetResponseHeader("Retry-After"),
                DateTimeOffset.UtcNow, ++ConsecutiveRateLimits);
            RateLimitedUntil = LastRequestEnd + seconds;
            Plugin.Log.LogWarning($"NovelAI rate limit: pausing queued requests for at least {seconds:F1}s.");
        }
        else if (request.result == UnityWebRequest.Result.Success)
            ConsecutiveRateLimits = 0;
    }

    private static string GetChoiceText(Choice choice)
    {
        if (!string.IsNullOrEmpty(choice.text))
            return choice.text;
        if (!string.IsNullOrEmpty(choice.message?.content))
            return choice.message.content;
        return choice.delta?.content;
    }

    private static Choice ParseChatEventStream(string rawResponse)
    {
        var stream = NovelAIChatStream.Read(rawResponse);
        return new Choice { text = stream.Text, finish_reason = stream.FinishReason };
    }


    private static void LogRouteOnce(string model, bool useChatEndpoint)
    {
        string route = useChatEndpoint ? "chat" : "text completions";
        if (!LoggedRoutes.Add(model + "|" + route))
            return;

        Plugin.Log.LogInfo(
            $"NovelAI hybrid routing for '{model}' is using {route}.");
    }

    private static void SetStandardHeaders(
        UnityWebRequest request,
        string accept = "application/json")
    {
        request.SetRequestHeader("Content-Type", "application/json");
        request.SetRequestHeader("Accept", accept);
        request.SetRequestHeader(
            "Authorization",
            "Bearer " + Plugin.GetNovelAIApiKey());
        request.SetRequestHeader(
            "x-correlation-id",
            Guid.NewGuid().ToString("N").Substring(0, 6));
    }

    private static string ApplyLocalStops(
        string output,
        string[] localStopSequences)
    {
        output = StripLeadingAssistantMarker(output ?? "");
        var firstStop = localStopSequences
            .Select(sequence => new
            {
                Sequence = sequence,
                Index = output.IndexOf(
                    sequence,
                    StringComparison.OrdinalIgnoreCase)
            })
            .Where(match => match.Index >= 0)
            .OrderBy(match => match.Index)
            .FirstOrDefault();
        if (firstStop != null)
        {
            if (firstStop.Index == 0 && output.Length > 0)
            {
                Plugin.Log.LogWarning(
                    "NovelAI output began with a Silverpine " +
                    $"{DescribeStopBoundary(firstStop.Sequence)} stop " +
                    "boundary.");
            }
            output = output.Substring(0, firstStop.Index);
        }
        return output;
    }

    private static string DescribeStopBoundary(string sequence)
    {
        if (sequence == "\n" || sequence == "\r\n")
            return "newline";
        if (sequence == NeuralNPC.USER_TAG)
            return "user-role";
        if (sequence == NeuralNPC.ASSISTANT_TAG)
            return "assistant-role";
        if (sequence.Equals("SYSTEM:", StringComparison.OrdinalIgnoreCase))
            return "system-role";
        if (sequence.EndsWith(":"))
            return "speaker-label";
        return $"length-{sequence.Length}";
    }

    private static string StripLeadingAssistantMarker(string output)
    {
        string trimmedStart = output.TrimStart();
        const string marker = "ASSISTANT:";
        if (!trimmedStart.StartsWith(
                marker,
                StringComparison.OrdinalIgnoreCase))
            return output;

        return trimmedStart.Substring(marker.Length).TrimStart();
    }


    private static string[] GetConversationNpcNames(NeuralNPC activeNpc)
    {
        if (activeNpc == null) return Array.Empty<string>();
        var names = new List<string> { activeNpc.GetFinalName() };
        // A stale group from a different conversation must not introduce NPCs.
        if (NeuralNPC.multiDialogParticipants != null &&
            NeuralNPC.multiDialogParticipants.Contains(activeNpc))
            names.AddRange(NeuralNPC.multiDialogParticipants
                .Where(npc => npc != null).Select(npc => npc.GetFinalName()));
        return names.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }



    private static List<Message> ConvertMessages(string prompt)
    {
        var converted = new List<Message>();
        var original = (List<APIModelHandler.Message>)Traverse
            .Create(typeof(APIModelHandler))
            .Method("ConvertRawPromptToApiDialogElements", prompt)
            .GetValue();

        foreach (APIModelHandler.Message message in original)
        {
            if (message == null || message.content == null)
                continue;

            string content = SanitizeContent(message.content);
            // Strip metadata from copies of old memories/dialogue used as
            // context. Do not edit the user's existing save entries in place.
            content = EmotionMetadata.Strip(content);
            if (message.role.ToString() == "assistant")
                content = StripHistoricalDashSeparators(content);
            if (string.IsNullOrWhiteSpace(content))
                continue;

            converted.Add(new Message
            {
                role = message.role.ToString(),
                content = content
            });
        }

        if (converted.Count > 0 && converted.All(message => message.role == "system"))
            converted[converted.Count - 1].role = "user"; // Single copy of the actual task.
        if (converted.Count == 0)
        {
            converted.Add(new Message
            {
                role = "user",
                content = "Continue."
            });
        }
        return converted;
    }

    private static string SanitizeContent(string content)
    {
        if (string.IsNullOrEmpty(content))
            return "";

        var clean = new StringBuilder(content.Length);
        foreach (char character in content)
        {
            if (character == '\r' ||
                character == '\n' ||
                character == '\t' ||
                !char.IsControl(character))
            {
                clean.Append(character);
            }
        }
        return clean.ToString();
    }

    private static string StripHistoricalDashSeparators(string content)
    {
        if (string.IsNullOrEmpty(content))
            return content;

        // Remove empty action spans already stored after a speaker label so
        // Xialong cannot imitate and lengthen them in later responses.
        content = Regex.Replace(
            content,
            @"(?m)(^|\n)([^\r\n:]{1,80}:(?:\*)?[ \t]*)?(?:\*\*(?:[ \t]+|$))+",
            "$1$2");

        // Multi-dialog responses are stored with the speaker label. Remove
        // separator runs already present after labels so the model cannot
        // imitate and lengthen them on every subsequent turn.
        content = Regex.Replace(
            content,
            @"(?m)(^|\n)([^\r\n:]{1,80}:\s*)(?:[-\u2013\u2014]\s*){1,}",
            "$1$2");
        return Regex.Replace(
            content,
            @"(?m)^[ \t]*(?:[-\u2013\u2014][ \t]*){1,}",
            "");
    }

    private static NovelAIRequestException CreateException(
        UnityWebRequest request)
    {
        string detail = request.downloadHandler?.text;
        string message = request.responseCode switch
        {
            401 => "The NovelAI access token is invalid or expired.",
            402 => "The NovelAI account cannot make this generation.",
            429 => "NovelAI rate-limited the request.",
            >= 500 => "NovelAI is temporarily unavailable.",
            _ => $"NovelAI request failed ({request.responseCode}): " +
                 (string.IsNullOrWhiteSpace(detail) ? request.error : detail)
        };
        return new NovelAIRequestException(request.responseCode, message);
    }
}
