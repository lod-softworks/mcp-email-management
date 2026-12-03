# Important Files

Quick index for agents. Update as the repository grows.

| Path | Purpose |
|------|---------|
| `AGENTS.md` | Agent entry point; rules and skills index |
| `LICENSE` | MIT License |
| `README.md` | Human-facing project overview |
| `REQUIREMENTS.md` | Living PRD and implementation notes |
| `Lod.EmailManagement.slnx` | Solution file (at repository root) |
| `.agents/rules/` | Universal guardrails and process rules |
| `.agents/skills/` | Optional stack/workflow skills |
| `src/Lod.EmailManagement.Mcp/` | ASP.NET Core project root (API & MCP server) |
| `src/Lod.EmailManagement.Mcp/Configuration/ForwardedHeadersConfigurationExtensions.cs` | `AddConfiguredForwardedHeaders()`: accepts X-Forwarded-For and X-Forwarded-Proto only from loopback and the CIDRs in `ForwardedHeaders:TrustedNetworks`; invalid CIDRs stop startup |
| `test/Lod.EmailManagement.Mcp.Tests/` | Unit and integration tests project root |

## Rules

| File | When to read |
|------|----------------|
| `.agents/rules/scope-of-work.md` | Start of any task |
| `.agents/rules/code-guidelines.md` | Writing or reviewing code |
| `.agents/rules/adopting-this-template.md` | Bootstrapping or customizing agent guidance |
| `.agents/rules/git-committing.md` | Commits |
| `.agents/rules/pull-requests.md` | PRs and code review |

## Skills

| Directory | When to read |
|-----------|----------------|
| `.agents/skills/dotnet/` | C# / .NET work |
