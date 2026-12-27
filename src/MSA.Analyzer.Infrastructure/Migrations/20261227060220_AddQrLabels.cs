using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MSA.Analyzer.Infrastructure.Migrations
{
    /// <summary>
    /// TASK-044 (ADR-007 §27.3): tạo năm bảng tem QR (QrEligibilityDecisions, QrApprovalEvents, Labels, LabelRevocations, LabelRenderEvents),
    /// chỉ mục §28 và 15 trigger chỉ thêm (<see cref="QrLabelTriggers"/>). Chỉ bổ sung: không ALTER, DROP hay dựng lại bảng cũ, không UPDATE
    /// dữ liệu cũ; khóa ngoại tới bảng cũ ON DELETE RESTRICT.
    /// </summary>
    public partial class AddQrLabels : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "QrEligibilityDecisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    StudyId = table.Column<Guid>(type: "TEXT", nullable: false),
                    GrrRunId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ArrRunId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SnapshotToken = table.Column<Guid>(type: "TEXT", nullable: false),
                    AlgorithmVersion = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    Stage = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Outcome = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    RuleCodes = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    InputsJson = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: false),
                    CriteriaVersion = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    ConfigFingerprint = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ProcessRules = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    EvaluatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    EvaluatedByUserId = table.Column<string>(type: "TEXT", maxLength: 450, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QrEligibilityDecisions", x => x.Id);
                    table.CheckConstraint("CK_QrEligibilityDecisions_Run", "(\"GrrRunId\" IS NULL) <> (\"ArrRunId\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_QrEligibilityDecisions_AnalysisStudies_StudyId",
                        column: x => x.StudyId,
                        principalTable: "AnalysisStudies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_QrEligibilityDecisions_ArrAnalysisRuns_ArrRunId",
                        column: x => x.ArrRunId,
                        principalTable: "ArrAnalysisRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_QrEligibilityDecisions_GrrAnalysisRuns_GrrRunId",
                        column: x => x.GrrRunId,
                        principalTable: "GrrAnalysisRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "QrApprovalEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    StudyId = table.Column<Guid>(type: "TEXT", nullable: false),
                    GrrRunId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ArrRunId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Sequence = table.Column<int>(type: "INTEGER", nullable: false),
                    Action = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    ActorUserId = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    ActorUserName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    ConditionalReason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    EligibilityDecisionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    RequestEventId = table.Column<Guid>(type: "TEXT", nullable: true),
                    OccurredAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CorrelationId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QrApprovalEvents", x => x.Id);
                    table.CheckConstraint("CK_QrApprovalEvents_Run", "(\"GrrRunId\" IS NULL) <> (\"ArrRunId\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_QrApprovalEvents_AnalysisStudies_StudyId",
                        column: x => x.StudyId,
                        principalTable: "AnalysisStudies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_QrApprovalEvents_ArrAnalysisRuns_ArrRunId",
                        column: x => x.ArrRunId,
                        principalTable: "ArrAnalysisRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_QrApprovalEvents_GrrAnalysisRuns_GrrRunId",
                        column: x => x.GrrRunId,
                        principalTable: "GrrAnalysisRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_QrApprovalEvents_QrApprovalEvents_RequestEventId",
                        column: x => x.RequestEventId,
                        principalTable: "QrApprovalEvents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_QrApprovalEvents_QrEligibilityDecisions_EligibilityDecisionId",
                        column: x => x.EligibilityDecisionId,
                        principalTable: "QrEligibilityDecisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Labels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    StudyId = table.Column<Guid>(type: "TEXT", nullable: false),
                    GrrRunId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ArrRunId = table.Column<Guid>(type: "TEXT", nullable: true),
                    LookupCode = table.Column<string>(type: "TEXT", maxLength: 26, nullable: false),
                    DisplayNumber = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    ApprovalEventId = table.Column<Guid>(type: "TEXT", nullable: false),
                    EligibilityDecisionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Outcome = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    ResultText = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    ContentJson = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                    TemplateVersion = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    QrPayload = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    SupersedesLabelId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedByUserId = table.Column<string>(type: "TEXT", maxLength: 450, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Labels", x => x.Id);
                    table.CheckConstraint("CK_Labels_Run", "(\"GrrRunId\" IS NULL) <> (\"ArrRunId\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_Labels_AnalysisStudies_StudyId",
                        column: x => x.StudyId,
                        principalTable: "AnalysisStudies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Labels_ArrAnalysisRuns_ArrRunId",
                        column: x => x.ArrRunId,
                        principalTable: "ArrAnalysisRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Labels_GrrAnalysisRuns_GrrRunId",
                        column: x => x.GrrRunId,
                        principalTable: "GrrAnalysisRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Labels_Labels_SupersedesLabelId",
                        column: x => x.SupersedesLabelId,
                        principalTable: "Labels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Labels_QrApprovalEvents_ApprovalEventId",
                        column: x => x.ApprovalEventId,
                        principalTable: "QrApprovalEvents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Labels_QrEligibilityDecisions_EligibilityDecisionId",
                        column: x => x.EligibilityDecisionId,
                        principalTable: "QrEligibilityDecisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LabelRenderEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    LabelId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Format = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    RenderedByUserId = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    RenderedByUserName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    RenderedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    EligibilityOutcome = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    CriteriaVersion = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    ConfigFingerprint = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    LabelWidthMm = table.Column<decimal>(type: "TEXT", nullable: false),
                    LabelHeightMm = table.Column<decimal>(type: "TEXT", nullable: false),
                    CorrelationId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LabelRenderEvents", x => x.Id);
                    table.CheckConstraint("CK_LabelRenderEvents_Format", "\"Format\" IN ('Page', 'PdfLabel', 'PdfA4')");
                    table.ForeignKey(
                        name: "FK_LabelRenderEvents_Labels_LabelId",
                        column: x => x.LabelId,
                        principalTable: "Labels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LabelRevocations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    LabelId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Scope = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    ApprovalEventId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    RevokedByUserId = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    RevokedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LabelRevocations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LabelRevocations_Labels_LabelId",
                        column: x => x.LabelId,
                        principalTable: "Labels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LabelRevocations_QrApprovalEvents_ApprovalEventId",
                        column: x => x.ApprovalEventId,
                        principalTable: "QrApprovalEvents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LabelRenderEvents_LabelId",
                table: "LabelRenderEvents",
                column: "LabelId");

            migrationBuilder.CreateIndex(
                name: "IX_LabelRenderEvents_RenderedByUserId_RenderedAtUtc",
                table: "LabelRenderEvents",
                columns: new[] { "RenderedByUserId", "RenderedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_LabelRevocations_ApprovalEventId",
                table: "LabelRevocations",
                column: "ApprovalEventId");

            migrationBuilder.CreateIndex(
                name: "IX_LabelRevocations_LabelId",
                table: "LabelRevocations",
                column: "LabelId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Labels_ApprovalEventId_Initial",
                table: "Labels",
                column: "ApprovalEventId",
                unique: true,
                filter: "\"SupersedesLabelId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Labels_ArrRunId",
                table: "Labels",
                column: "ArrRunId");

            migrationBuilder.CreateIndex(
                name: "IX_Labels_DisplayNumber",
                table: "Labels",
                column: "DisplayNumber");

            migrationBuilder.CreateIndex(
                name: "IX_Labels_EligibilityDecisionId",
                table: "Labels",
                column: "EligibilityDecisionId");

            migrationBuilder.CreateIndex(
                name: "IX_Labels_GrrRunId",
                table: "Labels",
                column: "GrrRunId");

            migrationBuilder.CreateIndex(
                name: "IX_Labels_LookupCode",
                table: "Labels",
                column: "LookupCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Labels_StudyId",
                table: "Labels",
                column: "StudyId");

            migrationBuilder.CreateIndex(
                name: "IX_Labels_SupersedesLabelId",
                table: "Labels",
                column: "SupersedesLabelId",
                unique: true,
                filter: "\"SupersedesLabelId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_QrApprovalEvents_ArrRunId_Sequence",
                table: "QrApprovalEvents",
                columns: new[] { "ArrRunId", "Sequence" },
                unique: true,
                filter: "\"ArrRunId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_QrApprovalEvents_EligibilityDecisionId",
                table: "QrApprovalEvents",
                column: "EligibilityDecisionId");

            migrationBuilder.CreateIndex(
                name: "IX_QrApprovalEvents_GrrRunId_Sequence",
                table: "QrApprovalEvents",
                columns: new[] { "GrrRunId", "Sequence" },
                unique: true,
                filter: "\"GrrRunId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_QrApprovalEvents_RequestEventId",
                table: "QrApprovalEvents",
                column: "RequestEventId");

            migrationBuilder.CreateIndex(
                name: "IX_QrApprovalEvents_StudyId",
                table: "QrApprovalEvents",
                column: "StudyId");

            migrationBuilder.CreateIndex(
                name: "IX_QrEligibilityDecisions_ArrRunId",
                table: "QrEligibilityDecisions",
                column: "ArrRunId");

            migrationBuilder.CreateIndex(
                name: "IX_QrEligibilityDecisions_GrrRunId",
                table: "QrEligibilityDecisions",
                column: "GrrRunId");

            migrationBuilder.CreateIndex(
                name: "IX_QrEligibilityDecisions_StudyId",
                table: "QrEligibilityDecisions",
                column: "StudyId");

            foreach (var sql in QrLabelTriggers.Up) migrationBuilder.Sql(sql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Chỉ dùng cho test trên bản sao: gỡ 15 trigger rồi xóa năm bảng mới (bảng cũ không đổi).
            foreach (var sql in QrLabelTriggers.Down) migrationBuilder.Sql(sql);

            migrationBuilder.DropTable(
                name: "LabelRenderEvents");

            migrationBuilder.DropTable(
                name: "LabelRevocations");

            migrationBuilder.DropTable(
                name: "Labels");

            migrationBuilder.DropTable(
                name: "QrApprovalEvents");

            migrationBuilder.DropTable(
                name: "QrEligibilityDecisions");
        }
    }
}
