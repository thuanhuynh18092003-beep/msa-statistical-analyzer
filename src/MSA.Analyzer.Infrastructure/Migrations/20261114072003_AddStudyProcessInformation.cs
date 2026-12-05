using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MSA.Analyzer.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddStudyProcessInformation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ModelCode",
                table: "AnalysisStudies",
                type: "TEXT",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProcessCode",
                table: "AnalysisStudies",
                type: "TEXT",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProcessName",
                table: "AnalysisStudies",
                type: "TEXT",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ModelCode",
                table: "AnalysisStudies");

            migrationBuilder.DropColumn(
                name: "ProcessCode",
                table: "AnalysisStudies");

            migrationBuilder.DropColumn(
                name: "ProcessName",
                table: "AnalysisStudies");
        }
    }
}
