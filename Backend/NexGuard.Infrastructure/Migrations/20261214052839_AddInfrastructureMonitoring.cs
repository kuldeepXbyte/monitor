using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace NexGuard.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddInfrastructureMonitoring : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "infra_hosts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Platform = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OsDescription = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Architecture = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    CpuCores = table.Column<int>(type: "integer", nullable: false),
                    MemoryTotalBytes = table.Column<long>(type: "bigint", nullable: false),
                    IpAddress = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    AgentVersion = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    IntervalSeconds = table.Column<int>(type: "integer", nullable: false),
                    FirstSeenAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastSeenAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CpuPercent = table.Column<double>(type: "double precision", nullable: false),
                    MemoryPercent = table.Column<double>(type: "double precision", nullable: false),
                    SwapPercent = table.Column<double>(type: "double precision", nullable: false),
                    DiskMaxPercent = table.Column<double>(type: "double precision", nullable: false),
                    NetRxBytesPerSec = table.Column<double>(type: "double precision", nullable: false),
                    NetTxBytesPerSec = table.Column<double>(type: "double precision", nullable: false),
                    Load1 = table.Column<double>(type: "double precision", nullable: true),
                    UptimeSeconds = table.Column<long>(type: "bigint", nullable: false),
                    ProcessCount = table.Column<int>(type: "integer", nullable: false),
                    SnapshotJson = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_infra_hosts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "infra_samples",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    HostId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Timestamp = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CpuPercent = table.Column<double>(type: "double precision", nullable: false),
                    MemoryPercent = table.Column<double>(type: "double precision", nullable: false),
                    SwapPercent = table.Column<double>(type: "double precision", nullable: false),
                    DiskMaxPercent = table.Column<double>(type: "double precision", nullable: false),
                    NetRxBytesPerSec = table.Column<double>(type: "double precision", nullable: false),
                    NetTxBytesPerSec = table.Column<double>(type: "double precision", nullable: false),
                    Load1 = table.Column<double>(type: "double precision", nullable: true),
                    ProcessCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_infra_samples", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "kubernetes_clusters",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Version = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    IntervalSeconds = table.Column<int>(type: "integer", nullable: false),
                    FirstSeenAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastSeenAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    NodeCount = table.Column<int>(type: "integer", nullable: false),
                    NodesReady = table.Column<int>(type: "integer", nullable: false),
                    PodCount = table.Column<int>(type: "integer", nullable: false),
                    PodsUnhealthy = table.Column<int>(type: "integer", nullable: false),
                    SnapshotJson = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_kubernetes_clusters", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_infra_hosts_OrganizationId_ApplicationId_Name",
                table: "infra_hosts",
                columns: new[] { "OrganizationId", "ApplicationId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_infra_hosts_OrganizationId_LastSeenAt",
                table: "infra_hosts",
                columns: new[] { "OrganizationId", "LastSeenAt" });

            migrationBuilder.CreateIndex(
                name: "IX_infra_samples_HostId_Timestamp",
                table: "infra_samples",
                columns: new[] { "HostId", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_infra_samples_OrganizationId_Timestamp",
                table: "infra_samples",
                columns: new[] { "OrganizationId", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_infra_samples_Timestamp",
                table: "infra_samples",
                column: "Timestamp");

            migrationBuilder.CreateIndex(
                name: "IX_kubernetes_clusters_OrganizationId_ApplicationId_Name",
                table: "kubernetes_clusters",
                columns: new[] { "OrganizationId", "ApplicationId", "Name" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "infra_hosts");

            migrationBuilder.DropTable(
                name: "infra_samples");

            migrationBuilder.DropTable(
                name: "kubernetes_clusters");
        }
    }
}
