using System.Globalization;
using System.Text;

namespace MSA.Analyzer.Infrastructure.Qr;

/// <summary>
/// TASK-045 (QS-44-1): độ dài của lý do người dùng nhập khi so với mức tối thiểu ([SPEC] §3.2). Đếm theo phần tử văn bản (chữ có dấu tổ hợp là một
/// ký tự); phần tử không có ký tự nào nhìn thấy được thì không tính; các khoảng trắng liền nhau tính là một ký tự.
/// </summary>
internal static class QrReasonText
{
    public static int VisibleLength(string text)
    {
        var count = 0;
        var afterSpace = false;
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            var visible = false;
            var space = false;
            foreach (var rune in element.EnumerateRunes())
            {
                if (Rune.IsWhiteSpace(rune)) space = true;
                else if (!IsInvisible(rune)) visible = true;
            }
            if (visible) { count++; afterSpace = false; }
            else if (space && !afterSpace) { count++; afterSpace = true; }
        }
        return count;
    }

    /// <summary>
    /// Ký tự không vẽ gì: điều khiển, định dạng (U+200B, U+200D, U+FEFF, U+00AD, dấu hướng chữ…), chưa gán, dùng riêng, surrogate lẻ, dấu tổ hợp
    /// (dấu đứng một mình không phải chữ), và các ký tự thuộc nhóm chữ/ký hiệu nhưng hiển thị trống (Default_Ignorable của Unicode, chữ Braille trống).
    /// </summary>
    private static bool IsInvisible(Rune rune) => Rune.GetUnicodeCategory(rune) switch
    {
        UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse or UnicodeCategory.Surrogate or
            UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark => true,
        _ => rune.Value is 0x115F or 0x1160 or 0x3164 or 0xFFA0 or 0x2800
    };
}
