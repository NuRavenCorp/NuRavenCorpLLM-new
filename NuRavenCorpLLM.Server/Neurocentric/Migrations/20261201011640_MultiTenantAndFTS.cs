using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Pgvector;

#nullable disable

namespace NuRavenCorpLLM.Neurocentric.Migrations
{
    /// <inheritdoc />
    public partial class MultiTenantAndFTS : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:vector", ",,");

            migrationBuilder.CreateTable(
                name: "nc_chunks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                    KnowledgeBaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    Text = table.Column<string>(type: "text", nullable: false),
                    Embedding = table.Column<Vector>(type: "vector(768)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_nc_chunks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "nc_conversations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    KnowledgeBaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_nc_conversations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "nc_documents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    KnowledgeBaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    FileName = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: false),
                    ContentType = table.Column<string>(type: "text", nullable: true),
                    StoragePath = table.Column<string>(type: "character varying(1200)", maxLength: 1200, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Error = table.Column<string>(type: "text", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_nc_documents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "nc_knowledge_bases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_nc_knowledge_bases", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "nc_messages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Text = table.Column<string>(type: "text", nullable: false),
                    CitationsJson = table.Column<string>(type: "text", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_nc_messages", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_nc_chunks_DocumentId",
                table: "nc_chunks",
                column: "DocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_nc_chunks_KnowledgeBaseId",
                table: "nc_chunks",
                column: "KnowledgeBaseId");

            migrationBuilder.CreateIndex(
                name: "IX_nc_conversations_KnowledgeBaseId",
                table: "nc_conversations",
                column: "KnowledgeBaseId");

            migrationBuilder.CreateIndex(
                name: "IX_nc_documents_KnowledgeBaseId",
                table: "nc_documents",
                column: "KnowledgeBaseId");

            migrationBuilder.CreateIndex(
                name: "IX_nc_messages_ConversationId_CreatedUtc",
                table: "nc_messages",
                columns: new[] { "ConversationId", "CreatedUtc" });

            migrationBuilder.Sql(
                """
                ALTER TABLE "nc_chunks"
                ADD COLUMN "SearchVector" tsvector
                GENERATED ALWAYS AS (to_tsvector('english', coalesce("Text", ''))) STORED;
                """);
            migrationBuilder.Sql("""CREATE INDEX "ix_chunks_search" ON "nc_chunks" USING GIN ("SearchVector");""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "nc_chunks");

            migrationBuilder.DropTable(
                name: "nc_conversations");

            migrationBuilder.DropTable(
                name: "nc_documents");

            migrationBuilder.DropTable(
                name: "nc_knowledge_bases");

            migrationBuilder.DropTable(
                name: "nc_messages");

            migrationBuilder.Sql("""DROP INDEX IF EXISTS "ix_chunks_search";""");
        }
    }
}
