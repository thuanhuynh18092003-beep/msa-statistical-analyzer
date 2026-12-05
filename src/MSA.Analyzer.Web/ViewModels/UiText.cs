using MSA.Analyzer.Core.Studies;

namespace MSA.Analyzer.Web.ViewModels;

public static class UiText
{
    public static string TypeLabel(StudyType type) => type switch
    {
        StudyType.Grr => "GR&R",
        StudyType.Arr => "AR&R",
        _ => "Không xác định"
    };

    public static string StatusLabel(StudyStatus status) => status switch
    {
        StudyStatus.Draft => "Bản nháp",
        StudyStatus.DataReady => "Sẵn sàng dữ liệu",
        StudyStatus.Analyzed => "Đã phân tích",
        StudyStatus.Reported => "Đã lập báo cáo",
        _ => "Không xác định"
    };
}
