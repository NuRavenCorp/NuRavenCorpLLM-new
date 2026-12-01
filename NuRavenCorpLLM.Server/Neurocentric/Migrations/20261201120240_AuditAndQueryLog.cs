using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NuRavenCorpLLM.Neurocentric.Migrations
{
    /// <inheritdoc />
    public partial class AuditAndQueryLog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "nc_audit_entries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Path = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Method = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    StatusCode = table.Column<int>(type: "integer", nullable: false),
                    Ip = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Timestamp = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_nc_audit_entries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "nc_query_logs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Query = table.Column<string>(type: "text", nullable: false),
                    KnowledgeBaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    RetrievedChunkIdsJson = table.Column<string>(type: "text", nullable: true),
                    CitedChunkIdsJson = table.Column<string>(type: "text", nullable: true),
                    ModelTarget = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UserRating = table.Column<int>(type: "integer", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_nc_query_logs", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_nc_audit_entries_Timestamp",
                table: "nc_audit_entries",
                column: "Timestamp");

            migrationBuilder.CreateIndex(
                name: "IX_nc_audit_entries_UserId",
                table: "nc_audit_entries",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_nc_query_logs_ConversationId",
                table: "nc_query_logs",
                column: "ConversationId");

            migrationBuilder.CreateIndex(
                name: "IX_nc_query_logs_UserId_CreatedUtc",
                table: "nc_query_logs",
                columns: new[] { "UserId", "CreatedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "nc_audit_entries");

            migrationBuilder.DropTable(
                name: "nc_query_logs");
        }
    }
}
