using System.Security.Cryptography;
using MSA.Analyzer.Core.Qr;

namespace MSA.Analyzer.Infrastructure.Qr;

/// <summary>
/// TASK-044 (SPEC-QR-PRINT v1.1 §4.1, ADR-007 §26.2, AC-QR-12): mã tem = 128 bit từ <see cref="RandomNumberGenerator"/>, base32 RFC 4648
/// chữ hoa không đệm, 26 ký tự <c>[A-Z2-7]</c>. Không dùng RunId, khóa tự tăng hay số thứ tự ([OPS] Q2). Mỗi mã được khẳng định bằng
/// <see cref="QrLabelCode.IsWellFormed"/> (QS-43-7). Gọi ngoài giao dịch ghi (pha 2, ADR-007 §29.1).
/// </summary>
public sealed class LabelCodeGenerator
{
    public const int RandomBytes = 16;

    private readonly Action<Span<byte>> fill;

    public LabelCodeGenerator() : this(RandomNumberGenerator.Fill) { }

    /// <summary>Chỉ cho test: nguồn byte thay thế (giả lập mã trùng).</summary>
    internal LabelCodeGenerator(Action<Span<byte>> fill) => this.fill = fill ?? throw new ArgumentNullException(nameof(fill));

    public string Next()
    {
        Span<byte> bytes = stackalloc byte[RandomBytes];
        fill(bytes);
        var code = Base32(bytes);
        if (!QrLabelCode.IsWellFormed(code)) throw new InvalidOperationException("Mã tem sinh ra không đúng mẫu [A-Z2-7]{26}.");
        return code;
    }

    /// <summary>Base32 RFC 4648 §6 (chữ hoa, không đệm): 16 byte → 26 ký tự (130 bit, 2 bit cuối bằng 0).</summary>
    internal static string Base32(ReadOnlySpan<byte> data)
    {
        Span<char> output = stackalloc char[(data.Length * 8 + 4) / 5];
        var buffer = 0;
        var bits = 0;
        var index = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                output[index++] = QrLabelCode.Alphabet[(buffer >> (bits - 5)) & 31];
                bits -= 5;
            }
        }
        if (bits > 0) output[index++] = QrLabelCode.Alphabet[(buffer << (5 - bits)) & 31];
        return new string(output[..index]);
    }
}
