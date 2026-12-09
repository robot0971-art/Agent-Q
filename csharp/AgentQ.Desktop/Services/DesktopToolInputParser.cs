using System.Text.Json;

namespace AgentQ.Desktop.Services;

public static class DesktopToolInputParser
{
    public static Dictionary<string, object?> Parse(object? input)
    {
        return input switch
        {
            JsonElement json when json.ValueKind == JsonValueKind.Object => ParseObject(json),
            string rawJson => ParseRawJson(rawJson),
            IReadOnlyDictionary<string, object?> values => new Dictionary<string, object?>(values, StringComparer.Ordinal),
            _ => []
        };
    }

    // Like Parse, but reports input that is not a JSON object instead of silently treating it
    // as empty, so the caller can hand the model an error it can correct. A missing or empty
    // input still counts as an empty object (models send that for tools without arguments).
    public static bool TryParse(object? input, out Dictionary<string, object?> values, out string error)
    {
        error = string.Empty;
        switch (input)
        {
            case null:
                values = [];
                return true;
            case JsonElement json when json.ValueKind == JsonValueKind.Object:
                values = ParseObject(json);
                return true;
            case JsonElement json when json.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null:
                values = [];
                return true;
            case JsonElement json:
                values = [];
                error = $"Tool input must be a JSON object, but got {json.ValueKind}.";
                return false;
            case string rawJson when string.IsNullOrWhiteSpace(rawJson):
                values = [];
                return true;
            case string rawJson:
                try
                {
                    using var document = JsonDocument.Parse(rawJson);
                    if (document.RootElement.ValueKind != JsonValueKind.Object)
                    {
                        values = [];
                        error = $"Tool input must be a JSON object, but got {document.RootElement.ValueKind}.";
                        return false;
                    }

                    values = ParseObject(document.RootElement);
                    return true;
                }
                catch (JsonException ex)
                {
                    values = [];
                    error = $"Tool input is not valid JSON: {ex.Message}";
                    return false;
                }
            default:
                values = Parse(input);
                return true;
        }
    }

    private static Dictionary<string, object?> ParseRawJson(string rawJson)
    {
        try
        {
            using var document = JsonDocument.Parse(rawJson);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? ParseObject(document.RootElement)
                : [];
        }
        catch
        {
            return [];
        }
    }

    private static Dictionary<string, object?> ParseObject(JsonElement element)
    {
        var values = new Dictionary<string, object?>();
        foreach (var property in element.EnumerateObject())
        {
            values[property.Name] = ParseValue(property.Value);
        }

        return values;
    }

    private static object? ParseValue(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Object => ParseObject(element),
            JsonValueKind.Array => element.EnumerateArray().Select(ParseValue).ToList(),
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number when element.TryGetInt32(out var intValue) => intValue,
            JsonValueKind.Number when element.TryGetInt64(out var longValue) => longValue,
            JsonValueKind.Number => element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => null,
            _ => element.GetRawText()
        };
    }
}
