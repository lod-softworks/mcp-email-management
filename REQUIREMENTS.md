# Product Requirements Document (PRD)

Maintain this file as a living requirements and implementation document. Agents should update it as product understanding evolves.

## Project Overview

**Email Management MCP** (`Lod.EmailManagement.Mcp`) is an ASP.NET Core (.NET 10) service that exposes a Model Context Protocol (MCP) server over Streamable HTTP (`/mcp`) using `ModelContextProtocol.AspNetCore` (`2.4.1`). It enables autonomous AI agents and automated workflows (such as Claude, ChatGPT, Cursor, Muse, and VS Code) to dynamically register via OAuth 2.0 Dynamic Client Registration (RFC 7591), authenticate via OAuth 2.1 with PKCE `S256`, and securely inspect, organize, and send email across authorized mailboxes via IMAP/SMTP.

The service connects to global email accounts via **IMAP/SMTP** (MailKit/MimeKit) and retrieves sensitive connection secrets (mailbox passwords, Microsoft OAuth credentials, etc.) securely from **Azure Key Vault**. Authorized operators sign in via Microsoft OAuth (`MicrosoftAuth:AllowedUsers`) in the built-in Razor Pages console to approve clients and assign both **MCP tool allowlists** and **mailbox allowlists** per client.

## Goals

- **Agentic Workflow Enablement**: Host a Streamable HTTP MCP server at `/mcp` using `ModelContextProtocol.AspNetCore` (`2.4.1`).
- **Built-in OAuth 2.1 Authorization Server + DCR (RFC 7591)**:
  - Publish RFC 9728 Protected Resource Metadata (`/.well-known/oauth-protected-resource/mcp`) and RFC 8414 Authorization Server Metadata (`/.well-known/oauth-authorization-server`).
  - Support Dynamic Client Registration (`POST /oauth/register`) for public (`none`) and confidential (`client_secret_post`, `client_secret_basic`) clients, strict `https://` and loopback `http://` redirect URI validation, and bounded ephemeral pending client storage.
  - Enforce mandatory PKCE (`S256`), single-use rotating refresh tokens (`refresh_token`) with an idempotent rotation grace window (`OAuth:RefreshTokenRotationGraceSeconds`), RFC 8707 `resource` indicator validation, token revocation (`POST /oauth/revoke`), and per-IP rate limiting on `/oauth/register` and `POST /oauth/authorize`.
  - Persist the auto-generated HS256 JWT signing key, owner-approved client registrations, and SHA-256-hashed refresh tokens encrypted via ASP.NET Core Data Protection (`DataProtection:KeysPath`).
- **Multi-User Microsoft OAuth Console & Per-Client Scoping**:
  - Authenticate operators via identity-only Microsoft OAuth (`SaveTokens = false`, default `consumers` tenant, configurable `MicrosoftAuth:AllowedUsers` email/username whitelist, hardened `SameSite=Lax` correlation cookie, and `OnRemoteFailure` handling).
  - Provide the "Refined Console" Razor Pages UI (`/`, `/clients`, `/oauth/authorize`, `/auth/access-denied`) with light/dark theme toggle, Lod Softworks branding, configured mailboxes overview, and per-client **tool** + **mailbox** checkboxes.
  - Enforce per-client `AllowedTools` and `AllowedMailboxes` across `tools/list`, `tools/call`, and `list_mailboxes`.
- **Protocol Standardization & Safe Deletions**: Connect to email backends via IMAP (retrieval, folder listing, moving, trashing, archiving) and SMTP (outgoing email delivery), ensuring item trashing moves messages to the designated Trash folder rather than permanently expunging them.
- **Observability & Configurable Audit Logging**: Provide structured standard .NET logging across startup, email, OAuth, and MCP services; configurable ASP.NET Core HTTP logging (`HttpLogging`) that excludes query strings, bodies, and credential headers; optional SQLite EF Core audit logging (`AuditLogging`, creating missing DB directories automatically before migration) for MCP tool calls and UI access; and a read-only `/audit` viewer page in the Refined Console sidebar.
- **Secure Secrets Management**: Zero hardcoded credentials; sensitive settings are loaded from Azure Key Vault via `DefaultAzureCredential` / Managed Identity.
- **Lod Softworks Compliance**: Strict adherence to Lod Softworks `.agents/skills/dotnet/guidelines.md` (file-scoped namespaces, `record class` models, primary constructors, explicit types over `var`, `new()`, no `Async` suffix on custom async methods, solution file at root, source under `src/`, tests under `test/`).

## Non-Goals (Out of Scope for Initial Version)

- Direct POP3 protocol support (IMAP is strictly preferred).
- Complex offline local message caching (EF Core is used strictly for optional tool and UI audit logging).
- End-user webmail client UI (the Razor Pages UI is strictly for OAuth consent, server info, and client permission management).
- Permanent hard-delete / expunge operations via agent tools.
- Unattended `client_credentials` grants for dynamically registered clients.
- Direct HTTP binary download endpoints outside MCP (attachment retrieval uses the `download_attachment` MCP tool).

---

## Architecture & System Design

```mermaid
flowchart TD
    subgraph Clients["Clients"]
        Agent["AI Agents (MCP Client)"]
        Operator["Authorized Operator (Browser)"]
    end

    subgraph Service["Lod.EmailManagement.Mcp (ASP.NET Core)"]
        subgraph Auth["OAuth 2.1 & Console Layer"]
            OAuthEndpoints["OAuth Endpoints (/.well-known/*, /oauth/register, /oauth/token, /oauth/revoke)"]
            RazorUI["Refined Console UI (/, /clients, /oauth/authorize, /auth/*)"]
            DataProtection["Data Protection Stores (Signing Key, Clients, Refresh Tokens)"]
        end

        subgraph Surface["MCP Surface"]
            MCPEndpoint["MCP Endpoint (/mcp, JWT Bearer + RFC 9728)"]
            AuthFilter["ToolAuthorizationFilter (AllowedTools + AllowedMailboxes)"]
        end

        subgraph Core["Core Application Layer"]
            ToolDispatcher["EmailMcpTools"]
            MailboxService["IMailboxService"]
        end

        subgraph Infrastructure["Infrastructure Layer"]
            KeyVault["Azure Key Vault Provider"]
            ImapAdapter["MailKit IMAP Adapter"]
            SmtpAdapter["MailKit SMTP Adapter"]
        end
    end

    subgraph External["External Services"]
        AKV["Azure Key Vault"]
        Msft["Microsoft OAuth"]
        MailServer["IMAP / SMTP Mail Server"]
    end

    Operator -->|Microsoft OAuth + Consent| RazorUI
    RazorUI --> Msft
    RazorUI --> DataProtection
    Agent -->|DCR + PKCE + Token| OAuthEndpoints
    OAuthEndpoints --> DataProtection
    Agent -->|Streamable HTTP + Bearer JWT| MCPEndpoint
    MCPEndpoint --> AuthFilter
    AuthFilter --> ToolDispatcher
    ToolDispatcher --> MailboxService
    MailboxService --> ImapAdapter
    MailboxService --> SmtpAdapter
    ImapAdapter --> KeyVault
    KeyVault --> AKV
    ImapAdapter --> MailServer
    SmtpAdapter --> MailServer
```

### Component Breakdown

1. **Configuration & Infrastructure (`src/Lod.EmailManagement.Mcp/Configuration/`)**:
   - `AzureKeyVaultExtensions.AddAzureKeyVault` loads Key Vault secrets via `DefaultAzureCredential` from `AzureKeyVault:VaultUri` (with fallbacks `AzureKeyVault:Url`, `AzureKeyVault:Uri`, `KeyVault:VaultUri`).
   - `DataProtectionExtensions.AddConfiguredDataProtection` sets application name `"lod-email-management-mcp"` and persists keys to `DataProtection:KeysPath` when configured.
   - `ForwardedHeadersConfigurationExtensions.AddConfiguredForwardedHeaders` + `app.UseForwardedHeaders()` handles `X-Forwarded-For` and `X-Forwarded-Proto` from loopback and configured `ForwardedHeaders:TrustedNetworks` CIDRs.
   - `OAuthRateLimitingExtensions.AddConfiguredOAuthRateLimiting` configures per-IP fixed-window rate limits for `POST /oauth/register` and `POST /oauth/authorize`.
   - `HttpLoggingSettings` + `HttpLoggingConfigurationExtensions.AddConfiguredHttpLogging` configures ASP.NET Core HTTP logging (safe headers, status, path, and duration only; excludes query strings, bodies, and sensitive headers; suppresses `/health` and static assets via `SensitivePathHttpLoggingInterceptor`).
   - `AuditLoggingOptions` configures optional SQLite EF Core audit logging (`Enabled`, `ConnectionString` / `ConnectionStrings:AuditLog`, `LogToolCalls`, `LogUiAccess`, `IncludeToolArguments`, `AutoMigrate`).
   - `OAuthServerOptions` is bound via `IOptionsMonitor` and validated at startup (`OAuthServerOptionsValidator`).
   - `MicrosoftAuthOptions` binds `ClientId`, `ClientSecret`, `Tenant` (default `"consumers"`), `AllowedUsers` (case-insensitive email/username list), and `Scopes`.
   - `MailboxAccountOptions` binds the global `Mailboxes` array.
2. **OAuth 2.1 + DCR Server (`src/Lod.EmailManagement.Mcp/OAuth/`)**:
   - `DataProtectionOAuthSigningKeyProvider` auto-generates a 64-byte HS256 signing key and persists it encrypted (`oauth-signing-key.protected`).
   - `DataProtectionOAuthClientStore` holds unapproved DCR clients in a bounded, TTL-expiring in-memory buffer and persists approved clients (including `AllowedTools` and `AllowedMailboxes`) encrypted (`oauth-clients.protected`).
   - `DataProtectionOAuthStore` holds single-use authorization codes in memory, persists SHA-256-hashed rotating refresh tokens encrypted (`oauth-refresh-tokens.protected`), validates `ClientId` and `resource` non-destructively before rotating, and maintains a short in-memory rotation grace window (`OAuth:RefreshTokenRotationGraceSeconds`).
   - `OAuthClientValidator` validates DCR redirect URIs (`https://` or loopback `http://`, optional `AllowedRedirectHosts`), RFC 8252 loopback port matching, client credential hashes, and `resource` indicators.
   - `OAuthEndpoints` maps discovery metadata, `POST /oauth/register`, `POST /oauth/token` (supporting omitted `client_id` for public `refresh_token` clients), and `POST /oauth/revoke`, with structured logging that never logs secrets or raw tokens.
   - `MicrosoftUserWhitelistAuthorizer`, `AllowedMicrosoftUserHandler`, and `ConfigureMicrosoftAccountOptions` authenticate operators via identity-only Microsoft OAuth (`SaveTokens = false`, hardened `SameSite=Lax` correlation cookie, `OnRemoteFailure` redirect to `/`) and enforce `MicrosoftAuth:AllowedUsers` via the `"OwnerPolicy"` authorization policy.
3. **MCP Auth, Tool & Mailbox Filtering (`src/Lod.EmailManagement.Mcp/Mcp/`)**:
   - `McpToolCatalog` enumerates registered `McpServerTool` definitions from `McpServerOptions.ToolCollection` and DI.
   - `ConfigurationMailboxCatalog` enumerates globally configured `Mailboxes` from `IConfiguration`.
   - `RegisteredClientToolAccessPolicy` checks approved client `AllowedTools`.
   - `RegisteredClientMailboxAccessPolicy` checks approved client `AllowedMailboxes`.
   - `ConfigureJwtBearerOptions` (`MapInboundClaims = false`) validates issued HS256 JWTs; `ConfigureMcpAuthenticationOptions` publishes RFC 9728 Protected Resource Metadata.
   - `ToolAuthorizationFilter` hooks `.WithRequestFilters(...)` with both `AddListToolsFilter` and `AddCallToolFilter` to enforce `IToolAccessPolicy.CanInvokeTool(clientId, toolName)` and (for all tools except `list_mailboxes`) `IMailboxAccessPolicy.CanAccessMailbox(clientId, mailboxId)`.
4. **Razor Pages Console UI (`src/Lod.EmailManagement.Mcp/Pages/` & `wwwroot/`)**:
   - `Pages/Shared/_Layout.cshtml` implements the "Refined Console" dashboard shell (sidebar with `Server Info` and `Clients` when signed in, minimal topbar when anonymous, Lod Softworks branding and cache-busted favicons, light/dark theme toggle, Microsoft sign-in/sign-out, and privacy/terms footer links).
   - `Pages/Index.cshtml` (`[AllowAnonymous]`) renders a minimal unauthenticated landing card (approved client count + Microsoft sign-in) for anonymous visitors, and the **Server Info** screen (endpoints, **Configured Mailboxes** status card, registered tools, and recent clients) for whitelisted users.
   - `Pages/Clients.cshtml` (`[Authorize(Policy = "OwnerPolicy")]`) lists approved and pending DCR clients with well-known client icons (`WellKnownClientIconResolver` + `Pages/Shared/_ClientIcon.cshtml`), lets authorized users update per-client **mailboxes** and **MCP tools** immediately, and supports deleting registrations while revoking active tokens.
   - `Pages/Auth/AccessDenied.cshtml` (`[AllowAnonymous]`) handles non-whitelisted Microsoft accounts (`you-shall-not-pass.jpg`) and unconfigured `MicrosoftAuth` states.
   - `Pages/OAuth/Authorize.cshtml` (`[Authorize(Policy = "OwnerPolicy")]`) renders the antiforgery-protected consent, mailbox-assignment, and tool-assignment UI (`/oauth/authorize`) with `Cache-Control: no-cache, no-store`, `X-Frame-Options: DENY`, and `Content-Security-Policy: frame-ancestors 'none'`.
   - `Pages/Audit.cshtml` (`[Authorize(Policy = "OwnerPolicy")]`) provides a read-only, filterable viewer for recorded `ToolAuditLog` and `UiAuditLog` entries (or a clear status notice when disabled).
5. **Audit Logging Layer (`src/Lod.EmailManagement.Mcp/Audit/`)**:
   - `ToolAuditLogEntry` (`[Table("ToolAuditLog")]`) and `UiAuditLogEntry` (`[Table("UiAuditLog")]`) use data annotations exclusively (no `OnModelCreating`) with UTC `DateTime` timestamps and indexes.
   - `AuditLogDbContext` + EF Core migrations under `Audit/Migrations/` manage the SQLite schema.
   - `AuditDatabaseInitializer` ensures the SQLite database parent directory exists (skipping `:memory:` connections) before opening the database and optionally running `MigrateAsync`.
   - `EfCoreAuditLogService` resolves configuration lazily via `IOptionsMonitor`/`IConfiguration`, uses `IDbContextFactory<AuditLogDbContext>`, enforces `LogToolCalls`/`LogUiAccess`, and catches DB write errors so audit failures never disrupt traffic.
   - `AuditArgumentSanitizer` redacts sensitive keys (`bodyText`, `bodyHtml`, `password`, `token`, `contentBase64`, etc.) when `IncludeToolArguments` is enabled.
   - `UiAuditLoggingMiddleware` records `GET`/`HEAD` requests to console UI routes.
6. **Email Domain & Infrastructure Layer (`src/Lod.EmailManagement.Mcp/Services/`)**:
   - `EmailMcpTools` exposes 14 explicitly named MCP tools and filters `list_mailboxes` via `IMailboxAccessPolicy`.
   - `IMailboxService` / `ImapMailboxService`, `ImapClientFactory`, and `SmtpClientFactory` manage MailKit IMAP/SMTP operations.
7. **Health Checks**: Standard ASP.NET Core health checks mapped via `app.MapHealthChecks("/health").AllowAnonymous()`.

---

## Functional Requirements

### 1. Mailbox Operations

- **List Mailboxes**:
  - MCP Tool: `list_mailboxes`
  - Returns: Array of configured mailbox profiles (`id`, `displayName`, `emailAddress`, `isActive`) filtered to the calling client's `AllowedMailboxes`.

### 2. Folder Operations

- **List Mailbox Folders**:
  - MCP Tool: `list_folders(mailboxId)`
  - Returns: Folder tree hierarchy with metadata (`id`, `name`, `fullPath`, `specialRole`, `unreadCount`, `totalCount`).
- **Create Folder / Directory**:
  - MCP Tool: `create_folder(mailboxId, folderName, parentFolderId?)`
  - Behavior: Creates a new folder under the designated parent folder, or at the root personal namespace level if omitted.
  - Returns: `OperationResult`.

### 3. Folder Item Operations

- **List Folder Items**:
  - MCP Tool: `list_folder_items(mailboxId, folderId, limit, offset, unreadOnly)`
  - Returns: Paginated list of `EmailSummary` items.
- **Get Item (Full Message)**:
  - MCP Tool: `get_item(mailboxId, folderId, itemId, includeBodyHtml)`
  - Returns: `EmailDetail` with headers, text/HTML body, flags, and attachment metadata.
- **Download Attachment**:
  - MCP Tool: `download_attachment(mailboxId, folderId, itemId, attachmentId)`
  - Behavior: Resolves the attachment by zero-based index, `ContentId`, or file name and returns `EmailAttachmentContent` with base64-encoded payload.

### 4. Item Mutations

- **Move Item**: `move_item(mailboxId, sourceFolderId, targetFolderId, itemId)`
- **Trash Item**: `trash_item(mailboxId, folderId, itemId)` — moves the message to the mailbox's designated Trash folder (`SpecialFolder.Trash`).
- **Archive Item**: `archive_item(mailboxId, folderId, itemId)` — moves the message to the mailbox's designated Archive folder (`SpecialFolder.Archive`).
- **Mark Item Read / Unread**: `mark_item_read(mailboxId, folderId, itemId)`, `mark_item_unread(mailboxId, folderId, itemId)`
- **Mark Item Flagged / Unflagged**: `mark_item_flagged(mailboxId, folderId, itemId)`, `mark_item_unflagged(mailboxId, folderId, itemId)`

### 5. Send Operations

- **Send Email**:
  - MCP Tool: `send_email(mailboxId, to, subject, bodyText, bodyHtml?, cc?, bcc?)`
  - **Access Control**: Governed by per-client `send_email` tool permission and per-client `AllowedMailboxes` assignment (no global `EmailSending:Enabled` toggle).
  - **Validation & Delivery**: Validates non-empty recipients, valid email formats, and non-empty body (`bodyText` or `bodyHtml`), then sends via MailKit `ISmtpClient` and returns `OperationResult`.

---

## Secrets & Configuration (Azure Key Vault)

### Key Vault Organization

The application optionally resolves an Azure Key Vault URI configured via `AzureKeyVault:VaultUri` (with fallbacks `AzureKeyVault:Url`, `AzureKeyVault:Uri`, and `KeyVault:VaultUri`). When configured with a valid absolute URI, secrets are loaded into application configuration using `DefaultAzureCredential`. In local development without a vault, leaving this setting empty falls back to User Secrets or `appsettings.json`.

Sensitive settings stored in Key Vault:

| Secret Name Pattern | Purpose |
|---------------------|---------|
| `Passwords--{id}` | Dedicated email password mapped to the mailbox `Id` |
| `MicrosoftAuth--ClientId` | Microsoft App Registration client ID |
| `MicrosoftAuth--ClientSecret` | Microsoft App Registration client secret |
| `MicrosoftAuth--AllowedUsers--{index}` | Whitelisted Microsoft account email/username permitted to access the console and approve clients |
| `Mailboxes--{index}--ImapHost` | Optional IMAP server hostname override |
| `Mailboxes--{index}--SmtpHost` | Optional SMTP server hostname override |

In local development and non-vault environments, passwords can be declared in `"Passwords"` mapped by mailbox ID via User Secrets or `appsettings.Development.json`.

---

## Data Models (C# Records)

In compliance with Lod Softworks standards, models are declared as `record class`:

- Email & Mailbox Models (`src/Lod.EmailManagement.Mcp/Models/`): `MailboxSummary`, `MailboxFolder`, `EmailSummary`, `EmailDetail`, `EmailAddress`, `EmailAttachmentMetadata`, `EmailAttachmentContent`, `OperationResult`, `SendEmailRequest`.
- OAuth & MCP Models (`OAuth/OAuthModels.cs`, `Mcp/McpToolDescriptor.cs`): `OAuthAuthorizationServerMetadata`, `RegisteredOAuthClient` (with `AllowedTools` and `AllowedMailboxes`), `PendingOAuthClient`, `ClientRegistrationRequest`, `ClientRegistrationResponse`, `AuthorizationCodeRecord`, `RefreshTokenRecord`, `RefreshTokenRotationResult`, `OAuthTokenResponse`, `OAuthErrorResponse`, `McpToolDescriptor`.

---

## Non-Functional Requirements

- **Reliability & Connection Management**: IMAP connections are stateful and managed cleanly via `IImapClientFactory` / `ISmtpClientFactory`.
- **Security**:
  - Zero secret values, raw passwords, OAuth client secrets, or raw tokens appear in logs or UI responses.
  - Microsoft OAuth uses identity-only flow (`SaveTokens = false`), `SameSite=Lax` correlation cookies, and `AllowedUsers` whitelisting.
  - Antiforgery-protected Razor Pages emit `Cache-Control: no-cache, no-store` and `Pragma: no-cache`; `/oauth/authorize` additionally emits `X-Frame-Options: DENY` and `Content-Security-Policy: frame-ancestors 'none'`.
- **Performance**:
  - Paginated fetching (`limit`, `offset`) to prevent memory exhaustion on large folders.
  - Envelope/header metadata only on `list_folder_items`; full bodies fetched on demand via `get_item`.
- **Testing**:
  - Unit tests covering IMAP/SMTP services, Data Protection extensions/stores, OAuth client validation, PKCE, Microsoft Auth options & multi-user whitelist, per-client tool & mailbox policies, and client icon resolution.
  - End-to-end `WebApplicationFactory<Program>` integration tests covering RFC 9728/8414 discovery, DCR, multi-user Microsoft consent, PKCE token exchange, refresh token rotation + grace window + persistence across restarts, rate limiting, per-client tool & mailbox enforcement over MCP, and the Razor Pages console.

---

## Agent Guidance & Conventions

- Solution file lives at repository root (`Lod.EmailManagement.slnx`); project source directories live under `src/` and test directories live under `test/` (`src/Lod.EmailManagement.Mcp/Lod.EmailManagement.Mcp.csproj` and `test/Lod.EmailManagement.Mcp.Tests/Lod.EmailManagement.Mcp.Tests.csproj`).
- Project namespace: `Lod.EmailManagement.Mcp`.
- Latest LTS .NET (`.NET 10`) with `<LangVersion>latest</LangVersion>`.
- Methods are named without the `Async` suffix (e.g., `GetItem(...)`, not `GetItemAsync(...)`).
- Use explicit types, primary constructors, `record class` models, and `new()`.
