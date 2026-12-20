using System.Diagnostics;
using System.Text.Json;
using Lod.EmailManagement.Mcp.Audit;
using Lod.EmailManagement.Mcp.Configuration;
using Lod.EmailManagement.Mcp.OAuth;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Lod.EmailManagement.Mcp.Mcp;

/// <summary>
/// Request filters that enforce per-client tool and mailbox permissions and record audit logs across <c>tools/list</c> and <c>tools/call</c>.
/// </summary>
public sealed class ToolAuthorizationFilter(
    IToolAccessPolicy toolAccessPolicy,
    IMailboxAccessPolicy mailboxAccessPolicy,
    IOAuthClientStore clientStore,
    IAuditLogService auditLogService,
    IOptionsMonitor<AuditLoggingOptions> auditOptions,
    IHttpContextAccessor httpContextAccessor,
    TimeProvider timeProvider,
    ILogger<ToolAuthorizationFilter> logger)
{
    private const string ListMailboxesToolName = "list_mailboxes";
    private const string MailboxIdArgumentName = "mailboxId";

    public async ValueTask<ListToolsResult> FilterListTools(
        RequestContext<ListToolsRequestParams> context,
        McpRequestHandler<ListToolsRequestParams, ListToolsResult> next,
        CancellationToken cancellationToken)
    {
        ListToolsResult result = await next(context, cancellationToken);
        string? clientId = ResolveClientId(context);

        List<Tool> permittedTools = [];
        foreach (Tool tool in result.Tools)
        {
            if (toolAccessPolicy.CanInvokeTool(clientId, tool.Name))
            {
                permittedTools.Add(tool);
            }
        }

        result.Tools = permittedTools;
        logger.LogDebug(
            "Listed {ToolCount} permitted MCP tool(s) for client '{ClientId}'.",
            permittedTools.Count,
            clientId ?? "<unauthenticated>");
        return result;
    }

    public async ValueTask<CallToolResult> Execute(
        RequestContext<CallToolRequestParams> context,
        McpRequestHandler<CallToolRequestParams, CallToolResult> next,
        CancellationToken cancellationToken)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        DateTime timestampUtc = timeProvider.GetUtcNow().UtcDateTime;
        string? clientId = ResolveClientId(context);
        string? clientName = ResolveClientName(clientId);
        string toolName = context.Params?.Name ?? "<unknown>";
        string? mailboxId = ExtractMailboxId(context.Params?.Arguments);
        string? remoteIp = httpContextAccessor.HttpContext?.Connection.RemoteIpAddress?.ToString();
        string? argumentsJson = auditOptions.CurrentValue.IncludeToolArguments
            ? AuditArgumentSanitizer.Sanitize(context.Params?.Arguments)
            : null;

        if (!toolAccessPolicy.CanInvokeTool(clientId, context.Params?.Name))
        {
            stopwatch.Stop();
            logger.LogWarning(
                "Denied tool call '{ToolName}' for client '{ClientId}' (MailboxId={MailboxId}).",
                toolName,
                clientId ?? "<unauthenticated>",
                mailboxId ?? "<none>");

            await auditLogService.RecordToolCall(
                new ToolAuditLogEntry
                {
                    TimestampUtc = timestampUtc,
                    ClientId = clientId,
                    ClientName = clientName,
                    ToolName = toolName,
                    MailboxId = mailboxId,
                    Outcome = AuditConstants.Outcomes.DeniedTool,
                    DurationMs = stopwatch.ElapsedMilliseconds,
                    RemoteIp = remoteIp,
                    ArgumentsJson = argumentsJson,
                    ErrorMessage = "Client is not authorized to invoke this tool."
                },
                cancellationToken);

            throw new McpProtocolException(
                $"Client '{clientId ?? "unknown"}' is not authorized to invoke tool '{context.Params?.Name ?? "unknown"}'.",
                McpErrorCode.InvalidRequest);
        }

        if (!string.Equals(context.Params?.Name, ListMailboxesToolName, StringComparison.OrdinalIgnoreCase)
            && !mailboxAccessPolicy.CanAccessMailbox(clientId, mailboxId))
        {
            stopwatch.Stop();
            logger.LogWarning(
                "Denied tool call '{ToolName}' for client '{ClientId}' targeting unauthorized mailbox '{MailboxId}'.",
                toolName,
                clientId ?? "<unauthenticated>",
                mailboxId ?? "<missing>");

            await auditLogService.RecordToolCall(
                new ToolAuditLogEntry
                {
                    TimestampUtc = timestampUtc,
                    ClientId = clientId,
                    ClientName = clientName,
                    ToolName = toolName,
                    MailboxId = mailboxId,
                    Outcome = AuditConstants.Outcomes.DeniedMailbox,
                    DurationMs = stopwatch.ElapsedMilliseconds,
                    RemoteIp = remoteIp,
                    ArgumentsJson = argumentsJson,
                    ErrorMessage = "Client is not authorized to access this mailbox."
                },
                cancellationToken);

            throw new McpProtocolException(
                $"Client '{clientId ?? "unknown"}' is not authorized to access mailbox '{mailboxId ?? "unknown"}'.",
                McpErrorCode.InvalidRequest);
        }

        try
        {
            CallToolResult result = await next(context, cancellationToken);
            stopwatch.Stop();
            bool isError = result.IsError == true;

            logger.LogInformation(
                "Executed MCP tool '{ToolName}' for client '{ClientId}' (MailboxId={MailboxId}, DurationMs={DurationMs}, IsError={IsError}).",
                toolName,
                clientId ?? "<unauthenticated>",
                mailboxId ?? "<none>",
                stopwatch.ElapsedMilliseconds,
                isError);

            await auditLogService.RecordToolCall(
                new ToolAuditLogEntry
                {
                    TimestampUtc = timestampUtc,
                    ClientId = clientId,
                    ClientName = clientName,
                    ToolName = toolName,
                    MailboxId = mailboxId,
                    Outcome = isError ? AuditConstants.Outcomes.Error : AuditConstants.Outcomes.Allowed,
                    DurationMs = stopwatch.ElapsedMilliseconds,
                    RemoteIp = remoteIp,
                    ArgumentsJson = argumentsJson,
                    ErrorMessage = isError ? "Tool returned an error result." : null
                },
                cancellationToken);

            return result;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            logger.LogError(
                ex,
                "MCP tool '{ToolName}' failed for client '{ClientId}' (MailboxId={MailboxId}, DurationMs={DurationMs}).",
                toolName,
                clientId ?? "<unauthenticated>",
                mailboxId ?? "<none>",
                stopwatch.ElapsedMilliseconds);

            await auditLogService.RecordToolCall(
                new ToolAuditLogEntry
                {
                    TimestampUtc = timestampUtc,
                    ClientId = clientId,
                    ClientName = clientName,
                    ToolName = toolName,
                    MailboxId = mailboxId,
                    Outcome = AuditConstants.Outcomes.Error,
                    DurationMs = stopwatch.ElapsedMilliseconds,
                    RemoteIp = remoteIp,
                    ArgumentsJson = argumentsJson,
                    ErrorMessage = ex.Message
                },
                cancellationToken);

            throw;
        }
    }

    private string? ResolveClientId(MessageContext context)
    {
        ClaimsPrincipal? user = context.User ?? httpContextAccessor.HttpContext?.User;
        return user?.FindFirst(OAuthConstants.Claims.ClientId)?.Value;
    }

    private string? ResolveClientName(string? clientId) =>
        !string.IsNullOrWhiteSpace(clientId)
        && clientStore.TryGetApprovedClient(clientId, out RegisteredOAuthClient? client)
        && client is not null
            ? client.ClientName
            : null;

    private static string? ExtractMailboxId(IEnumerable<KeyValuePair<string, JsonElement>>? arguments)
    {
        if (arguments is null)
        {
            return null;
        }

        foreach (KeyValuePair<string, JsonElement> entry in arguments)
        {
            if (string.Equals(entry.Key, MailboxIdArgumentName, StringComparison.OrdinalIgnoreCase)
                && entry.Value.ValueKind == JsonValueKind.String)
            {
                return entry.Value.GetString();
            }
        }

        return null;
    }
}
