using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Orkka.Modules.Tasks.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class TaskDelivery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AddressedFeedback",
                table: "tasks",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "FirstReviewAt",
                table: "tasks",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FollowUpBase",
                table: "tasks",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ForgeCheckFailed",
                table: "tasks",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "ForgeCheckedAt",
                table: "tasks",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ForgeFeedback",
                table: "tasks",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ForgeHead",
                table: "tasks",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "HoldExternal",
                table: "tasks",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "IntegratedAt",
                table: "tasks",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "LocalOnly",
                table: "tasks",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "OwnershipLost",
                table: "tasks",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "PendingSpec",
                table: "tasks",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "TrialPlan",
                table: "tasks",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "VerificationJson",
                table: "tasks",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WorkMode",
                table: "tasks",
                type: "TEXT",
                nullable: true);

            // Previously, publication and integration shared IsMerged. Recheck all published PRs.
            migrationBuilder.Sql("UPDATE tasks SET IsMerged = 0 WHERE PublishedPrUrl IS NOT NULL");
            migrationBuilder.Sql("UPDATE tasks SET IntegratedAt = CompletedAt WHERE IsMerged = 1");
            migrationBuilder.CreateIndex(
                name: "IX_tasks_IsMerged_ForgeCheckedAt",
                table: "tasks",
                columns: new[] { "IsMerged", "ForgeCheckedAt" },
                filter: "\"PublishedPrUrl\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_tasks_IsMerged_ForgeCheckedAt",
                table: "tasks");

            migrationBuilder.DropColumn(
                name: "AddressedFeedback",
                table: "tasks");

            migrationBuilder.DropColumn(
                name: "FirstReviewAt",
                table: "tasks");

            migrationBuilder.DropColumn(
                name: "FollowUpBase",
                table: "tasks");

            migrationBuilder.DropColumn(
                name: "ForgeCheckFailed",
                table: "tasks");

            migrationBuilder.DropColumn(
                name: "ForgeCheckedAt",
                table: "tasks");

            migrationBuilder.DropColumn(
                name: "ForgeFeedback",
                table: "tasks");

            migrationBuilder.DropColumn(
                name: "ForgeHead",
                table: "tasks");

            migrationBuilder.DropColumn(
                name: "HoldExternal",
                table: "tasks");

            migrationBuilder.DropColumn(
                name: "IntegratedAt",
                table: "tasks");

            migrationBuilder.DropColumn(
                name: "LocalOnly",
                table: "tasks");

            migrationBuilder.DropColumn(
                name: "OwnershipLost",
                table: "tasks");

            migrationBuilder.DropColumn(
                name: "PendingSpec",
                table: "tasks");

            migrationBuilder.DropColumn(
                name: "TrialPlan",
                table: "tasks");

            migrationBuilder.DropColumn(
                name: "VerificationJson",
                table: "tasks");

            migrationBuilder.DropColumn(
                name: "WorkMode",
                table: "tasks");
        }
    }
}
