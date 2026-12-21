namespace Lod.EmailManagement.Mcp.Pages;

/// <summary>
/// Icon metadata resolved for a dynamically registered OAuth MCP client.
/// </summary>
public sealed record class ClientIconInfo(string Key, string Label, string Vendor);

/// <summary>
/// Maps well-known MCP client names and redirect URIs to consistent icon identifiers.
/// </summary>
public static class WellKnownClientIconResolver
{
    private static readonly (string Key, string Label, string Vendor, string[] Tokens)[] WellKnownClients =
    [
        ("claude", "Claude", "Anthropic", ["claude", "anthropic"]),
        ("chatgpt", "ChatGPT", "OpenAI", ["chatgpt", "openai"]),
        ("muse", "Muse", "Muse", ["muse"]),
        ("gemini", "Gemini", "Google", ["gemini", "antigravity", "google"]),
        ("copilot", "GitHub Copilot", "GitHub", ["copilot", "github"]),
        ("vscode", "VS Code", "Microsoft", ["vscode", "vs code", "visual studio code"]),
        ("cursor", "Cursor", "Anysphere", ["cursor"]),
        ("windsurf", "Windsurf", "Codeium", ["windsurf", "codeium"]),
        ("jetbrains", "JetBrains", "JetBrains", ["jetbrains", "rider", "intellij"]),
        ("inspector", "MCP Inspector", "Model Context Protocol", ["inspector", "modelcontextprotocol"])
    ];

    public static ClientIconInfo Resolve(string? clientName, IReadOnlyList<string>? redirectUris = null)
    {
        if (!string.IsNullOrWhiteSpace(clientName))
        {
            foreach ((string key, string label, string vendor, string[] tokens) in WellKnownClients)
            {
                if (MatchesAnyToken(clientName, tokens))
                {
                    return new ClientIconInfo(key, label, vendor);
                }
            }
        }

        if (redirectUris is not null)
        {
            foreach (string redirectUri in redirectUris)
            {
                if (string.IsNullOrWhiteSpace(redirectUri))
                {
                    continue;
                }

                foreach ((string key, string label, string vendor, string[] tokens) in WellKnownClients)
                {
                    if (MatchesAnyToken(redirectUri, tokens))
                    {
                        return new ClientIconInfo(key, label, vendor);
                    }
                }
            }
        }

        return new ClientIconInfo("default", "MCP Client", "Unrecognized client");
    }

    private static bool MatchesAnyToken(string value, string[] tokens)
    {
        foreach (string token in tokens)
        {
            if (value.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
