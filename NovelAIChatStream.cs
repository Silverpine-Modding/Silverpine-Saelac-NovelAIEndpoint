using System;
using System.IO;
using System.Text;
using FullSerializer;

namespace NovelAIEndpoint;

internal static class NovelAIChatStream
{
    internal static (string Text, string FinishReason) Read(string raw)
    {
        var text = new StringBuilder();
        var data = new StringBuilder();
        bool hasChoice = false, done = false;
        string finish = "";
        void ReadEvent()
        {
            if (data.Length == 0) return;
            string payload = data.ToString().Trim();
            data.Clear();
            if (payload == "[DONE]") { done = true; return; }
            if (fsJsonParser.Parse(payload, out var json).Failed || !json.IsDictionary)
                throw new InvalidDataException("NovelAI sent malformed chat stream data.");
            if (Field(json, "error") is fsData error && !error.IsNull)
                throw new InvalidDataException("NovelAI reported an error during chat generation.");
            var choices = Field(json, "choices");
            if (choices?.IsList != true)
                throw new InvalidDataException("NovelAI sent an unrecognized chat stream event.");
            if (choices.AsList.Count == 0) return; // usage-only trailer
            var choice = choices.AsList[0];
            if (!choice.IsDictionary) throw new InvalidDataException("Invalid NovelAI chat choice.");
            hasChoice = true;
            text.Append(StringField(choice, "text") ?? StringField(Field(choice, "message"), "content")
                ?? StringField(Field(choice, "delta"), "content"));
            string reason = StringField(choice, "finish_reason");
            if (reason == "error") throw new InvalidDataException("NovelAI reported a generation failure.");
            if (!string.IsNullOrEmpty(reason)) finish = reason;
        }

        using var reader = new StringReader(raw ?? "");
        string line;
        while ((line = reader.ReadLine()) != null && !done)
        {
            if (line.Length == 0) { ReadEvent(); continue; }
            if (line.StartsWith("event:", StringComparison.Ordinal) &&
                line.Substring(6).Trim().Equals("error", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("NovelAI sent a chat stream error event.");
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            if (data.Length > 0) data.Append('\n');
            data.Append(line.Substring(5));
        }
        ReadEvent();
        if (!hasChoice || (!done && finish.Length == 0))
            throw new InvalidDataException("NovelAI chat stream ended without a complete response.");
        return (text.ToString().TrimStart('\r', '\n'), finish);
    }

    private static fsData Field(fsData obj, string name) =>
        obj?.IsDictionary == true && obj.AsDictionary.TryGetValue(name, out var value) ? value : null;

    private static string StringField(fsData obj, string name)
    {
        var field = Field(obj, name);
        return field?.IsString == true && field.AsString.Length > 0 ? field.AsString : null;
    }
}
