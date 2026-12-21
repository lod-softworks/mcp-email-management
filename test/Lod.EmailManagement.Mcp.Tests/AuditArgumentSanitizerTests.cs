using System.Text.Json;
using Lod.EmailManagement.Mcp.Audit;

namespace Lod.EmailManagement.Mcp.Tests;

public sealed class AuditArgumentSanitizerTests
{
    [Fact]
    public void Sanitize_ReturnsNullForNullAndEmptyObjectForEmpty()
    {
        Assert.Null(AuditArgumentSanitizer.Sanitize(null));
        Assert.Equal("{}", AuditArgumentSanitizer.Sanitize(new Dictionary<string, JsonElement>()));
    }

    [Fact]
    public void Sanitize_RedactsSensitiveFieldsAndPreservesSafeFields()
    {
        using JsonDocument doc = JsonDocument.Parse(
            """
            {
              "mailboxId": "personal",
              "folderId": "INBOX",
              "limit": 25,
              "bodyText": "private message text",
              "bodyHtml": "<p>secret html</p>",
              "password": "my-password",
              "contentBase64": "AQIDBA==",
              "nested": {
                "token": "raw-token",
                "apiKey": "secret-key",
                "subject": "Status"
              }
            }
            """);

        Dictionary<string, JsonElement> args = [];
        foreach (JsonProperty property in doc.RootElement.EnumerateObject())
        {
            args[property.Name] = property.Value.Clone();
        }

        string? sanitized = AuditArgumentSanitizer.Sanitize(args);
        Assert.NotNull(sanitized);

        using JsonDocument parsed = JsonDocument.Parse(sanitized);
        JsonElement root = parsed.RootElement;
        Assert.Equal("personal", root.GetProperty("mailboxId").GetString());
        Assert.Equal("INBOX", root.GetProperty("folderId").GetString());
        Assert.Equal(25, root.GetProperty("limit").GetInt32());
        Assert.Equal("[REDACTED]", root.GetProperty("bodyText").GetString());
        Assert.Equal("[REDACTED]", root.GetProperty("bodyHtml").GetString());
        Assert.Equal("[REDACTED]", root.GetProperty("password").GetString());
        Assert.Equal("[REDACTED]", root.GetProperty("contentBase64").GetString());
        Assert.Equal("[REDACTED]", root.GetProperty("nested").GetProperty("token").GetString());
        Assert.Equal("[REDACTED]", root.GetProperty("nested").GetProperty("apiKey").GetString());
        Assert.Equal("Status", root.GetProperty("nested").GetProperty("subject").GetString());
    }

    [Fact]
    public void Sanitize_TruncatesWhenSerializedLengthExceedsMaxLength()
    {
        Dictionary<string, JsonElement> args = new()
        {
            ["subject"] = JsonDocument.Parse("\"a very long subject line that exceeds the limit\"").RootElement.Clone()
        };

        string? sanitized = AuditArgumentSanitizer.Sanitize(args, maxLength: 24);
        Assert.NotNull(sanitized);
        Assert.Equal(24, sanitized.Length);
        Assert.EndsWith("...", sanitized, StringComparison.Ordinal);
    }
}
