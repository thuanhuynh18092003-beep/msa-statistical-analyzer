using MSA.Analyzer.Infrastructure.Entities;

namespace MSA.Analyzer.Infrastructure.Services;

/// <summary>
/// TASK-039 (ADR-003 §4.1.1, <c>docs/architecture/TASK-039-quan-sat-con-mo.md</c> §1.4): nơi <b>duy nhất</b> gán
/// <see cref="AnalysisStudy.ConcurrencyToken"/>, <see cref="AnalysisStudy.AnalysisDataToken"/> và
/// <see cref="AnalysisStudy.AnalysisDataTokenBase"/>, và nơi duy nhất tính token dữ liệu phân tích hiệu lực.
/// <list type="bullet">
/// <item><c>ConcurrencyToken</c>: phiên bản dòng, đổi ở <b>mọi</b> lần ghi Study hoặc dữ liệu đầu vào (bất biến A, giữ nguyên).</item>
/// <item>Token phân tích hiệu lực (<see cref="Effective"/>): định danh bộ dữ liệu bộ tính dùng; chỉ đổi khi số đo, đánh giá/chuẩn,
/// thuộc tính <c>StudyConfiguration</c> hoặc <c>Type</c> đổi (bất biến A2).</item>
/// </list>
/// Thêm đường ghi mới: chọn <see cref="RenewAnalysisData"/> hoặc <see cref="RenewRowOnly"/>, thêm ca vào
/// <c>Task039.AnalysisTokenInvariantTests</c> và <c>Task031.TokenInvariantTests</c>.
/// </summary>
internal static class StudyTokens
{
    /// <summary>
    /// Token phân tích hiệu lực: <see cref="AnalysisStudy.AnalysisDataToken"/> khi có và cột gắn
    /// <see cref="AnalysisStudy.AnalysisDataTokenBase"/> bằng <see cref="AnalysisStudy.ConcurrencyToken"/>; ngược lại (dòng cũ, hoặc dòng
    /// bị bên không biết cột mới ghi sau đó) là <see cref="AnalysisStudy.ConcurrencyToken"/>. Hướng bảo thủ: tệ nhất một run đúng bị coi là
    /// lịch sử, không bao giờ một run sai bị coi là hiện hành.
    /// </summary>
    public static Guid Effective(AnalysisStudy study) =>
        Effective(study.ConcurrencyToken, study.AnalysisDataToken, study.AnalysisDataTokenBase);

    /// <summary>Như <see cref="Effective(AnalysisStudy)"/>, cho truy vấn chỉ đọc ba cột (không dịch sang SQL).</summary>
    public static Guid Effective(Guid concurrencyToken, Guid? analysisDataToken, Guid? analysisDataTokenBase) =>
        analysisDataToken is Guid token && analysisDataTokenBase == concurrencyToken ? token : concurrencyToken;

    /// <summary>Run có còn là kết quả hiện hành của Study không (một phép so duy nhất cho mọi nơi đọc).</summary>
    public static bool IsHistorical(Guid snapshotToken, Guid effectiveToken) => snapshotToken != effectiveToken;

    /// <summary>Tạo, Nhân bản: hai token mới, khác nhau (dùng nhầm token này thay token kia thì test đỏ ngay).</summary>
    public static void InitializeNew(AnalysisStudy study)
    {
        study.ConcurrencyToken = Guid.NewGuid();
        Guid analysis;
        do analysis = Guid.NewGuid(); while (analysis == study.ConcurrencyToken);
        study.AnalysisDataToken = analysis;
        study.AnalysisDataTokenBase = study.ConcurrencyToken;
    }

    /// <summary>Ghi dữ liệu phân tích (số đo, đánh giá/chuẩn, cấu hình, loại): đổi cả hai token.</summary>
    public static void RenewAnalysisData(AnalysisStudy study)
    {
        var previous = Effective(study);
        study.ConcurrencyToken = Guid.NewGuid();
        Guid analysis;
        do analysis = Guid.NewGuid(); while (analysis == study.ConcurrencyToken || analysis == previous);
        study.AnalysisDataToken = analysis;
        study.AnalysisDataTokenBase = study.ConcurrencyToken;
    }

    /// <summary>
    /// Ghi không đụng dữ liệu phân tích (mô tả, lưu trữ): đổi <c>ConcurrencyToken</c>, giữ token phân tích hiệu lực (tính <b>trước</b> khi đổi).
    /// Dòng cũ (cột null) được "vật chất hóa": <c>AnalysisDataToken</c> = <c>ConcurrencyToken</c> cũ, nên run hiện hành vẫn hiện hành.
    /// </summary>
    public static void RenewRowOnly(AnalysisStudy study)
    {
        var analysis = Effective(study);
        study.ConcurrencyToken = Guid.NewGuid();
        study.AnalysisDataToken = analysis;
        study.AnalysisDataTokenBase = study.ConcurrencyToken;
    }
}
