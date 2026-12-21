using System.Text.Json;

namespace Lod.EmailManagement.Mcp.Audit;

/// <summary>
/// Serializes MCP tool arguments for audit storage while redacting sensitive email content and credentials.
/// </summary>
public static class AuditArgumentSanitizer
{
    private const string RedactedValue = "[REDACTED]";
    private const string TruncationSuffix = "...";

    private static readonly HashSet<string> SensitiveKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "bodyText",
        "bodyHtml",
        "body",
        "password",
        "secret",
        "token",
        "contentBase64",
        "authorization",
        "cookie",
        "clientSecret",
        "codeVerifier",
        "refreshToken",
        "apiKey"
    };

    public static string? Sanitize(
        IEnumerable<KeyValuePair<string, JsonElement>>? arguments,
        int maxLength = ToolAuditLogEntry.MaxArgumentsJsonLength)
    {
        if (arguments is null)
        {
            return null;
        }

        Dictionary<string, object?> sanitized = new(StringComparer.Ordinal);
        foreach (KeyValuePair<string, JsonElement> entry in arguments)
        {
            sanitized[entry.Key] = IsSensitiveKey(entry.Key)
                ? RedactedValue
                : SanitizeElement(entry.Value);
        }

        if (sanitized.Count == 0)
        {
            return "{}";
        }

        string json = JsonSerializer.Serialize(sanitized);
        if (maxLength <= 0 || json.Length <= maxLength)
        {
            return json;
        }

        if (maxLength <= TruncationSuffix.Length)
        {
            return json[..maxLength];
        }

        return string.Concat(json.AsSpan(0, maxLength - TruncationSuffix.Length), TruncationSuffix);
    }

    private static object? SanitizeElement(JsonElement element) =>
        element.ValueKind switch
        {
            JsonValueKind.Object => SanitizeObject(element),
            JsonValueKind.Array => SanitizeArray(element),
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.TryGetInt64(out long longValue) ? longValue : element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => element.GetRawText()
        };

    private static Dictionary<string, object?> SanitizeObject(JsonElement element)
    {
        Dictionary<string, object?> result = new(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            result[property.Name] = IsSensitiveKey(property.Name)
                ? RedactedValue
                : SanitizeElement(property.Value);
        }

        return result;
    }

    private static List<object?> SanitizeArray(JsonElement element)
    {
        List<object?> result = [];
        foreach (JsonElement item in element.EnumerateArray())
        {
            result.Add(SanitizeElement(item));
        }

        return result;
    }

    private static bool IsSensitiveKey(string key) => SensitiveKeys.Contains(key);
}
