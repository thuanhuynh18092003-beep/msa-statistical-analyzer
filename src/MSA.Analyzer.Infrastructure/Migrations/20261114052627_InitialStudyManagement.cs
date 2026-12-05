using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MSA.Analyzer.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialStudyManagement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AnalysisStudies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Code = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false, collation: "NOCASE"),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Type = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    Status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    DatasetVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    AnalysisOutdated = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsArchived = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ConcurrencyToken = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AnalysisStudies", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReportRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    StudyId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AnalysisResultVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    ReportVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    GeneratedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReportRecords_AnalysisStudies_StudyId",
                        column: x => x.StudyId,
                        principalTable: "AnalysisStudies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StudyConfigurations",
                columns: table => new
                {
                    StudyId = table.Column<Guid>(type: "TEXT", nullable: false),
                    NumberOfParts = table.Column<int>(type: "INTEGER", nullable: false),
                    NumberOfAppraisers = table.Column<int>(type: "INTEGER", nullable: false),
                    NumberOfTrials = table.Column<int>(type: "INTEGER", nullable: false),
                    MeasurementUnit = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    AnalysisMethod = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    LowerSpecificationLimit = table.Column<decimal>(type: "TEXT", nullable: true),
                    UpperSpecificationLimit = table.Column<decimal>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StudyConfigurations", x => x.StudyId);
                    table.ForeignKey(
                        name: "FK_StudyConfigurations_AnalysisStudies_StudyId",
                        column: x => x.StudyId,
                        principalTable: "AnalysisStudies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AnalysisStudies_Code",
                table: "AnalysisStudies",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AnalysisStudies_CreatedAtUtc",
                table: "AnalysisStudies",
                column: "CreatedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_AnalysisStudies_IsArchived_Type_Status",
                table: "AnalysisStudies",
                columns: new[] { "IsArchived", "Type", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ReportRecords_StudyId_ReportVersion",
                table: "ReportRecords",
                columns: new[] { "StudyId", "ReportVersion" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReportRecords");

            migrationBuilder.DropTable(
                name: "StudyConfigurations");

            migrationBuilder.DropTable(
                name: "AnalysisStudies");
        }
    }
}
