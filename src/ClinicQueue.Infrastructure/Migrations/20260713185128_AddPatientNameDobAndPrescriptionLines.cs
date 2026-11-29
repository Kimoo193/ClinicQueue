using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ClinicQueue.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPatientNameDobAndPrescriptionLines : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_prescriptions_visits_VisitId",
                table: "prescriptions");

            migrationBuilder.DropIndex(
                name: "IX_prescriptions_VisitId",
                table: "prescriptions");

            migrationBuilder.AddColumn<DateOnly>(
                name: "DateOfBirth",
                table: "patient_profiles",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FullName",
                table: "patient_profiles",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_prescriptions_VisitId",
                table: "prescriptions",
                column: "VisitId");

            migrationBuilder.AddForeignKey(
                name: "FK_prescriptions_visits_VisitId",
                table: "prescriptions",
                column: "VisitId",
                principalTable: "visits",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_prescriptions_visits_VisitId",
                table: "prescriptions");

            migrationBuilder.DropIndex(
                name: "IX_prescriptions_VisitId",
                table: "prescriptions");

            migrationBuilder.DropColumn(
                name: "DateOfBirth",
                table: "patient_profiles");

            migrationBuilder.DropColumn(
                name: "FullName",
                table: "patient_profiles");

            migrationBuilder.CreateIndex(
                name: "IX_prescriptions_VisitId",
                table: "prescriptions",
                column: "VisitId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_prescriptions_visits_VisitId",
                table: "prescriptions",
                column: "VisitId",
                principalTable: "visits",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
