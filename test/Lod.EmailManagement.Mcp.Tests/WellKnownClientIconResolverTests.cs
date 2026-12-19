using Lod.EmailManagement.Mcp.Pages;

namespace Lod.EmailManagement.Mcp.Tests;

public sealed class WellKnownClientIconResolverTests
{
    [Theory]
    [InlineData("Claude Desktop", "claude", "Claude")]
    [InlineData("Anthropic Workbench", "claude", "Claude")]
    [InlineData("ChatGPT", "chatgpt", "ChatGPT")]
    [InlineData("OpenAI Connector", "chatgpt", "ChatGPT")]
    [InlineData("Muse", "muse", "Muse")]
    [InlineData("Gemini CLI", "gemini", "Gemini")]
    [InlineData("Antigravity IDE", "gemini", "Gemini")]
    [InlineData("Visual Studio Code", "vscode", "VS Code")]
    [InlineData("GitHub Copilot", "copilot", "GitHub Copilot")]
    [InlineData("GitHub Copilot for VS Code", "copilot", "GitHub Copilot")]
    [InlineData("Cursor IDE", "cursor", "Cursor")]
    [InlineData("Windsurf", "windsurf", "Windsurf")]
    [InlineData("JetBrains Rider", "jetbrains", "JetBrains")]
    [InlineData("MCP Inspector", "inspector", "MCP Inspector")]
    public void Resolve_MatchesWellKnownClientNames(string clientName, string expectedKey, string expectedLabel)
    {
        ClientIconInfo result = WellKnownClientIconResolver.Resolve(clientName);

        Assert.Equal(expectedKey, result.Key);
        Assert.Equal(expectedLabel, result.Label);
    }

    [Theory]
    [InlineData("Unnamed Client", "https://claude.ai/api/mcp/auth_callback", "claude")]
    [InlineData("Custom App", "https://chatgpt.com/connector_platform_oauth_redirect", "chatgpt")]
    [InlineData("IDE", "vscode://ms-vscode.mcp/callback", "vscode")]
    [InlineData("IDE", "https://github.com/login/oauth/callback", "copilot")]
    [InlineData("IDE", "cursor://anysphere.cursor-retrieval/callback", "cursor")]
    public void Resolve_FallsBackToRedirectUriTokens(string clientName, string redirectUri, string expectedKey)
    {
        ClientIconInfo result = WellKnownClientIconResolver.Resolve(clientName, [redirectUri]);

        Assert.Equal(expectedKey, result.Key);
    }

    [Fact]
    public void Resolve_ReturnsDefaultForUnknownClient()
    {
        ClientIconInfo result = WellKnownClientIconResolver.Resolve("My Custom Script", ["http://127.0.0.1:41000/callback"]);

        Assert.Equal("default", result.Key);
        Assert.Equal("MCP Client", result.Label);
        Assert.Equal("Unrecognized client", result.Vendor);
    }
}
