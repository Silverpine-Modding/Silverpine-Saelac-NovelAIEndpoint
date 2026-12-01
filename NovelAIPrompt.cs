using System;
using System.Collections.Generic;
using System.Text;

namespace NovelAIEndpoint;

internal static class NovelAIPrompt
{
    private const string CompatibilityInstructions =
        "Use the supplied scene and character descriptions for physical details. Keep each character's " +
        "traits, possessions, and memories with their owner. Omit uncertain details. Use plain speech " +
        "and single asterisks for narration; omit Markdown emphasis and speaker labels.";
    private const string UtilityInstructions =
        "Follow the user's requested output format exactly. Return only the " +
        "requested answer, with no role label, explanation, commentary, or " +
        "Markdown code fence.";

    [Serializable]
    internal sealed class Message
    {
        public string role = "";
        public string content = "";
    }

    internal static void ApplyInstructions(List<Message> messages, bool isDialog,
        string grammar, string turnPolicy, string closingCue)
    {
        string rules = isDialog ? CompatibilityInstructions + "\n\n" + turnPolicy : UtilityInstructions;
        if (!isDialog && !string.IsNullOrWhiteSpace(grammar))
            rules += "\nThe requested answer must match this GBNF grammar:\n" + grammar;

        // Silverpine's NPC system message introduces the speaker and lore,
        // then says "Begin dialog." Keep it first and leave history in place.
        if (messages[0].role == "system")
        {
            const string marker = "\n\nBegin dialog.";
            int index = messages[0].content.LastIndexOf(marker, StringComparison.Ordinal);
            messages[0].content = messages[0].content.Insert(index < 0 ? messages[0].content.Length : index,
                "\n\n" + rules);
        }
        else if (messages[0].role == "user")
            messages[0].content = rules + "\n\n" + messages[0].content;
        else
            messages.Insert(0, new Message { role = "system", content = rules });

        if (!isDialog) return;
        int cueIndex = messages.Count - 1;
        if (messages[cueIndex].role == "assistant") cueIndex--; // exact continuation prefill
        if (cueIndex >= 0 && messages[cueIndex].role == "user")
            messages[cueIndex].content += "\n\n(" + closingCue + ")";
    }

    internal static string BuildCompletionPrompt(List<Message> messages)
    {
        var prompt = new StringBuilder();
        foreach (Message message in messages)
        {
            if (prompt.Length != 0) prompt.Append("\n\n");
            prompt.Append(message.role.ToUpperInvariant()).Append(":\n").Append(message.content);
        }
        if (messages[messages.Count - 1].role != "assistant")
            prompt.Append("\n\nASSISTANT:\n");
        return prompt.ToString();
    }
}
