using System.Text.Json;
using Lod.EmailManagement.Mcp.OAuth;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Lod.EmailManagement.Mcp.Mcp;

/// <summary>
/// Request filters that enforce per-client tool and mailbox permissions across <c>tools/list</c> and <c>tools/call</c>.
/// </summary>
public sealed class ToolAuthorizationFilter(
    IToolAccessPolicy toolAccessPolicy,
    IMailboxAccessPolicy mailboxAccessPolicy,
    IHttpContextAccessor httpContextAccessor,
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
        return result;
    }

    public async ValueTask<CallToolResult> Execute(
        RequestContext<CallToolRequestParams> context,
        McpRequestHandler<CallToolRequestParams, CallToolResult> next,
        CancellationToken cancellationToken)
    {
        string? clientId = ResolveClientId(context);
        string? toolName = context.Params?.Name;

        if (!toolAccessPolicy.CanInvokeTool(clientId, toolName))
        {
            logger.LogWarning(
                "Denied tool call '{ToolName}' for client '{ClientId}'.",
                toolName ?? "<unknown>",
                clientId ?? "<unauthenticated>");

            throw new McpProtocolException(
                $"Client '{clientId ?? "unknown"}' is not authorized to invoke tool '{toolName ?? "unknown"}'.",
                McpErrorCode.InvalidRequest);
        }

        if (!string.Equals(toolName, ListMailboxesToolName, StringComparison.OrdinalIgnoreCase))
        {
            string? mailboxId = ExtractMailboxId(context.Params?.Arguments);
            if (!mailboxAccessPolicy.CanAccessMailbox(clientId, mailboxId))
            {
                logger.LogWarning(
                    "Denied tool call '{ToolName}' for client '{ClientId}' targeting unauthorized mailbox '{MailboxId}'.",
                    toolName ?? "<unknown>",
                    clientId ?? "<unauthenticated>",
                    mailboxId ?? "<missing>");

                throw new McpProtocolException(
                    $"Client '{clientId ?? "unknown"}' is not authorized to access mailbox '{mailboxId ?? "unknown"}'.",
                    McpErrorCode.InvalidRequest);
            }
        }

        return await next(context, cancellationToken);
    }

    private string? ResolveClientId(MessageContext context)
    {
        ClaimsPrincipal? user = context.User ?? httpContextAccessor.HttpContext?.User;
        return user?.FindFirst(OAuthConstants.Claims.ClientId)?.Value;
    }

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
