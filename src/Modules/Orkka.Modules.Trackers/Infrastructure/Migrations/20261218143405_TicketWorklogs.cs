using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Orkka.Modules.Trackers.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class TicketWorklogs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "DailyLimitMinutes",
                table: "project_configs",
                type: "INTEGER",
                nullable: false,
                defaultValue: 480);

            migrationBuilder.AddColumn<int>(
                name: "SuggestedMinutes",
                table: "project_configs",
                type: "INTEGER",
                nullable: false,
                defaultValue: 120);

            migrationBuilder.AddColumn<bool>(
                name: "TimeLoggingEnabled",
                table: "project_configs",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "ticket_worklogs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    TaskId = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<string>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    SiteUrl = table.Column<string>(type: "TEXT", nullable: false),
                    TicketId = table.Column<string>(type: "TEXT", nullable: false),
                    TicketKey = table.Column<string>(type: "TEXT", nullable: false),
                    WorkDate = table.Column<string>(type: "TEXT", nullable: false),
                    StartTime = table.Column<string>(type: "TEXT", nullable: false),
                    Minutes = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    RemoteId = table.Column<string>(type: "TEXT", nullable: true),
                    Error = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    OrgId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ticket_worklogs", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ticket_worklogs_OrgId_UserId_Kind_SiteUrl_TicketId",
                table: "ticket_worklogs",
                columns: new[] { "OrgId", "UserId", "Kind", "SiteUrl", "TicketId" },
                unique: true,
                filter: "\"Status\" <> 'failed'");

            migrationBuilder.CreateIndex(
                name: "IX_ticket_worklogs_OrgId_UserId_WorkDate",
                table: "ticket_worklogs",
                columns: new[] { "OrgId", "UserId", "WorkDate" });

            migrationBuilder.CreateIndex(
                name: "IX_ticket_worklogs_TaskId",
                table: "ticket_worklogs",
                column: "TaskId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ticket_worklogs");

            migrationBuilder.DropColumn(
                name: "DailyLimitMinutes",
                table: "project_configs");

            migrationBuilder.DropColumn(
                name: "SuggestedMinutes",
                table: "project_configs");

            migrationBuilder.DropColumn(
                name: "TimeLoggingEnabled",
                table: "project_configs");
        }
    }
}
