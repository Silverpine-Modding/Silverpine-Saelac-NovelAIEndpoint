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
    public const string PluginVersion = "1.2.17";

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

        var harmony = new Harmony(PluginGuid);
        try { harmony.PatchAll(typeof(Plugin).Assembly); }
        catch { harmony.UnpatchSelf(); throw; }
        EncryptedApiKey.SettingChanged += (_, _) => NovelAIClient.ChangeSession();
        UseNovelAI.SettingChanged += (_, _) => NovelAIClient.ChangeSession();
        Model.SettingChanged += (_, _) => NovelAIClient.ChangeSession();
        Log.LogInfo($"NovelAI endpoint {PluginVersion} loaded.");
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
        catch (FormatException)
        {
            Log.LogError(
                "The encrypted NovelAI API key could not be decrypted. " +
                "Re-enter it in the game settings.");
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
        if (!PluginConfig.SaveOnConfigSet) PluginConfig.Save();
    }
}

internal static class ProviderApiKeyManager
{
    private static MineButton Selector;
    private static TMP_InputField ApiKeyInputField = null!;
    private static TMP_InputField.OnChangeEvent SilverpineKeyChanged = null!;
    private static TMP_InputField.OnChangeEvent NovelAIKeyChanged = null!;

    internal static void Attach(SettingsUI settings, MineButton selector)
    {
        Selector = selector;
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
            if (NovelAIRequestPolicy.ShouldMigrateKey(Plugin.UseNovelAI.Value,
                    Plugin.EncryptedApiKey.Value, settings.apiKey))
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
        if (novelAISelected)
        {
            settings.useAIServer = false;
            settings.useAPIModel = true;
            if (Selector != null && Selector.GetValue() != "NovelAI")
                Selector.SetValueWithoutNotify("NovelAI");
        }
        // Native requests own settings.apiUrl and settings.apiKey. NovelAI
        // requests always use their own fixed URL and separate credential.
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
            ProviderApiKeyManager.Attach(__instance, selector);
            selector.OnValueChanged += value =>
            {
                bool selected = value == NovelAILabel;
                Plugin.UseNovelAI.Value = selected;
                ProviderApiKeyManager.OnProviderChanged(
                    __instance,
                    selected);
                // Silverpine's listener ran first and doesn't recognize NovelAI.
                if (selected) Traverse.Create(__instance).Method("SaveConfig").GetValue();
                if (InferenceServerSetupHandler.Instance != null && InferenceServerSetupHandler.Instance.apiMode)
                    __instance.UpdateCurrentActiveModelLabel();
            };

        }
        catch (Exception exception)
        {
            Plugin.Log.LogError($"Could not add NovelAI endpoint ({exception.GetType().Name}).");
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
        }
        catch (Exception exception)
        {
            Plugin.Log.LogError(
                $"Could not restore the NovelAI selection ({exception.GetType().Name}).");
        }
    }
}

// The native wizard polls the clipboard for an OpenRouter key and then sends
// a generation as a connection test. Never run it through a different provider.
[HarmonyPatch(typeof(SettingsUI), nameof(SettingsUI.OpenQuickAPISetup))]
internal static class QuickSetupPatch
{
    private static bool Prefix(bool calledFromSettingsUI, SettingsUI __instance)
    {
        if (!Plugin.UseNovelAI.Value) return true;
        if (!calledFromSettingsUI)
        {
            __instance.StartUsingAPIModel(); // The player explicitly chose OpenRouter at startup.
            return true;
        }
        if (UpperNotificationUI.Instance != null)
            UpperNotificationUI.Instance.OneOff("Quick setup is for OpenRouter. Enter your NovelAI token in the API Key field.");
        return false;
    }
}

[HarmonyPatch(typeof(SettingsUI), nameof(SettingsUI.UpdateCurrentActiveModelLabel))]
internal static class ActiveModelLabelPatch
{
    private static void Postfix(TextMeshProUGUI ___currentActiveModelLabel)
    {
        if (Plugin.UseNovelAI.Value && InferenceServerSetupHandler.Instance.apiMode &&
            !InferenceServerSetupHandler.Instance.noAIModelMode && ___currentActiveModelLabel != null)
            ___currentActiveModelLabel.text = "Current AI Model: NovelAI — " + Plugin.Model.Value;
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
    private static void Prefix(ref string text, bool ___isNPCDIalog)
    {
        if (!Plugin.UseNovelAI.Value || !___isNPCDIalog || string.IsNullOrEmpty(text))
            return;

        text = DialogueTextCleanup.Display(EmotionMetadata.Strip(text));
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
            Plugin.UseNovelAI.Value = true;
            ProviderApiKeyManager.OnProviderChanged(settings, true);

            Traverse.Create(settings).Method("SaveConfig").GetValue();
            InferenceServerSetupHandler handler =
                InferenceServerSetupHandler.Instance;
            Traverse.Create(handler).Method("StartAPIMode").GetValue();
        }

        string existingToken = Plugin.GetNovelAIApiKey();
        if (NovelAIRequestPolicy.IsUsableToken(existingToken))
        {
            Start(existingToken);
            return;
        }

        TextInputUI.Instance.Open(
            "Enter NovelAI Access Token",
            value => NovelAIRequestPolicy.IsUsableToken(value?.Trim()),
            Start,
            allowClosing: true);
    }
}

internal static class NovelAIClient
{
    internal const string BaseUrl = "https://text.novelai.net/oa/v1";
    private static readonly SemaphoreSlim RequestGate = new(1, 1);
    private static RequestSession Session = new();
    // The semaphore protects a single active provider call, including its
    // optional model lookup. Never let a waiting prompt adopt new credentials.
    private static RequestSession ActiveSession;
    private static Func<bool> ActiveDialogOpen;
    internal static void ChangeSession()
    {
        var previous = Interlocked.Exchange(ref Session, new RequestSession());
        previous.Invalidate();
        NovelAIExpressionHintPatch.Hints.Clear();
    }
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
        var session = Session;
        var npc = genParams.isDialog ? NeuralNPC.currentActiveDialogNeuralNPC : null;
        var box = npc != null ? DialogBox.Instance : null;
        bool wasOpen = box != null && box.isOpen && !box.endDialogQueued;
        string speaker = npc != null ? npc.GetFinalName()?.Trim() ?? "" : "";
        var hints = NovelAIExpressionHintPatch.Hints;
        var hintOwner = npc != null ? hints.Begin(npc) : null;
        var others = genParams.isDialog ? GetConversationNpcNames(npc) : Array.Empty<string>();
        string prompt = genParams.prompt;
        if (string.IsNullOrWhiteSpace(prompt))
            throw new InvalidOperationException("The game supplied an empty NovelAI prompt.");
        await session.Enter(RequestGate);
        try
        {
            ActiveSession = session;
            // A queued dialogue can outlive the UI if the player abandons
            // a wait. Never start its POST after the box closes or a newer
            // turn for this NPC takes ownership. Utility jobs are independent.
            if (wasOpen)
                ActiveDialogOpen = () => box != null && box == DialogBox.Instance && box.isOpen &&
                    !box.endDialogQueued && npc != null && hints.IsCurrent(npc, hintOwner);
            CheckPendingRequest();
            string turnCue = genParams.isDialog ? DialogueTurnPolicy.Build(speaker, others) : "";
            return await GenerateCore(genParams, prompt, speaker, npc, hintOwner, turnCue);
        }
        finally
        {
            ActiveSession = null;
            ActiveDialogOpen = null;
            RequestGate.Release();
        }
    }

    private static async Task<APIModelHandler.ChatCompletionsReponse> GenerateCore(
        GenParams genParams,
        string prompt,
        string activeSpeaker,
        NeuralNPC activeNpc,
        object hintOwner,
        string turnCue)
    {
        var session = ActiveSession;
        var token = Plugin.GetNovelAIApiKey();
        if (!NovelAIRequestPolicy.IsUsableToken(token))
            throw new Exception(
                "Enter your NovelAI access token in the API Key field.");
        string model = Plugin.Model.Value.Trim();
        await EnsureConfiguredModelAvailable(session, model, token);
        session.Check();
        List<Message> messages = ConvertMessages(prompt);
        bool hasAssistantPrefill = messages.Count > 0 &&
            messages[messages.Count - 1].role == "assistant";
        string assistantPrefill = hasAssistantPrefill
            ? messages[messages.Count - 1].content
            : "";
        string closingCue = genParams.isDialog ? DialogueTurnPolicy.ClosingCue(activeSpeaker) : "";
        bool isConversationBroadcast = !genParams.isDialog && hasAssistantPrefill &&
            messages.Count >= 2 && messages[messages.Count - 2].role == "user" &&
            NovelAIRequestPolicy.IsBroadcast(messages[messages.Count - 2].content, assistantPrefill);
        bool isExpressionRequest = !genParams.isDialog && NovelAIRequestPolicy.IsExpressionRequest(messages);
        ApplyInstructions(messages, genParams.isDialog, genParams.grammar, turnCue, closingCue);

        var stops = genParams.stop_sequence ?? Array.Empty<string>();
        int maxTokens = genParams.max_length > 0
            ? genParams.max_length
            : 512;
        float temperature = NovelAIRequestPolicy.Temperature(genParams.temperature);
        int topK = genParams.top_k <= 0 ? 64 : genParams.top_k;
        float topP = NovelAIRequestPolicy.TopP(genParams.top_p);
        float frequencyPenalty = genParams.isDialog ? Plugin.DialogueFrequencyPenalty.Value : 0f;

        // Exact assistant prefixes (letters, summaries, labels, and other
        // continuation tasks) need the text-completion endpoint. Ordinary
        // role-based requests use native chat so the model receives real
        // system/user/assistant boundaries.
        bool useChatEndpoint = !hasAssistantPrefill && !session.ChatUnsupported;
        LogRouteOnce(session, model, useChatEndpoint);

        string responseText;
        try
        {
            if (useChatEndpoint)
                responseText = await SendChat(new ChatRequest {
                    model = model, messages = messages, max_tokens = maxTokens,
                    temperature = temperature, top_k = topK, top_p = topP
                }, frequencyPenalty, token);
            else
                responseText = await SendCompletion(new CompletionRequest {
                    model = model, prompt = BuildCompletionPrompt(messages), max_tokens = maxTokens,
                    temperature = temperature, top_k = topK, top_p = topP,
                    stop = Plugin.SendStopSequences.Value
                        ? NovelAIRequestPolicy.ServerStops(stops, isConversationBroadcast)
                        : Array.Empty<string>()
                }, frequencyPenalty, token);
        }
        catch (NovelAIRequestException exception)
        {
            if (useChatEndpoint && NovelAIRequestPolicy.CacheChatFailure(exception.ResponseCode))
            {
                session.ChatUnsupported = true;
                Plugin.Log.LogWarning($"NovelAI chat does not allow POST for '{model}'. Future requests will use text completions.");
            }
            throw;
        }

        session.Check();
        string output = DialogueTextCleanup.Completion(responseText, stops,
            isConversationBroadcast, isExpressionRequest, genParams.isDialog, out string emotionHint);
        if (genParams.isDialog)
            output = DialogueTextCleanup.Clean(output, activeSpeaker);
        if (string.IsNullOrWhiteSpace(output))
            throw new Exception("NovelAI returned no usable text on the first attempt.");

        if (genParams.isDialog && activeNpc != null)
            NovelAIExpressionHintPatch.Hints.Complete(activeNpc, hintOwner, emotionHint, DateTime.UtcNow);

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

    private static async Task EnsureConfiguredModelAvailable(RequestSession session, string model, string token)
    {
        if (session.Validated || RequestClock.Elapsed.TotalSeconds < session.ValidateAfter)
            return;

        using UnityWebRequest request = UnityWebRequest.Get(BaseUrl + "/models");
        request.timeout = 30;
        SetStandardHeaders(request, token);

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
                session.ValidateAfter = RequestClock.Elapsed.TotalSeconds + 600;
                return;
            }
            throw CreateException(request);
        }

        if (!StringSerializationAPI.TryDeserialize<ModelsResponse>(request.downloadHandler.text, out var response) ||
            response?.data == null || response.data.Count == 0)
        {
            session.ValidateAfter = RequestClock.Elapsed.TotalSeconds + 600;
            Plugin.Log.LogWarning("NovelAI model list was unreadable; continuing without validation.");
            return;
        }
        if (!response.data.Any(item => item?.id == model))
        {
            throw new Exception(
                $"NovelAI model '{model}' is not available for this account.");
        }

        session.Validated = true;
    }

    private static Task<string>
        SendCompletion(CompletionRequest payload, float frequencyPenalty, string token)
    {
        return SendGenerationRequest(
            false,
            NovelAIRequestPolicy.AddFrequencyPenalty(JsonUtility.ToJson(payload), frequencyPenalty), token);
    }

    private static Task<string>
        SendChat(ChatRequest payload, float frequencyPenalty, string token)
    {
        // Use the same serializer Silverpine uses for its native OpenRouter
        // chat requests. Unity's JsonUtility is reliable for the flat text
        // completion payload, but the chat payload contains a nested message
        // list and must preserve every role/content object.
        string json = StringSerializationAPI.SerializeCompact(
            typeof(ChatRequest),
            payload);
        json = NovelAIRequestPolicy.AddFrequencyPenalty(json, frequencyPenalty);
        int serializedRoleCount = NovelAIRequestPolicy.CountRoles(json);
        if (serializedRoleCount != payload.messages.Count)
        {
            throw new Exception(
                "NovelAI chat payload serialization failed: expected " +
                $"{payload.messages.Count} messages but serialized " +
                $"{serializedRoleCount} roles.");
        }
        return SendGenerationRequest(true, json, token);
    }

    private static async Task<string> SendGenerationRequest(bool chat, string json, string token)
    {
        using var request = new UnityWebRequest(
            BaseUrl + (chat ? "/chat/completions" : "/completions"),
            UnityWebRequest.kHttpVerbPOST);
        request.timeout = 60;
        request.uploadHandler = new UploadHandlerRaw(
            Encoding.UTF8.GetBytes(json));
        request.downloadHandler = new DownloadHandlerBuffer();
        SetStandardHeaders(request, token, chat ? "text/event-stream" : "application/json");

        await SendPaced(request);

        if (request.result != UnityWebRequest.Result.Success)
            throw CreateException(request);

        string raw = request.downloadHandler.text;
        return chat ? NovelAIChatStream.Read(raw).Text : NovelAIChatStream.ReadCompletion(raw);
    }

    private static void CheckPendingRequest()
    {
        ActiveSession.Check();
        if (ActiveDialogOpen != null && !ActiveDialogOpen())
            throw new InvalidOperationException("The pending NovelAI dialogue is no longer open.");
    }

    // All callers hold RequestGate, including the initial model lookup.
    private static async Task SendPaced(UnityWebRequest request)
    {
        var session = ActiveSession;
        CheckPendingRequest();
        double cooldown = Plugin.RequestDelaySeconds.Value;
        if (double.IsNaN(cooldown) || double.IsInfinity(cooldown)) cooldown = 1;
        // Never hold the entire queue for a long Retry-After. Reject locally
        // until the provider's deadline rather than resending before it.
        if (RateLimitedUntil - RequestClock.Elapsed.TotalSeconds > 60)
            throw new NovelAIRequestException(429, "NovelAI requested a long rate-limit pause. Try again later.");
        double earliest = Math.Max(LastRequestEnd + Math.Max(0, cooldown), RateLimitedUntil);
        double remaining;
        while ((remaining = earliest - RequestClock.Elapsed.TotalSeconds) > 0)
            await session.Delay((int)Math.Ceiling(Math.Min(remaining, 3600) * 1000));
        CheckPendingRequest();
        try
        {
            UnityWebRequestAsyncOperation operation = request.SendWebRequest();
            if (!operation.isDone)
            {
                var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void Completed(AsyncOperation _) => completion.TrySetResult(true);
                operation.completed += Completed;
                try { await completion.Task; }
                finally { operation.completed -= Completed; }
            }
        }
        finally
        {
            LastRequestEnd = RequestClock.Elapsed.TotalSeconds;
        }
        session.Check();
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

    private static void LogRouteOnce(RequestSession session, string model, bool useChatEndpoint)
    {
        string route = useChatEndpoint ? "chat" : "text completions";
        if (useChatEndpoint ? session.LoggedChat : session.LoggedText) return;
        if (useChatEndpoint) session.LoggedChat = true;
        else session.LoggedText = true;

        Plugin.Log.LogInfo(
            $"NovelAI hybrid routing for '{model}' is using {route}.");
    }

    private static void SetStandardHeaders(
        UnityWebRequest request,
        string token,
        string accept = "application/json")
    {
        request.redirectLimit = 0;
        request.SetRequestHeader("Content-Type", "application/json");
        request.SetRequestHeader("Accept", accept);
        request.SetRequestHeader(
            "Authorization",
            "Bearer " + token);
        request.SetRequestHeader(
            "x-correlation-id",
            Guid.NewGuid().ToString("N").Substring(0, 6));
    }

    private static IEnumerable<string> GetConversationNpcNames(NeuralNPC activeNpc)
    {
        var group = NeuralNPC.multiDialogParticipants;
        if (activeNpc == null || group == null || !group.Contains(activeNpc))
            return Array.Empty<string>();
        var names = new List<string>(group.Count);
        foreach (var npc in group)
            if (npc != null && npc != activeNpc) names.Add(npc.GetFinalName());
        return names;
    }

    private static readonly Func<string, List<APIModelHandler.Message>> ConvertRaw =
        (Func<string, List<APIModelHandler.Message>>)Delegate.CreateDelegate(
            typeof(Func<string, List<APIModelHandler.Message>>),
            AccessTools.Method(typeof(APIModelHandler), "ConvertRawPromptToApiDialogElements", new[] { typeof(string) }));

    private static List<Message> ConvertMessages(string prompt)
    {
        var original = ConvertRaw(prompt);
        var converted = new List<Message>(original.Count);
        bool onlySystem = true;
        for (int i = 0; i < original.Count; i++)
        {
            var message = original[i];
            if (message == null || message.content == null) continue;
            string content = EmotionMetadata.Strip(NovelAIPrompt.SanitizeContent(message.content));
            // The final assistant element is a continuation prefix, not
            // history. A literal dash can be the entire requested prefix.
            if (i + 1 < original.Count && message.role == APIModelHandler.APIDialogElementType.assistant)
                content = DialogueTextCleanup.History(content);
            if (string.IsNullOrWhiteSpace(content)) continue;
            var role = message.role switch
            {
                APIModelHandler.APIDialogElementType.user => "user",
                APIModelHandler.APIDialogElementType.assistant => "assistant",
                APIModelHandler.APIDialogElementType.system => "system",
                _ => throw new InvalidOperationException("Unsupported Silverpine message role.")
            };
            if (role != "system") onlySystem = false;
            converted.Add(new Message { role = role, content = content });
        }

        if (converted.Count == 0)
            throw new InvalidOperationException("The NovelAI prompt contained no usable text.");
        if (onlySystem) converted[converted.Count - 1].role = "user";
        return converted;
    }

    private static NovelAIRequestException CreateException(
        UnityWebRequest request)
    {
        // A server or proxy can echo request text in an error body. Silverpine
        // displays exception messages and writes them to its Unity log.
        return new NovelAIRequestException(request.responseCode,
            NovelAIRequestPolicy.ErrorMessage(request.responseCode));
    }
}
