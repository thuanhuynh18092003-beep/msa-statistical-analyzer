using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MSA.Analyzer.Infrastructure.Migrations
{
    /// <summary>
    /// TASK-039 (ADR-003 §4.1.1, <c>TASK-039-quan-sat-con-mo.md</c> §1.4–1.5): thêm hai cột nullable <c>AnalysisDataToken</c> và
    /// <c>AnalysisDataTokenBase</c> trên <c>AnalysisStudies</c>. Chỉ <c>ALTER TABLE … ADD COLUMN</c>: không chỉ mục, không giá trị mặc định,
    /// không UPDATE dữ liệu (dòng cũ null → token hiệu lực = <c>ConcurrencyToken</c>), không dựng lại bảng.
    /// </summary>
    public partial class AddAnalysisDataToken : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AnalysisDataToken",
                table: "AnalysisStudies",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AnalysisDataTokenBase",
                table: "AnalysisStudies",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Chỉ dùng cho test trên bản sao. Rollback thật chạy bản cũ trên lược đồ mới, không chạy Down (ADR-004 §4.8).
            migrationBuilder.DropColumn(
                name: "AnalysisDataToken",
                table: "AnalysisStudies");

            migrationBuilder.DropColumn(
                name: "AnalysisDataTokenBase",
                table: "AnalysisStudies");
        }
    }
}
