using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NuRavenCorpLLM.Neurocentric.Migrations
{
    /// <inheritdoc />
    public partial class TenancyAndFeedback : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "UserId",
                table: "nc_knowledge_bases",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "UserId",
                table: "nc_conversations",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateTable(
                name: "nc_routing_feedback",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    QueryText = table.Column<string>(type: "text", nullable: false),
                    ChosenTarget = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Accepted = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_nc_routing_feedback", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_nc_knowledge_bases_UserId",
                table: "nc_knowledge_bases",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_nc_conversations_UserId",
                table: "nc_conversations",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_nc_routing_feedback_ChosenTarget_Accepted",
                table: "nc_routing_feedback",
                columns: new[] { "ChosenTarget", "Accepted" });

            migrationBuilder.CreateIndex(
                name: "IX_nc_routing_feedback_CreatedUtc",
                table: "nc_routing_feedback",
                column: "CreatedUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "nc_routing_feedback");

            migrationBuilder.DropIndex(
                name: "IX_nc_knowledge_bases_UserId",
                table: "nc_knowledge_bases");

            migrationBuilder.DropIndex(
                name: "IX_nc_conversations_UserId",
                table: "nc_conversations");

            migrationBuilder.DropColumn(
                name: "UserId",
                table: "nc_knowledge_bases");

            migrationBuilder.DropColumn(
                name: "UserId",
                table: "nc_conversations");
        }
    }
}
