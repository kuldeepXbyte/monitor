using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NexGuard.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Plan",
                table: "organizations",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Trial");

            migrationBuilder.AddColumn<DateTime>(
                name: "PlanEndsAt",
                table: "organizations",
                type: "timestamp with time zone",
                nullable: true);

            // Existing organizations: the operator's own organization never expires; every customer organization gets a fresh trial
            // starting now (nobody is locked out by the upgrade, and nobody keeps free access forever).
            migrationBuilder.Sql("UPDATE organizations SET \"Plan\" = 'Internal', \"PlanEndsAt\" = NULL WHERE \"IsPlatform\" = TRUE;");
            migrationBuilder.Sql("UPDATE organizations SET \"Plan\" = 'Trial', \"PlanEndsAt\" = now() + interval '14 days' WHERE \"IsPlatform\" = FALSE;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Plan",
                table: "organizations");

            migrationBuilder.DropColumn(
                name: "PlanEndsAt",
                table: "organizations");
        }
    }
}
