using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.MoongladeV2.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class BlogPublishing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AuthorOverride",
                table: "MarkdownDocuments",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "CommentsDisabled",
                table: "MarkdownDocuments",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedAt",
                table: "MarkdownDocuments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ExcludeFromFeed",
                table: "MarkdownDocuments",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "OriginUrl",
                table: "MarkdownDocuments",
                type: "TEXT",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PublishedAt",
                table: "MarkdownDocuments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "Revision",
                table: "MarkdownDocuments",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<bool>(
                name: "SourceCultureManual",
                table: "MarkdownDocuments",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql("UPDATE MarkdownDocuments SET PublishedAt = CreationTime WHERE IsPublic = 1;");

            migrationBuilder.CreateTable(
                name: "BlogCategories",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BlogCategories", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PostLikes",
                columns: table => new
                {
                    DocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Reader = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PostLikes", x => new { x.DocumentId, x.Reader });
                    table.ForeignKey(
                        name: "FK_PostLikes_MarkdownDocuments_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "MarkdownDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "BlogCategoryMarkdownDocument",
                columns: table => new
                {
                    CategoriesId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PostsId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BlogCategoryMarkdownDocument", x => new { x.CategoriesId, x.PostsId });
                    table.ForeignKey(
                        name: "FK_BlogCategoryMarkdownDocument_BlogCategories_CategoriesId",
                        column: x => x.CategoriesId,
                        principalTable: "BlogCategories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_BlogCategoryMarkdownDocument_MarkdownDocuments_PostsId",
                        column: x => x.PostsId,
                        principalTable: "MarkdownDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BlogCategories_Name",
                table: "BlogCategories",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BlogCategoryMarkdownDocument_PostsId",
                table: "BlogCategoryMarkdownDocument",
                column: "PostsId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BlogCategoryMarkdownDocument");

            migrationBuilder.DropTable(
                name: "PostLikes");

            migrationBuilder.DropTable(
                name: "BlogCategories");

            migrationBuilder.DropColumn(
                name: "AuthorOverride",
                table: "MarkdownDocuments");

            migrationBuilder.DropColumn(
                name: "CommentsDisabled",
                table: "MarkdownDocuments");

            migrationBuilder.DropColumn(
                name: "DeletedAt",
                table: "MarkdownDocuments");

            migrationBuilder.DropColumn(
                name: "ExcludeFromFeed",
                table: "MarkdownDocuments");

            migrationBuilder.DropColumn(
                name: "OriginUrl",
                table: "MarkdownDocuments");

            migrationBuilder.DropColumn(
                name: "PublishedAt",
                table: "MarkdownDocuments");

            migrationBuilder.DropColumn(
                name: "Revision",
                table: "MarkdownDocuments");

            migrationBuilder.DropColumn(
                name: "SourceCultureManual",
                table: "MarkdownDocuments");
        }
    }
}
