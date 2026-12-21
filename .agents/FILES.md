# Important Files

Quick index for agents. Update as the repository grows.

| Path | Purpose |
|------|---------|
| `AGENTS.md` | Agent entry point; rules and skills index |
| `LICENSE` | MIT License |
| `README.md` | Human-facing project overview and configuration guide |
| `REQUIREMENTS.md` | Living PRD and implementation notes |
| `Lod.EmailManagement.slnx` | Solution file (at repository root) |
| `.agents/rules/` | Universal guardrails and process rules |
| `.agents/skills/` | Optional stack/workflow skills |
| `src/Lod.EmailManagement.Mcp/` | ASP.NET Core project root (OAuth 2.1, Razor Pages UI, and MCP server) |
| `src/Lod.EmailManagement.Mcp/Program.cs` | App startup, Key Vault, Data Protection, Forwarded Headers, HTTP Logging, Audit Logging, Rate Limiting, Razor Pages, OAuth, Health Checks, and MCP wiring |
| `src/Lod.EmailManagement.Mcp/Configuration/` | Lod infrastructure extensions (`AzureKeyVault`, `DataProtection`, `ForwardedHeaders`, `HttpLogging`, `OAuthRateLimiting`), `AuditLoggingOptions`, `MicrosoftAuthOptions`, `OAuthServerOptions`, and `MailboxAccountOptions` |
| `src/Lod.EmailManagement.Mcp/Audit/` | EF Core SQLite audit logging (`AuditLogDbContext`, `ToolAuditLogEntry`, `UiAuditLogEntry`, migrations, `AuditDatabaseInitializer` with directory auto-creation, `AuditArgumentSanitizer`, `EfCoreAuditLogService`, `UiAuditLoggingMiddleware`) |
| `src/Lod.EmailManagement.Mcp/OAuth/` | Built-in OAuth 2.1 + DCR endpoints, multi-user Microsoft OAuth whitelist authorizer/policy, encrypted client & refresh token stores, PKCE, and validation |
| `src/Lod.EmailManagement.Mcp/Mcp/` | Dynamic tool catalog, global mailbox catalog, JWT/MCP auth configuration, and `tools/list` + `tools/call` per-client tool and mailbox authorization + audit filter |
| `src/Lod.EmailManagement.Mcp/Pages/` | Refined Console Razor Pages UI (`Index`, `Clients`, `Audit`, `Auth/AccessDenied`, `OAuth/Authorize`, `WellKnownClientIconResolver`, shared `_Layout` & `_ClientIcon`) |
| `src/Lod.EmailManagement.Mcp/wwwroot/` | Static CSS design tokens, favicons, Lod Softworks logos, and access-denied illustration |
| `src/Lod.EmailManagement.Mcp/Models/` | C# `record class` email and mailbox domain models |
| `src/Lod.EmailManagement.Mcp/Services/` | `EmailMcpTools` (14 MCP tools with `list_mailboxes` client scoping) and MailKit `ImapMailboxService`, `ImapClientFactory`, `SmtpClientFactory` |
| `test/Lod.EmailManagement.Mcp.Tests/` | Unit tests (MailKit services, Azure Key Vault, Data Protection, OAuth stores/validator, PKCE, Microsoft Auth whitelist/options, tool & mailbox policies, client icons) and `WebApplicationFactory` integration tests |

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
