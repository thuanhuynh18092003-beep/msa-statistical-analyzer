using System.Globalization;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Core.Studies;

namespace MSA.Analyzer.Core.Qr;

/// <summary>
/// TASK-043 (QR-PASS-CRITERIA v1.1 §3.3, §4.4; SPEC-QR-PRINT v1.1 §8): tham số tiêu chí "đạt" cho tem QR, khóa cấu hình <c>Qr:Criteria:*</c>.
/// Mặc định đúng [CRIT] (Project Owner giữ mặc định 26/12/2026, PO-QR-01..10). Bất biến sau khi tạo.
/// Ngưỡng 0,10/0,30 và ndc ≥ 5 <b>không</b> là tham số (thuộc SPEC-MSA-CLASSIFICATION v1.0).
/// </summary>
public sealed record QrCriteriaOptions
{
    /// <summary>Tiền tố khóa cấu hình.</summary>
    public const string SectionName = "Qr:Criteria";

    public QrGrrCriteriaOptions Grr { get; init; } = new();
    public QrArrCriteriaOptions Arr { get; init; } = new();

    /// <summary>
    /// [SPEC] §3.8: <c>Qr:Criteria:RequireExecutor</c> (mặc định <c>true</c>). Quy tắc quy trình do Infrastructure áp dụng (<c>QR-P-NO-EXECUTOR</c>);
    /// không thuộc dấu vân tay [CRIT] §5.3 và không ảnh hưởng <see cref="QrEligibilityService"/>.
    /// </summary>
    public bool RequireExecutor { get; init; } = true;

    public static QrCriteriaOptions Default { get; } = new();

    /// <summary>
    /// Lỗi kiểm tra cấu trúc (rỗng nếu hợp lệ), dùng cả cho <see cref="QrEligibilityService"/>. Mỗi lỗi nêu tên khóa đầy đủ và quy tắc,
    /// không in giá trị. Chính sách triển khai (<c>Arr:Enabled</c> phải tắt, PO-QR-04) kiểm thêm ở <see cref="ValidateDeployment"/>.
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (Grr is not { } g || Arr is not { } a)
        {
            errors.Add($"Cấu hình '{SectionName}' không hợp lệ: thiếu nhóm tham số Grr hoặc Arr.");
            return errors;
        }
        Range(errors, "Grr:MinParts", g.MinParts, GrrConfigurationLimits.MinParts, GrrConfigurationLimits.MaxParts);
        Range(errors, "Grr:MinOperators", g.MinOperators, GrrConfigurationLimits.MinAppraisers, GrrConfigurationLimits.MaxAppraisers);
        Range(errors, "Grr:MinTrials", g.MinTrials, GrrConfigurationLimits.MinTrials, GrrConfigurationLimits.MaxTrials);
        Versions(errors, "Grr:AllowedAlgorithmVersions", g.AllowedAlgorithmVersions, QrCriteriaKnownVersions.Grr);
        Range(errors, "Arr:MinParts", a.MinParts, 2, int.MaxValue);
        Range(errors, "Arr:MinTrials", a.MinTrials, 2, int.MaxValue);
        Range(errors, "Arr:MinAppraisers", a.MinAppraisers, 2, int.MaxValue);
        if (!double.IsFinite(a.KappaMin) || a.KappaMin < 0 || a.KappaMin >= 1)
            errors.Add(Message("Arr:KappaMin", "phải là số thực hữu hạn, lớn hơn hoặc bằng 0 và nhỏ hơn 1 (định dạng invariant, ví dụ 0.75)."));
        if (a.UseCiLowerBound)
            errors.Add(Message("Arr:UseCiLowerBound", "chưa có đặc tả cách dùng cận dưới CI 95 % (PO-QR-07); phải là false."));
        Versions(errors, "Arr:AllowedAlgorithmVersions", a.AllowedAlgorithmVersions, QrCriteriaKnownVersions.Arr);
        return errors;
    }

    /// <summary>
    /// <see cref="Validate"/> cộng chính sách triển khai: <c>Arr:Enabled</c> phải là <c>false</c> cho tới khi có SPEC-ARR-AGREEMENT được duyệt
    /// ([CRIT] §4.1, PO-QR-04). Bật nhánh AR&amp;R chỉ dùng trong kiểm thử (dựng <see cref="QrCriteriaOptions"/> trực tiếp, [CRIT] §9.3).
    /// </summary>
    public IReadOnlyList<string> ValidateDeployment()
    {
        var errors = Validate().ToList();
        if (Arr is { Enabled: true })
            errors.Add(Message("Arr:Enabled", "tem QR cho AR&R chỉ được bật khi có SPEC-ARR-AGREEMENT được Project Owner duyệt (PO-QR-04); phải là false."));
        return errors;
    }

    /// <summary>Ném <see cref="QrCriteriaConfigurationException"/> nếu không hợp lệ; trả chính đối tượng.</summary>
    public QrCriteriaOptions EnsureValid()
    {
        var errors = Validate();
        if (errors.Count > 0) throw new QrCriteriaConfigurationException(errors);
        return this;
    }

    /// <summary>
    /// Đọc các khóa <c>Qr:Criteria:*</c> (đường dẫn tương đối với <see cref="SectionName"/>, phân tách bằng <c>:</c>, không phân biệt hoa thường)
    /// rồi kiểm tra. Khóa không có giá trị (null, rỗng, chỉ khoảng trắng) dùng mặc định. Khóa lạ, sai kiểu hoặc ngoài phạm vi → lỗi khởi động
    /// nêu tên khóa, không in giá trị. Danh sách (<c>AllowedAlgorithmVersions:0</c>, <c>:1</c>…) thay toàn bộ danh sách mặc định.
    /// </summary>
    public static QrCriteriaOptions FromConfiguration(IEnumerable<KeyValuePair<string, string?>> relativeEntries)
    {
        ArgumentNullException.ThrowIfNull(relativeEntries);
        var errors = new List<string>();
        var grr = new QrGrrCriteriaOptions();
        var arr = new QrArrCriteriaOptions();
        var requireExecutor = true;
        var grrVersions = new SortedDictionary<int, string>();
        var arrVersions = new SortedDictionary<int, string>();
        var grrVersionsSeen = false;
        var arrVersionsSeen = false;

        foreach (var (rawKey, value) in relativeEntries)
        {
            if (string.IsNullOrEmpty(rawKey) || value is null) continue; // nút nhóm (Grr, Arr, …) không có giá trị
            var key = rawKey.Trim();
            var full = SectionName + ":" + key;
            var parts = key.Split(':');
            if (IsList(parts, "Grr", out var gIndex))
            {
                grrVersionsSeen = true;
                AddVersion(errors, full, gIndex, value, grrVersions);
                continue;
            }
            if (IsList(parts, "Arr", out var aIndex))
            {
                arrVersionsSeen = true;
                AddVersion(errors, full, aIndex, value, arrVersions);
                continue;
            }
            // TASK-044 (QS-43-2): giá trị rỗng nghĩa là dùng mặc định, nhưng khóa lạ (viết sai tên) vẫn bị báo.
            if (string.IsNullOrWhiteSpace(value))
            {
                if (!KnownScalarKeys.Contains(key)) errors.Add(UnknownKey(full));
                continue;
            }
            switch (key.ToUpperInvariant())
            {
                case "REQUIREEXECUTOR": requireExecutor = Bool(errors, full, value, requireExecutor); break;
                case "GRR:ALLOWCONDITIONAL": grr = grr with { AllowConditional = Bool(errors, full, value, grr.AllowConditional) }; break;
                case "GRR:TOLERANCEGATE": grr = grr with { ToleranceGate = Bool(errors, full, value, grr.ToleranceGate) }; break;
                case "GRR:REQUIRETOLERANCE": grr = grr with { RequireTolerance = Bool(errors, full, value, grr.RequireTolerance) }; break;
                case "GRR:MINPARTS": grr = grr with { MinParts = Int(errors, full, value, grr.MinParts) }; break;
                case "GRR:MINOPERATORS": grr = grr with { MinOperators = Int(errors, full, value, grr.MinOperators) }; break;
                case "GRR:MINTRIALS": grr = grr with { MinTrials = Int(errors, full, value, grr.MinTrials) }; break;
                case "ARR:ENABLED": arr = arr with { Enabled = Bool(errors, full, value, arr.Enabled) }; break;
                case "ARR:ALLOWCONDITIONAL": arr = arr with { AllowConditional = Bool(errors, full, value, arr.AllowConditional) }; break;
                case "ARR:MINPARTS": arr = arr with { MinParts = Int(errors, full, value, arr.MinParts) }; break;
                case "ARR:MINTRIALS": arr = arr with { MinTrials = Int(errors, full, value, arr.MinTrials) }; break;
                case "ARR:MINAPPRAISERS": arr = arr with { MinAppraisers = Int(errors, full, value, arr.MinAppraisers) }; break;
                case "ARR:KAPPAMIN": arr = arr with { KappaMin = Real(errors, full, value, arr.KappaMin) }; break;
                case "ARR:REQUIREFLEISS": arr = arr with { RequireFleiss = Bool(errors, full, value, arr.RequireFleiss) }; break;
                case "ARR:USECILOWERBOUND": arr = arr with { UseCiLowerBound = Bool(errors, full, value, arr.UseCiLowerBound) }; break;
                case "GRR:ALLOWEDALGORITHMVERSIONS":
                case "ARR:ALLOWEDALGORITHMVERSIONS":
                    errors.Add(Message(key, "phải là danh sách (khóa con :0, :1, …), không phải một giá trị đơn."));
                    break;
                default:
                    errors.Add(UnknownKey(full));
                    break;
            }
        }

        if (grrVersionsSeen) grr = grr with { AllowedAlgorithmVersions = grrVersions.Values.ToArray() };
        if (arrVersionsSeen) arr = arr with { AllowedAlgorithmVersions = arrVersions.Values.ToArray() };
        var options = new QrCriteriaOptions { Grr = grr, Arr = arr, RequireExecutor = requireExecutor };
        // TASK-044 (QS-43-1): báo cả lỗi phạm vi/chính sách trong cùng lần với lỗi cú pháp và khóa lạ, để người vận hành sửa một lượt.
        // Khóa đã có lỗi cú pháp (giữ giá trị mặc định) thì không báo thêm lỗi phạm vi của chính khóa đó.
        var parsedKeys = errors.Select(KeyOf).OfType<string>().ToList();
        foreach (var error in options.ValidateDeployment())
        {
            var key = KeyOf(error);
            if (key is not null && parsedKeys.Any(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase) ||
                                                       k.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase))) continue;
            errors.Add(error);
        }
        if (errors.Count > 0) throw new QrCriteriaConfigurationException(errors);
        return options;
    }

    /// <summary>Khóa hợp lệ có giá trị đơn (đường dẫn tương đối với <see cref="SectionName"/>, không phân biệt hoa thường).</summary>
    private static readonly HashSet<string> KnownScalarKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "RequireExecutor", "Grr:AllowConditional", "Grr:ToleranceGate", "Grr:RequireTolerance", "Grr:MinParts", "Grr:MinOperators", "Grr:MinTrials",
        "Arr:Enabled", "Arr:AllowConditional", "Arr:MinParts", "Arr:MinTrials", "Arr:MinAppraisers", "Arr:KappaMin", "Arr:RequireFleiss",
        "Arr:UseCiLowerBound"
    };

    private static string UnknownKey(string full) => $"Cấu hình '{full}' không được hỗ trợ (khóa lạ hoặc viết sai tên).";

    /// <summary>Tên khóa đầy đủ trong thông điệp lỗi (phần giữa cặp nháy đơn đầu tiên).</summary>
    private static string? KeyOf(string error)
    {
        var start = error.IndexOf('\'');
        var end = start < 0 ? -1 : error.IndexOf('\'', start + 1);
        return end > start ? error[(start + 1)..end] : null;
    }

    private static bool IsList(string[] parts, string group, out string index)
    {
        index = "";
        if (parts.Length != 3 || !parts[0].Equals(group, StringComparison.OrdinalIgnoreCase) ||
            !parts[1].Equals("AllowedAlgorithmVersions", StringComparison.OrdinalIgnoreCase)) return false;
        index = parts[2];
        return true;
    }

    private static void AddVersion(List<string> errors, string full, string index, string value, SortedDictionary<int, string> target)
    {
        if (!int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out var i))
        {
            errors.Add($"Cấu hình '{full}' không hợp lệ: chỉ số danh sách phải là số nguyên không âm.");
            return;
        }
        target[i] = value;
    }

    private static string Message(string relativeKey, string rule) => $"Cấu hình '{SectionName}:{relativeKey}' không hợp lệ: {rule}";

    private static void Range(List<string> errors, string key, int value, int min, int max)
    {
        if (value < min || value > max)
            errors.Add(Message(key, max == int.MaxValue ? $"phải là số nguyên lớn hơn hoặc bằng {min}." : $"phải là số nguyên từ {min} đến {max}."));
    }

    private static void Versions(List<string> errors, string key, IReadOnlyList<string>? versions, IReadOnlyList<string> known)
    {
        if (versions is null || versions.Count == 0)
        {
            errors.Add(Message(key, "phải có ít nhất một phiên bản."));
            return;
        }
        if (versions.Any(v => string.IsNullOrWhiteSpace(v) || !known.Contains(v, StringComparer.Ordinal)))
            errors.Add(Message(key, $"chỉ được chứa phiên bản thuật toán đã được msa-statistician duyệt cho tem QR ({string.Join(", ", known)})."));
        if (versions.Distinct(StringComparer.Ordinal).Count() != versions.Count)
            errors.Add(Message(key, "không được lặp phiên bản."));
    }

    private static bool Bool(List<string> errors, string full, string value, bool fallback)
    {
        if (bool.TryParse(value.Trim(), out var result)) return result;
        errors.Add($"Cấu hình '{full}' không hợp lệ: phải là true hoặc false.");
        return fallback;
    }

    private static int Int(List<string> errors, string full, string value, int fallback)
    {
        if (int.TryParse(value.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var result)) return result;
        errors.Add($"Cấu hình '{full}' không hợp lệ: phải là số nguyên.");
        return fallback;
    }

    private static double Real(List<string> errors, string full, string value, double fallback)
    {
        if (double.TryParse(value.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                CultureInfo.InvariantCulture, out var result) && double.IsFinite(result)) return result;
        errors.Add($"Cấu hình '{full}' không hợp lệ: phải là số thực hữu hạn (định dạng invariant, dấu chấm thập phân).");
        return fallback;
    }
}

/// <summary>[CRIT] §3.3: tham số GR&amp;R (<c>Qr:Criteria:Grr:*</c>).</summary>
public sealed record QrGrrCriteriaOptions
{
    /// <summary>PO-QR-01: <c>C.Passed</c> và %Tolerance 10–30 % không tạo tem.</summary>
    public bool AllowConditional { get; init; }
    /// <summary>PO-QR-02: áp dụng QR-G-05 và nhánh tolerance của QR-G-07/QR-G-08 khi có LSL/USL hợp lệ.</summary>
    public bool ToleranceGate { get; init; } = true;
    /// <summary>PO-QR-03: không bắt buộc LSL/USL.</summary>
    public bool RequireTolerance { get; init; }
    /// <summary>PO-QR-10: 10 × 2 × 2.</summary>
    public int MinParts { get; init; } = 10;
    public int MinOperators { get; init; } = 2;
    public int MinTrials { get; init; } = 2;
    public IReadOnlyList<string> AllowedAlgorithmVersions { get; init; } = [GrrResult.AlgorithmVersion];
}

/// <summary>[CRIT] §4.4: tham số AR&amp;R (<c>Qr:Criteria:Arr:*</c>). Nhánh AR&amp;R tắt (PO-QR-04).</summary>
public sealed record QrArrCriteriaOptions
{
    public bool Enabled { get; init; }
    public bool AllowConditional { get; init; }
    /// <summary>PO-QR-05.</summary>
    public int MinParts { get; init; } = 10;
    public int MinTrials { get; init; } = 2;
    public int MinAppraisers { get; init; } = 2;
    /// <summary>PO-QR-06: so sánh chặt <c>kappa &gt; KappaMin</c>.</summary>
    public double KappaMin { get; init; } = 0.75;
    public bool RequireFleiss { get; init; } = true;
    /// <summary>PO-QR-07: dùng giá trị điểm.</summary>
    public bool UseCiLowerBound { get; init; }
    public IReadOnlyList<string> AllowedAlgorithmVersions { get; init; } = [AttributeResult.AlgorithmVersion];
}

/// <summary>Phiên bản thuật toán đã được msa-statistician duyệt cho tem QR ([CRIT] §3.3, §4.4). Thêm phiên bản cần đặc tả được duyệt.</summary>
public static class QrCriteriaKnownVersions
{
    public static readonly IReadOnlyList<string> Grr = ["crossed-random-effects-1.1"];
    public static readonly IReadOnlyList<string> Arr = ["attribute-agreement-1.1"];
}

/// <summary>Cấu hình <c>Qr:Criteria:*</c> sai. Thông điệp nêu tên khóa và quy tắc, không in giá trị.</summary>
public sealed class QrCriteriaConfigurationException(IReadOnlyList<string> errors)
    : InvalidOperationException(string.Join(" ", errors))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}
