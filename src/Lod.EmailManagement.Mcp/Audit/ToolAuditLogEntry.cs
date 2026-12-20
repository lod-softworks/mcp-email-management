using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Lod.EmailManagement.Mcp.Audit;

/// <summary>
/// Audit record capturing an MCP tool invocation or authorization denial.
/// </summary>
[Table("ToolAuditLog")]
[Index(nameof(TimestampUtc))]
[Index(nameof(ClientId))]
[Index(nameof(ToolName))]
public sealed record class ToolAuditLogEntry
{
    public const int MaxClientIdLength = 128;
    public const int MaxClientNameLength = 128;
    public const int MaxToolNameLength = 128;
    public const int MaxMailboxIdLength = 128;
    public const int MaxOutcomeLength = 32;
    public const int MaxRemoteIpLength = 64;
    public const int MaxArgumentsJsonLength = 4000;
    public const int MaxErrorMessageLength = 512;

    [Key]
    public long Id { get; init; }

    public DateTime TimestampUtc { get; init; }

    [MaxLength(MaxClientIdLength)]
    public string? ClientId { get; init; }

    [MaxLength(MaxClientNameLength)]
    public string? ClientName { get; init; }

    [MaxLength(MaxToolNameLength)]
    public required string ToolName { get; init; }

    [MaxLength(MaxMailboxIdLength)]
    public string? MailboxId { get; init; }

    [MaxLength(MaxOutcomeLength)]
    public required string Outcome { get; init; }

    public long DurationMs { get; init; }

    [MaxLength(MaxRemoteIpLength)]
    public string? RemoteIp { get; init; }

    [MaxLength(MaxArgumentsJsonLength)]
    public string? ArgumentsJson { get; init; }

    [MaxLength(MaxErrorMessageLength)]
    public string? ErrorMessage { get; init; }
}
