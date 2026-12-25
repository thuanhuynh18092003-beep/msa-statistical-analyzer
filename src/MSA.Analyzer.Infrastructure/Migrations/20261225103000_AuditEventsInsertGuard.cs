using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MSA.Analyzer.Infrastructure.Migrations
{
    /// <summary>
    /// DEV-FIX-035A (BUG-051, ADR-002 §4.6 quy tắc 2): bổ sung trigger <c>BEFORE INSERT</c> chặn <c>REPLACE INTO</c> /
    /// <c>INSERT OR REPLACE</c> ghi đè sự kiện kiểm toán đã có (<see cref="AuditTriggers.CreateInsertGuard"/>). Chỉ bổ sung: không đổi
    /// bảng, cột, dữ liệu hay migration <c>AddAuditTrail</c>; mô hình EF không đổi.
    /// </summary>
    public partial class AuditEventsInsertGuard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(AuditTriggers.CreateInsertGuard);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Chỉ gỡ trigger mới (rollback lược đồ trên bản sao).
            migrationBuilder.Sql(AuditTriggers.DropInsertGuard);
        }
    }
}
