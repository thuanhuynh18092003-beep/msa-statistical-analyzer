using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MSA.Analyzer.Infrastructure.Migrations
{
    /// <summary>
    /// DEV-FIX-053 (BUG-053, TASK-026 §8/AC-10): bổ sung trigger <c>BEFORE INSERT</c> trên <c>ReportRecords</c> và
    /// <c>ReportRecordContents</c> chặn <c>REPLACE INTO</c> / <c>INSERT OR REPLACE</c> ghi đè hoặc xóa phiên bản báo cáo đã phát hành
    /// (<see cref="ReportVersionTriggers.CreateInsertGuards"/>). Chỉ bổ sung: không đổi bảng, cột, chỉ mục, dữ liệu hay migration
    /// <c>AddReportVersionHistory</c>; mô hình EF không đổi.
    /// </summary>
    public partial class ReportVersionInsertGuard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var sql in ReportVersionTriggers.CreateInsertGuards) migrationBuilder.Sql(sql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Chỉ gỡ hai trigger mới (rollback lược đồ trên bản sao).
            foreach (var sql in ReportVersionTriggers.DropInsertGuards) migrationBuilder.Sql(sql);
        }
    }
}
