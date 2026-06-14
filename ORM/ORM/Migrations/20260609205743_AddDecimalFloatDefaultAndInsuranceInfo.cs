using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Apolon.Migrations
{
    /// <inheritdoc />
    public partial class AddDecimalFloatDefaultAndInsuranceInfo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<DateTime>(
                name: "StartDate",
                table: "Prescriptions",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "NOW()",
                oldClrType: typeof(DateTime),
                oldType: "timestamp with time zone");

            migrationBuilder.AddColumn<decimal>(
                name: "Price",
                table: "Medications",
                type: "numeric(10,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AlterColumn<DateTime>(
                name: "CheckupDate",
                table: "Checkups",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "NOW()",
                oldClrType: typeof(DateTime),
                oldType: "timestamp with time zone");

            migrationBuilder.AddColumn<float>(
                name: "BodyTemperature",
                table: "Checkups",
                type: "real",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "InsuranceInfos",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Provider = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    PolicyNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    PatientId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InsuranceInfos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InsuranceInfos_Patients_PatientId",
                        column: x => x.PatientId,
                        principalTable: "Patients",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "Checkups",
                columns: new[] { "Id", "BodyTemperature", "CheckupDate", "CheckupType", "Notes", "PatientId" },
                values: new object[,]
                {
                    { 1, null, new DateTime(2025, 1, 15, 0, 0, 0, 0, DateTimeKind.Utc), "MRI", "Routine MRI scan", 1 },
                    { 2, null, new DateTime(2025, 6, 1, 0, 0, 0, 0, DateTimeKind.Utc), "XRAY", null, 1 },
                    { 3, null, new DateTime(2025, 6, 15, 0, 0, 0, 0, DateTimeKind.Utc), "CT", null, 1 },
                    { 4, null, new DateTime(2025, 5, 20, 0, 0, 0, 0, DateTimeKind.Utc), "EKG", null, 3 }
                });

            migrationBuilder.UpdateData(
                table: "Medications",
                keyColumn: "Id",
                keyValue: 1,
                column: "Price",
                value: 5.99m);

            migrationBuilder.UpdateData(
                table: "Medications",
                keyColumn: "Id",
                keyValue: 2,
                column: "Price",
                value: 7.49m);

            migrationBuilder.UpdateData(
                table: "Medications",
                keyColumn: "Id",
                keyValue: 3,
                column: "Price",
                value: 3.99m);

            migrationBuilder.UpdateData(
                table: "Medications",
                keyColumn: "Id",
                keyValue: 4,
                column: "Price",
                value: 12.99m);

            migrationBuilder.UpdateData(
                table: "Medications",
                keyColumn: "Id",
                keyValue: 5,
                column: "Price",
                value: 15.49m);

            migrationBuilder.UpdateData(
                table: "Patients",
                keyColumn: "Id",
                keyValue: 1,
                column: "FirstName",
                value: "Jonathan");

            migrationBuilder.InsertData(
                table: "Prescriptions",
                columns: new[] { "Id", "Dosage", "EndDate", "MedicationId", "PatientId", "StartDate" },
                values: new object[,]
                {
                    { 1, "100mg daily", null, 1, 1, new DateTime(2025, 2, 1, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { 2, "500mg as needed", null, 3, 3, new DateTime(2025, 4, 10, 0, 0, 0, 0, DateTimeKind.Utc) }
                });

            migrationBuilder.CreateIndex(
                name: "IX_InsuranceInfos_PatientId",
                table: "InsuranceInfos",
                column: "PatientId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InsuranceInfos_PolicyNumber",
                table: "InsuranceInfos",
                column: "PolicyNumber",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "InsuranceInfos");

            migrationBuilder.DeleteData(
                table: "Checkups",
                keyColumn: "Id",
                keyValue: 1);

            migrationBuilder.DeleteData(
                table: "Checkups",
                keyColumn: "Id",
                keyValue: 2);

            migrationBuilder.DeleteData(
                table: "Checkups",
                keyColumn: "Id",
                keyValue: 3);

            migrationBuilder.DeleteData(
                table: "Checkups",
                keyColumn: "Id",
                keyValue: 4);

            migrationBuilder.DeleteData(
                table: "Prescriptions",
                keyColumn: "Id",
                keyValue: 1);

            migrationBuilder.DeleteData(
                table: "Prescriptions",
                keyColumn: "Id",
                keyValue: 2);

            migrationBuilder.DropColumn(
                name: "Price",
                table: "Medications");

            migrationBuilder.DropColumn(
                name: "BodyTemperature",
                table: "Checkups");

            migrationBuilder.AlterColumn<DateTime>(
                name: "StartDate",
                table: "Prescriptions",
                type: "timestamp with time zone",
                nullable: false,
                oldClrType: typeof(DateTime),
                oldType: "timestamp with time zone",
                oldDefaultValueSql: "NOW()");

            migrationBuilder.AlterColumn<DateTime>(
                name: "CheckupDate",
                table: "Checkups",
                type: "timestamp with time zone",
                nullable: false,
                oldClrType: typeof(DateTime),
                oldType: "timestamp with time zone",
                oldDefaultValueSql: "NOW()");

            migrationBuilder.UpdateData(
                table: "Patients",
                keyColumn: "Id",
                keyValue: 1,
                column: "FirstName",
                value: "John");
        }
    }
}
