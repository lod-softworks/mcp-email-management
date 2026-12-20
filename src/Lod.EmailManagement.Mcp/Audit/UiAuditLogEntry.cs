using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Lod.EmailManagement.Mcp.Audit;

/// <summary>
/// Audit record capturing console UI page views and operator authentication or client-management actions.
/// </summary>
[Table("UiAuditLog")]
[Index(nameof(TimestampUtc))]
[Index(nameof(UserEmail))]
[Index(nameof(Action))]
public sealed record class UiAuditLogEntry
{
    public const int MaxUserEmailLength = 256;
    public const int MaxActionLength = 64;
    public const int MaxPathLength = 256;
    public const int MaxHttpMethodLength = 16;
    public const int MaxOutcomeLength = 32;
    public const int MaxTargetClientIdLength = 128;
    public const int MaxDetailLength = 512;
    public const int MaxRemoteIpLength = 64;

    [Key]
    public long Id { get; init; }

    public DateTime TimestampUtc { get; init; }

    [MaxLength(MaxUserEmailLength)]
    public string? UserEmail { get; init; }

    [MaxLength(MaxActionLength)]
    public required string Action { get; init; }

    [MaxLength(MaxPathLength)]
    public required string Path { get; init; }

    [MaxLength(MaxHttpMethodLength)]
    public required string HttpMethod { get; init; }

    public int StatusCode { get; init; }

    [MaxLength(MaxOutcomeLength)]
    public required string Outcome { get; init; }

    [MaxLength(MaxTargetClientIdLength)]
    public string? TargetClientId { get; init; }

    [MaxLength(MaxDetailLength)]
    public string? Detail { get; init; }

    [MaxLength(MaxRemoteIpLength)]
    public string? RemoteIp { get; init; }
}
