using System.Text;
using System.Text.Json;

namespace FastFileLib.AI;

/// <summary>Display text deltas immediately. Only completed messages can reach the tool dispatcher.</summary>
internal static class AssistantStream
{
    public static async Task<JsonElement> ReadAsync(Stream stream, bool claude, IProgress<string> progress, CancellationToken token)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        var data = new StringBuilder();
        int remaining = 8 * 1024 * 1024;
        var blocks = new List<object>();
        string? stop = null;
        JsonElement block = default;
        var fragments = new StringBuilder();
        while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
        {
            if ((remaining -= line.Length + 1) < 0) throw new InvalidDataException("The reply exceeded the streaming limit.");
            if (line.StartsWith("data:", StringComparison.Ordinal)) data.AppendLine(line[5..].TrimStart());
            if (line.Length != 0 || data.Length == 0) continue;
            var json = data.ToString();
            data.Clear();
            if (json.Trim() == "[DONE]") break;
            var item = JsonSerializer.Deserialize<JsonElement>(json);
            string? type = item.GetProperty("type").GetString();
            if (type is "error" or "response.failed" or "response.incomplete") break;
            if (!claude)
            {
                if (type == "response.output_text.delta") progress.Report(item.GetProperty("delta").GetString()!);
                if (type == "response.completed") return item.GetProperty("response");
                continue;
            }

            if (type is "content_block_start" or "content_block_delta" or "content_block_stop" &&
                item.GetProperty("index").GetInt32() != blocks.Count) break;
            switch (type)
            {
                case "content_block_start":
                    if (block.ValueKind != JsonValueKind.Undefined) throw new InvalidDataException("Unexpected content block.");
                    block = item.GetProperty("content_block");
                    fragments.Clear();
                    if (block.TryGetProperty("text", out var text)) fragments.Append(text.GetString());
                    break;
                case "content_block_delta":
                    var delta = item.GetProperty("delta");
                    switch (delta.GetProperty("type").GetString())
                    {
                        case "text_delta":
                            string part = delta.GetProperty("text").GetString()!;
                            fragments.Append(part);
                            progress.Report(part);
                            break;
                        case "input_json_delta":
                            fragments.Append(delta.GetProperty("partial_json").GetString());
                            break;
                    }
                    break;
                case "content_block_stop":
                    switch (block.GetProperty("type").GetString())
                    {
                        case "text":
                            blocks.Add(new { type = "text", text = fragments.ToString() });
                            break;
                        case "tool_use":
                            blocks.Add(new { type = "tool_use", id = block.GetProperty("id"), name = block.GetProperty("name"),
                                input = fragments.Length == 0 ? block.GetProperty("input") :
                                    JsonSerializer.Deserialize<JsonElement>(fragments.ToString()) });
                            break;
                        default:
                            throw new InvalidDataException("Unsupported response block. Choose a model with standard tool calls.");
                    }
                    block = default;
                    break;
                case "message_delta":
                    stop = item.GetProperty("delta").GetProperty("stop_reason").GetString();
                    break;
                case "message_stop" when block.ValueKind == JsonValueKind.Undefined && stop != null:
                    return JsonSerializer.SerializeToElement(new { stop_reason = stop, content = blocks });
            }
        }
        throw new InvalidDataException("The stream ended without a complete reply. No changes applied.");
    }
}
