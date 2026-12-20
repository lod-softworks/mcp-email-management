# Email Management MCP

An ASP.NET Core (`.NET 10`) service providing a [Model Context Protocol (MCP)](https://modelcontextprotocol.io/) server for autonomous AI agents and automated workflows to interact with email mailboxes, folders, and messages via IMAP and SMTP, secured by a built-in OAuth 2.1 authorization server with Dynamic Client Registration and per-client tool and mailbox permissions.

## Features

- **Streamable HTTP MCP Server (`/mcp`)**: Powered by the official [`ModelContextProtocol.AspNetCore`](https://www.nuget.org/packages/ModelContextProtocol.AspNetCore) (`2.4.1`) SDK.
- **Built-in OAuth 2.1 Authorization Server + Dynamic Client Registration (RFC 7591)**:
  - Protected Resource Metadata (`/.well-known/oauth-protected-resource/mcp`, RFC 9728) and `WWW-Authenticate` Bearer challenge headers.
  - Authorization Server Metadata (`/.well-known/oauth-authorization-server`, RFC 8414) advertising `registration_endpoint` (`/oauth/register`).
  - Dynamic Client Registration (`POST /oauth/register`) supporting `authorization_code` + `refresh_token` grants, public (`none`) and confidential (`client_secret_post`, `client_secret_basic`) clients, strict `https://` and loopback `http://` redirect URI validation, and bounded ephemeral pending storage.
  - Mandatory PKCE (`S256`), single-use rotating refresh tokens (`refresh_token`) with an idempotent rotation grace window, RFC 8707 `resource` indicator validation, token revocation (`/oauth/revoke`), and per-IP rate limiting on registration and consent submissions.
- **Multi-User Microsoft OAuth Console & Per-Client Scoping**:
  - Consent (`/oauth/authorize`) and client management (`/clients`) are protected by identity-only Microsoft OAuth (`consumers` personal accounts by default) and a configurable email/username whitelist (`MicrosoftAuth:AllowedUsers`).
  - Approved clients are assigned specific **MCP tools** and specific **global mailboxes** at consent time and can be updated live in `/clients` (`Refined Console` UI with light/dark theme support).
  - Enforced across `list_mailboxes`, `tools/list`, and `tools/call`.
- **IMAP / SMTP Email Operations**:
  - Powered by [MailKit](https://github.com/jstedfast/MailKit): list mailboxes and folder hierarchies, create folders, list paginated summaries, read messages, download attachments (`download_attachment`), move, trash (soft delete), archive, mark read/unread, flag/unflag, and send emails (`send_email`, governed by per-client tool + mailbox allowlists).
- **Lod Softworks Infrastructure**:
  - `AddAzureKeyVault()` (`AzureKeyVault:VaultUri`, with fallback checks for `AzureKeyVault:Url`, `AzureKeyVault:Uri`, and `KeyVault:VaultUri`) via `DefaultAzureCredential`.
  - `AddConfiguredDataProtection("lod-email-management-mcp")` with optional `DataProtection:KeysPath` file-system persistence for the HS256 JWT signing key (`oauth-signing-key.protected`), approved OAuth clients (`oauth-clients.protected`), and SHA-256-hashed refresh tokens (`oauth-refresh-tokens.protected`).
  - `AddConfiguredForwardedHeaders()` + `UseForwardedHeaders()` trusting loopback and explicitly configured `ForwardedHeaders:TrustedNetworks` CIDRs.
  - Standard ASP.NET Core health checks mapped at `/health`.
- **Logging & Configurable Audit Database**:
  - Structured standard .NET logging (`ILogger`) across startup, MailKit IMAP/SMTP factories and services, OAuth persistence, and MCP request filters.
  - Configurable ASP.NET Core HTTP logging (`HttpLogging`) logging method, path, status, duration, and safe headers while excluding query strings, bodies, and credential headers (with `/health` and static files excluded by default).
  - Optional SQLite EF Core audit logging (`AuditLogging`) for MCP tool calls and console UI access, with automatic parent directory creation before migration, optional sanitized tool-argument capture (email bodies and secrets redacted), and a read-only `/audit` viewer page in the sidebar.

---

## MCP Tools Reference

When connected via an MCP client, the following tools can be assigned per client:

| Tool Name | Parameters | Description |
|-----------|------------|-------------|
| `list_mailboxes` | _None_ | Lists configured mailboxes accessible to the calling client. |
| `list_folders` | `mailboxId` | Lists all folders and child folders for an authorized mailbox. |
| `create_folder` | `mailboxId`, `folderName`, `parentFolderId?` | Creates a new folder or directory in an authorized mailbox. |
| `list_folder_items` | `mailboxId`, `folderId`, `limit?`, `offset?`, `unreadOnly?` | Lists email summaries in a folder with pagination. |
| `get_item` | `mailboxId`, `folderId`, `itemId`, `includeBodyHtml?` | Retrieves full email content, headers, body, and attachment metadata. |
| `download_attachment` | `mailboxId`, `folderId`, `itemId`, `attachmentId` | Downloads an email attachment, returning metadata and base64-encoded content. |
| `move_item` | `mailboxId`, `sourceFolderId`, `targetFolderId`, `itemId` | Moves an email message to a different target folder. |
| `trash_item` | `mailboxId`, `folderId`, `itemId` | Moves an email message to the mailbox's designated Trash folder. |
| `archive_item` | `mailboxId`, `folderId`, `itemId` | Moves an email message to the mailbox's designated Archive folder. |
| `mark_item_read` | `mailboxId`, `folderId`, `itemId` | Marks an email message as read. |
| `mark_item_unread` | `mailboxId`, `folderId`, `itemId` | Marks an email message as unread. |
| `mark_item_flagged` | `mailboxId`, `folderId`, `itemId` | Marks an email message as flagged (starred/important). |
| `mark_item_unflagged` | `mailboxId`, `folderId`, `itemId` | Removes the flagged (starred/important) flag from an email message. |
| `send_email` | `mailboxId`, `to`, `subject`, `bodyText`, `bodyHtml?`, `cc?`, `bcc?` | Sends an email via SMTP from an authorized mailbox (requires granting `send_email` to the client). |

---

## Configuration & Azure Key Vault

Non-sensitive configuration lives in `src/Lod.EmailManagement.Mcp/appsettings.json`, while secrets—such as mailbox passwords and Microsoft OAuth credentials—live in **Azure Key Vault** (or .NET User Secrets in local development).

### OAuth & Dynamic Client Registration (`OAuth`)

- `OAuth:Issuer`: Public OAuth issuer URL (e.g., `https://email-mcp.example.com`).
- `OAuth:ResourceUri`: Protected MCP resource URL (e.g., `https://email-mcp.example.com/mcp`).
- `OAuth:RefreshTokenRotationGraceSeconds`: In-memory grace window in seconds allowing concurrent or retried `refresh_token` requests to receive the already-rotated replacement token idempotently (default `30`; `0` disables grace replay).
- `OAuth:MaxPendingClients`: Maximum unapproved pending DCR registrations in memory (default `100`).
- `OAuth:PendingClientLifetimeMinutes`: Expiration window for pending DCR registrations (default `15`).
- `OAuth:AllowedRedirectHosts`: Optional allowlist of `https://` redirect hostnames; when empty, any valid public `https://` host is accepted alongside loopback `http://` (`localhost`, `127.0.0.1`, `::1`).
- `OAuth:RegistrationRateLimitPermits` / `OAuth:RegistrationRateLimitWindowMinutes`: Per-IP fixed-window limit for `POST /oauth/register` (default `10` per `15` minutes).
- `OAuth:AuthorizeRateLimitPermits` / `OAuth:AuthorizeRateLimitWindowMinutes`: Per-IP fixed-window limit for `POST /oauth/authorize` (default `10` per `15` minutes).

### Microsoft OAuth Console Authentication (`MicrosoftAuth`)

- `MicrosoftAuth:ClientId`: Microsoft App Registration Application (client) ID.
- `MicrosoftAuth:ClientSecret`: Microsoft App Registration client secret.
- `MicrosoftAuth:Tenant`: Microsoft OAuth tenant segment (default `"consumers"` for personal Microsoft accounts).
- `MicrosoftAuth:AllowedUsers`: Array of whitelisted Microsoft account emails/usernames (case-insensitive; empty denies all users).
- `MicrosoftAuth:Scopes`: Optional additional Microsoft OAuth scopes.

Register your callback URI in the Microsoft App Registration as `https://<your-domain>/signin-microsoft` (or `http://localhost:5077/signin-microsoft` / `https://localhost:7021/signin-microsoft` for local development).

### Mailboxes (`Mailboxes` & `Passwords`)

Global mailbox accounts are defined under `Mailboxes` in `appsettings.json` (or configuration/Key Vault), with matching passwords under `Passwords`:

> [!NOTE]
> **Optional IMAP & SMTP Usernames**:
> - `ImapUserName` *(optional)*: The login username for IMAP. Defaults to `EmailAddress` when omitted.
> - `SmtpUserName` *(optional)*: The login username for SMTP. Defaults to `ImapUserName` (if provided), or `EmailAddress`.

### Production Hosting, Data Protection & Azure Key Vault

- `AzureKeyVault:VaultUri`: Azure Key Vault URI (e.g., `https://<your-vault>.vault.azure.net/`). Leaving it blank skips Key Vault initialization in local development.
- `DataProtection:KeysPath`: Persistent directory path for ASP.NET Core Data Protection keys and encrypted OAuth state (`oauth-signing-key.protected`, `oauth-clients.protected`, `oauth-refresh-tokens.protected`).
- `ForwardedHeaders:TrustedNetworks`: List of reverse proxy CIDR ranges (e.g., `["172.22.0.0/16"]`). When empty, only loopback is trusted.

### HTTP Logging (`HttpLogging`)

ASP.NET Core HTTP request/response logging is enabled by default via `Microsoft.AspNetCore.HttpLogging.HttpLoggingMiddleware`:

- `HttpLogging:Enabled`: Enable/disable HTTP logging middleware (default `true`).
- `HttpLogging:CombineLogs`: Emit request and response as a single combined log entry (default `true`).
- `HttpLogging:ExcludeHealthCheck`: Suppress `/health` logs (default `true`).
- `HttpLogging:ExcludeStaticFiles`: Suppress `/css/*`, `/images/*`, and `/favicon.ico` logs (default `true`).
- `HttpLogging:AllowedRequestHeaders` / `HttpLogging:AllowedResponseHeaders`: Optional extra headers to log. Sensitive headers (`Authorization`, `Cookie`, `Set-Cookie`, `X-API-Key`, `Proxy-Authorization`), query strings, and request/response bodies are always excluded.

### Audit Logging Database (`AuditLogging`)

Tool call and console UI access audit logging to SQLite (via Entity Framework Core) is opt-in:

```json
"AuditLogging": {
  "Enabled": true,
  "ConnectionString": "Data Source=/data/audit/email-mcp-audit.db",
  "LogToolCalls": true,
  "LogUiAccess": true,
  "IncludeToolArguments": false,
  "AutoMigrate": true
}
```

- Falls back to `ConnectionStrings:AuditLog` if `AuditLogging:ConnectionString` is blank.
- Automatically creates the database file's parent directory before opening SQLite or applying EF Core migrations (`AutoMigrate`).
- When `IncludeToolArguments` is `true`, sensitive fields (`bodyText`, `bodyHtml`, `body`, `password`, `secret`, `token`, `contentBase64`, etc.) are replaced with `[REDACTED]`.
- View recorded entries on the authenticated read-only **`/audit`** page in the console sidebar.

Store secrets in Azure Key Vault using `--` as the configuration hierarchy separator:

```bash
# Store Microsoft OAuth credentials and allowed console users
az keyvault secret set --vault-name "<your-key-vault-name>" \
  --name "MicrosoftAuth--ClientId" \
  --value "<microsoft-client-id>"

az keyvault secret set --vault-name "<your-key-vault-name>" \
  --name "MicrosoftAuth--ClientSecret" \
  --value "<microsoft-client-secret>"

az keyvault secret set --vault-name "<your-key-vault-name>" \
  --name "MicrosoftAuth--AllowedUsers--0" \
  --value "you@outlook.com"

# Store mailbox passwords mapped to mailbox Ids defined in appsettings.json
az keyvault secret set --vault-name "<your-key-vault-name>" \
  --name "Passwords--personal" \
  --value "app-specific-password-for-personal"

az keyvault secret set --vault-name "<your-key-vault-name>" \
  --name "Passwords--work" \
  --value "app-specific-password-for-work"
```

#### Local Development (User Secrets)

```bash
dotnet user-secrets set "MicrosoftAuth:ClientId" "<microsoft-client-id>" --project src/Lod.EmailManagement.Mcp
dotnet user-secrets set "MicrosoftAuth:ClientSecret" "<microsoft-client-secret>" --project src/Lod.EmailManagement.Mcp
dotnet user-secrets set "MicrosoftAuth:AllowedUsers:0" "you@outlook.com" --project src/Lod.EmailManagement.Mcp
dotnet user-secrets set "Passwords:personal" "local-dev-personal-password" --project src/Lod.EmailManagement.Mcp
dotnet user-secrets set "Passwords:work" "local-dev-work-password" --project src/Lod.EmailManagement.Mcp
```

---

## Connecting AI Agents (MCP)

Point any OAuth-capable MCP client (Claude, ChatGPT, Cursor, VS Code, Muse, MCP Inspector) at `/mcp`:

```json
{
  "mcpServers": {
    "email-management": {
      "url": "https://<your-domain>/mcp"
    }
  }
}
```

The client discovers OAuth metadata automatically (`/.well-known/oauth-protected-resource/mcp` and `/.well-known/oauth-authorization-server`), registers via `/oauth/register`, and opens `/oauth/authorize` so an authorized user can sign in with Microsoft and choose which mailboxes and tools the client can access.

---

## Getting Started

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- Azure Key Vault instance (optional for local development)

### Running Locally

```bash
dotnet run --project src/Lod.EmailManagement.Mcp
```

Default development URLs:

- HTTP: `http://localhost:5077`
- HTTPS: `https://localhost:7021`
- Overview / Console UI: `/`
- Client management UI: `/clients`
- DCR endpoint: `/oauth/register`
- Authorization UI: `/oauth/authorize`
- MCP endpoint: `/mcp`
- Health check: `/health` (`Healthy`)

### Running Tests

```bash
dotnet test Lod.EmailManagement.slnx
```

---

## Repository Documentation

- **[REQUIREMENTS.md](REQUIREMENTS.md)**: Product Requirements Document (PRD) detailing architecture, OAuth 2.1 + DCR flow, data models, and implementation specifics.
- **[AGENTS.md](AGENTS.md)**: Index and conventions for AI agents working in this repository.
- **[.agents/skills/dotnet/](.agents/skills/dotnet/)**: C# and .NET coding standards from Lod Softworks.

---

## License

This project is licensed under the MIT License - see the [LICENSE](LICENSE) file for details.
