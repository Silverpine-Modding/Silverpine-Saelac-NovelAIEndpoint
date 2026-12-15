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
        string data = null;
        StringBuilder multiline = null;
        bool hasChoice = false, done = false;
        string finish = "";
        void ReadEvent()
        {
            if (data == null) return;
            string payload = multiline == null ? data : multiline.ToString();
            data = null;
            multiline = null;
            if (string.IsNullOrWhiteSpace(payload)) return;
            payload = payload.Trim();
            if (payload == "[DONE]") { done = true; return; }
            var choice = ReadChoice(payload, allowUsage: true);
            if (!choice.HasValue) return;
            hasChoice = true;
            text.Append(choice.Value.Text);
            if (!string.IsNullOrEmpty(choice.Value.FinishReason)) finish = choice.Value.FinishReason;
        }

        using var reader = new StringReader(raw ?? "");
        string line;
        if (reader.Peek() == '\uFEFF') reader.Read();
        while (!done && (line = reader.ReadLine()) != null)
        {
            if (line.Length == 0) { ReadEvent(); continue; }
            if (line.StartsWith("event:", StringComparison.Ordinal) &&
                line.Substring(6).Trim().Equals("error", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("NovelAI sent a chat stream error event.");
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            // A normal token is one data line. Only join multi-line events.
            int start = line.Length > 5 && line[5] == ' ' ? 6 : 5;
            if (data == null) data = line.Substring(start);
            else (multiline ??= new StringBuilder(data)).Append('\n').Append(line, start, line.Length - start);
        }
        ReadEvent();
        if (!hasChoice || (!done && finish.Length == 0))
            throw new InvalidDataException("NovelAI chat stream ended without a complete response.");
        return (text.ToString().TrimStart('\r', '\n'), finish);
    }

    internal static string ReadCompletion(string payload) =>
        ReadChoice(payload, allowUsage: false).Value.Text;

    // Both transports carry the same choice fields. Reject an error even
    // when the provider includes partial text in a successful HTTP response.
    private static (string Text, string FinishReason)? ReadChoice(string payload, bool allowUsage)
    {
        var json = ParseObject(payload);
        CheckError(json);
        var choices = Field(json, "choices");
        if (choices?.IsList != true)
            throw new InvalidDataException("NovelAI sent an unrecognized response.");
        if (choices.AsList.Count == 0)
        {
            if (allowUsage) return null;
            throw new InvalidDataException("NovelAI returned no completion choices.");
        }
        var choice = choices.AsList[0];
        if (choice?.IsDictionary != true) throw new InvalidDataException("Invalid NovelAI choice.");
        var message = Field(choice, "message");
        var delta = Field(choice, "delta");
        CheckError(choice);
        CheckError(message);
        CheckError(delta);
        string reason = StringField(choice, "finish_reason");
        if (string.Equals(reason, "error", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("NovelAI reported a generation failure.");
        return (StringField(choice, "text") ?? StringField(message, "content") ??
            StringField(delta, "content") ?? "", reason);
    }

    private static fsData ParseObject(string payload)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(payload) && !fsJsonParser.Parse(payload, out var json).Failed &&
                json?.IsDictionary == true) return json;
        }
        catch (Exception ex) when (ex is FormatException || ex is ArgumentException ||
            ex is IndexOutOfRangeException || ex is OverflowException || ex is InvalidOperationException)
        {
            // FullSerializer can throw for truncated strings or invalid numbers.
            // Do not pass the parser's input or error text into the game log.
        }
        throw new InvalidDataException("NovelAI sent malformed response data.");
    }

    private static void CheckError(fsData obj)
    {
        if (Field(obj, "error") is fsData error && !error.IsNull)
            throw new InvalidDataException("NovelAI reported an error during generation.");
    }

    private static fsData Field(fsData obj, string name) =>
        obj?.IsDictionary == true && obj.AsDictionary.TryGetValue(name, out var value) ? value : null;

    private static string StringField(fsData obj, string name)
    {
        var field = Field(obj, name);
        if (field == null || field.IsNull) return null;
        if (!field.IsString) throw new InvalidDataException("Invalid NovelAI chat text field.");
        return field.AsString.Length > 0 ? field.AsString : null;
    }
}
