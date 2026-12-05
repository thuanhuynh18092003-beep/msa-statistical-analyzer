using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MSA.Analyzer.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddArrAnalysisRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ArrAnalysisRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    StudyId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SnapshotToken = table.Column<Guid>(type: "TEXT", nullable: false),
                    DatasetVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    ExecutedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    AlgorithmVersion = table.Column<string>(type: "TEXT", nullable: false),
                    Payload = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArrAnalysisRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ArrAnalysisRuns_AnalysisStudies_StudyId",
                        column: x => x.StudyId,
                        principalTable: "AnalysisStudies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ArrAnalysisRuns_StudyId_SnapshotToken_AlgorithmVersion",
                table: "ArrAnalysisRuns",
                columns: new[] { "StudyId", "SnapshotToken", "AlgorithmVersion" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ArrAnalysisRuns");
        }
    }
}
