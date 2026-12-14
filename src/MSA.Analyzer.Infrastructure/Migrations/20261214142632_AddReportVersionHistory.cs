using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MSA.Analyzer.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddReportVersionHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FileName",
                table: "ReportRecords",
                type: "TEXT",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Format",
                table: "ReportRecords",
                type: "TEXT",
                maxLength: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GeneratedByUserId",
                table: "ReportRecords",
                type: "TEXT",
                maxLength: 450,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LayoutVersion",
                table: "ReportRecords",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReportCode",
                table: "ReportRecords",
                type: "TEXT",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RunAlgorithmVersion",
                table: "ReportRecords",
                type: "TEXT",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RunId",
                table: "ReportRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RunKind",
                table: "ReportRecords",
                type: "TEXT",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RunWasHistorical",
                table: "ReportRecords",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Sha256",
                table: "ReportRecords",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SizeBytes",
                table: "ReportRecords",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ReportRecordContents",
                columns: table => new
                {
                    ReportRecordId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Content = table.Column<byte[]>(type: "BLOB", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportRecordContents", x => x.ReportRecordId);
                    table.ForeignKey(
                        name: "FK_ReportRecordContents_ReportRecords_ReportRecordId",
                        column: x => x.ReportRecordId,
                        principalTable: "ReportRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReportRecords_GeneratedAtUtc",
                table: "ReportRecords",
                column: "GeneratedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_ReportRecords_ReportCode",
                table: "ReportRecords",
                column: "ReportCode",
                unique: true,
                filter: "\"ReportCode\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ReportRecords_RunKind_RunId",
                table: "ReportRecords",
                columns: new[] { "RunKind", "RunId" });

            // TASK-026 §8: phiên bản báo cáo chỉ thêm. Chặn UPDATE/DELETE ở mức CSDL (giống AuditEvents ở ADR-002).
            foreach (var sql in ReportVersionTriggers.Create) migrationBuilder.Sql(sql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var sql in ReportVersionTriggers.Drop) migrationBuilder.Sql(sql);

            migrationBuilder.DropTable(
                name: "ReportRecordContents");

            migrationBuilder.DropIndex(
                name: "IX_ReportRecords_GeneratedAtUtc",
                table: "ReportRecords");

            migrationBuilder.DropIndex(
                name: "IX_ReportRecords_ReportCode",
                table: "ReportRecords");

            migrationBuilder.DropIndex(
                name: "IX_ReportRecords_RunKind_RunId",
                table: "ReportRecords");

            migrationBuilder.DropColumn(
                name: "FileName",
                table: "ReportRecords");

            migrationBuilder.DropColumn(
                name: "Format",
                table: "ReportRecords");

            migrationBuilder.DropColumn(
                name: "GeneratedByUserId",
                table: "ReportRecords");

            migrationBuilder.DropColumn(
                name: "LayoutVersion",
                table: "ReportRecords");

            migrationBuilder.DropColumn(
                name: "ReportCode",
                table: "ReportRecords");

            migrationBuilder.DropColumn(
                name: "RunAlgorithmVersion",
                table: "ReportRecords");

            migrationBuilder.DropColumn(
                name: "RunId",
                table: "ReportRecords");

            migrationBuilder.DropColumn(
                name: "RunKind",
                table: "ReportRecords");

            migrationBuilder.DropColumn(
                name: "RunWasHistorical",
                table: "ReportRecords");

            migrationBuilder.DropColumn(
                name: "Sha256",
                table: "ReportRecords");

            migrationBuilder.DropColumn(
                name: "SizeBytes",
                table: "ReportRecords");
        }
    }
}
