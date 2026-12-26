using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MSA.Analyzer.Infrastructure.Migrations
{
    /// <summary>
    /// TASK-042 (QS-41-2, QS-41-4 của QC-TASK-041): bổ sung ba trigger trên <c>AnalysisStudies</c> — chặn <c>UPDATE</c> đổi <c>Id</c>/rowid,
    /// chặn <c>UPDATE OF Code</c> trùng mã của Study khác (thông điệp đúng chữ chỉ mục UNIQUE), chặn <c>DELETE</c> (<see cref="StudyGuardTriggers"/>).
    /// Chỉ bổ sung: không đổi bảng, cột, chỉ mục, khóa ngoại hay dữ liệu; mô hình EF không đổi.
    /// </summary>
    public partial class AnalysisStudyDeleteAndKeyGuard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var sql in StudyGuardTriggers.Up) migrationBuilder.Sql(sql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Chỉ dùng cho test trên bản sao: gỡ ba trigger của migration này.
            foreach (var sql in StudyGuardTriggers.Down) migrationBuilder.Sql(sql);
        }
    }
}
