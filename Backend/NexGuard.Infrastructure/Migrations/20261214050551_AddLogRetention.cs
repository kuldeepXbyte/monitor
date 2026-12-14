using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NexGuard.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddLogRetention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "LogRetentionDays",
                table: "organizations",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LogRetentionDays",
                table: "organizations");
        }
    }
}
