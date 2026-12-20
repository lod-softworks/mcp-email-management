using Microsoft.EntityFrameworkCore;

namespace Lod.EmailManagement.Mcp.Audit;

/// <summary>
/// Entity Framework Core database context for SQLite audit logging.
/// Uses data annotations exclusively on entity record classes.
/// </summary>
public sealed class AuditLogDbContext(DbContextOptions<AuditLogDbContext> options) : DbContext(options)
{
    public DbSet<ToolAuditLogEntry> ToolAuditLogs => Set<ToolAuditLogEntry>();

    public DbSet<UiAuditLogEntry> UiAuditLogs => Set<UiAuditLogEntry>();
}
