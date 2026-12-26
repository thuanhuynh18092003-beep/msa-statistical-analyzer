using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MSA.Analyzer.Infrastructure.Migrations
{
    /// <summary>
    /// TASK-041 (QS-1, QS-2 của QC-DEV-FIX-053): bổ sung trigger chỉ thêm cho <c>GrrAnalysisRuns</c>, <c>ArrAnalysisRuns</c> (chặn UPDATE,
    /// DELETE, chèn trùng khóa), trigger chống chèn đè <c>AnalysisStudies</c> (trùng Id/rowid, trùng Code của Study khác), và dựng lại
    /// <c>TR_AuditEvents_NoReplace</c> với điều kiện rowid <c>&lt;&gt; -1</c> (<see cref="AnalysisRunTriggers"/>). Chỉ bổ sung: không đổi bảng,
    /// cột, chỉ mục, khóa ngoại hay dữ liệu; mô hình EF không đổi.
    /// </summary>
    public partial class AnalysisRunAppendOnlyGuard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var sql in AnalysisRunTriggers.Up) migrationBuilder.Sql(sql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Chỉ dùng cho test trên bản sao: gỡ tám trigger mới, trả TR_AuditEvents_NoReplace về định nghĩa của AuditEventsInsertGuard.
            foreach (var sql in AnalysisRunTriggers.Down) migrationBuilder.Sql(sql);
        }
    }
}
