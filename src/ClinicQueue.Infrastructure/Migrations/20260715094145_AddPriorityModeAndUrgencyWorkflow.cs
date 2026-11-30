using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ClinicQueue.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPriorityModeAndUrgencyWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PriorityMode",
                table: "clinics",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<DateTime>(
                name: "UrgencyDecidedAt",
                table: "appointments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "UrgencyDecidedBy",
                table: "appointments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UrgencyRejectReason",
                table: "appointments",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "UrgencyRequested",
                table: "appointments",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "UrgencyStatus",
                table: "appointments",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_appointments_QueueSessionId_UrgencyStatus",
                table: "appointments",
                columns: new[] { "QueueSessionId", "UrgencyStatus" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_appointments_QueueSessionId_UrgencyStatus",
                table: "appointments");

            migrationBuilder.DropColumn(
                name: "PriorityMode",
                table: "clinics");

            migrationBuilder.DropColumn(
                name: "UrgencyDecidedAt",
                table: "appointments");

            migrationBuilder.DropColumn(
                name: "UrgencyDecidedBy",
                table: "appointments");

            migrationBuilder.DropColumn(
                name: "UrgencyRejectReason",
                table: "appointments");

            migrationBuilder.DropColumn(
                name: "UrgencyRequested",
                table: "appointments");

            migrationBuilder.DropColumn(
                name: "UrgencyStatus",
                table: "appointments");
        }
    }
}
