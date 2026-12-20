using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Lod.EmailManagement.Mcp.Audit.Migrations;

/// <inheritdoc />
public partial class InitialAuditLog : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ToolAuditLog",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                TimestampUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                ClientId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                ClientName = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                ToolName = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                MailboxId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                Outcome = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                DurationMs = table.Column<long>(type: "INTEGER", nullable: false),
                RemoteIp = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                ArgumentsJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                ErrorMessage = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ToolAuditLog", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "UiAuditLog",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                TimestampUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                UserEmail = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                Action = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                Path = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                HttpMethod = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                StatusCode = table.Column<int>(type: "INTEGER", nullable: false),
                Outcome = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                TargetClientId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                Detail = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                RemoteIp = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UiAuditLog", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ToolAuditLog_ClientId",
            table: "ToolAuditLog",
            column: "ClientId");

        migrationBuilder.CreateIndex(
            name: "IX_ToolAuditLog_TimestampUtc",
            table: "ToolAuditLog",
            column: "TimestampUtc");

        migrationBuilder.CreateIndex(
            name: "IX_ToolAuditLog_ToolName",
            table: "ToolAuditLog",
            column: "ToolName");

        migrationBuilder.CreateIndex(
            name: "IX_UiAuditLog_Action",
            table: "UiAuditLog",
            column: "Action");

        migrationBuilder.CreateIndex(
            name: "IX_UiAuditLog_TimestampUtc",
            table: "UiAuditLog",
            column: "TimestampUtc");

        migrationBuilder.CreateIndex(
            name: "IX_UiAuditLog_UserEmail",
            table: "UiAuditLog",
            column: "UserEmail");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ToolAuditLog");

        migrationBuilder.DropTable(
            name: "UiAuditLog");
    }
}
