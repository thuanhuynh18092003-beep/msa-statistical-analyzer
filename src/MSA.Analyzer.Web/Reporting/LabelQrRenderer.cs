using System.Globalization;
using System.Text;
using Net.Codecrete.QrCodeGenerator;

namespace MSA.Analyzer.Web.Reporting;

/// <summary>
/// TASK-045 (SPEC-QR-PRINT v1.1 §4.1, ADR-007 §30.1): ma trận QR của tem trong bộ nhớ, mức sửa lỗi M, vùng trống 4 module. Hai đầu ra dùng chung
/// một danh sách đoạn module liền nhau theo hàng: đường dẫn SVG (trang tem) và hình chữ nhật vector (PDF). Không ghi ảnh ra đĩa, không gọi mạng.
/// </summary>
public static class LabelQrRenderer
{
    public const int QuietZone = 4;

    public static QrCode Encode(string payload)
    {
        // boostEcl: false — giữ đúng mức M đã chọn.
        return QrCode.EncodeTextAdvanced(payload, QrCode.Ecc.Medium, boostEcl: false);
    }

    /// <summary>Đoạn module đen liền nhau theo hàng (tọa độ module, chưa cộng vùng trống).</summary>
    public static IEnumerable<(int X, int Y, int Length)> Runs(QrCode code)
    {
        for (var y = 0; y < code.Size; y++)
            for (var x = 0; x < code.Size; x++)
            {
                if (!code.GetModule(x, y)) continue;
                var start = x;
                while (x < code.Size && code.GetModule(x, y)) x++;
                yield return (start, y, x - start);
            }
    }

    /// <summary>Thuộc tính <c>d</c> của một <c>&lt;path&gt;</c>, đơn vị module, đã cộng vùng trống.</summary>
    public static string PathData(QrCode code)
    {
        var path = new StringBuilder();
        foreach (var (x, y, length) in Runs(code))
            path.Append(CultureInfo.InvariantCulture, $"M{x + QuietZone} {y + QuietZone}h{length}v1h-{length}z");
        return path.ToString();
    }
}
