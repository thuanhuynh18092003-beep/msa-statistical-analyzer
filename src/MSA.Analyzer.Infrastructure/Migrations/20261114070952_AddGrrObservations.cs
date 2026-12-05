using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MSA.Analyzer.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddGrrObservations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "GrrObservations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    StudyId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PartId = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    OperatorId = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    Trial = table.Column<int>(type: "INTEGER", nullable: false),
                    Measurement = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GrrObservations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GrrObservations_AnalysisStudies_StudyId",
                        column: x => x.StudyId,
                        principalTable: "AnalysisStudies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GrrObservations_StudyId_PartId_OperatorId_Trial",
                table: "GrrObservations",
                columns: new[] { "StudyId", "PartId", "OperatorId", "Trial" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GrrObservations");
        }
    }
}
