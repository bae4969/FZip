using System.Buffers.Binary;
using System.Text;

namespace FZip.Core.Encoding;

public sealed record ZipEncodingResult(int? CodePage, string DisplayName, bool IsAutoDetected);

/// <summary>
/// Inspects raw ZIP Central Directory filename bytes to auto-detect UTF-8 vs CP949 (Korean) vs Shift-JIS (Japanese).
/// </summary>
public static class ZipEncodingDetector
{
    private const uint EocdSignature = 0x06054b50;
    private const uint CentralDirSignature = 0x02014b50;
    private const uint LocalHeaderSignature = 0x04034b50;
    private const ushort Utf8FlagMask = 0x0800;

    static ZipEncodingDetector()
    {
        System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static ZipEncodingResult Detect(string filePath)
    {
        if (!File.Exists(filePath))
            return new ZipEncodingResult(null, "UTF-8", false);

        var ext = Path.GetExtension(filePath);
        if (!ext.Equals(".zip", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".cbz", StringComparison.OrdinalIgnoreCase))
        {
            return new ZipEncodingResult(null, "UTF-8", false);
        }

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var rawNames = ReadRawEntryNames(fs, out bool anyNonAscii, out bool allNonAsciiHaveUtf8Flag);

            if (!anyNonAscii)
                return new ZipEncodingResult(null, "ASCII / UTF-8", true);

            if (allNonAsciiHaveUtf8Flag)
                return new ZipEncodingResult(65001, "UTF-8", true);

            return DetectFromRawBytes(rawNames);
        }
        catch
        {
            return new ZipEncodingResult(null, "UTF-8", false);
        }
    }

    public static ZipEncodingResult DetectFromRawBytes(IReadOnlyList<byte[]> rawNames)
    {
        var nonAscii = rawNames.Where(HasNonAscii).ToList();
        if (nonAscii.Count == 0)
            return new ZipEncodingResult(null, "ASCII / UTF-8", true);

        // 1. Strict UTF-8 check
        var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        bool allValidUtf8 = true;
        foreach (var bytes in nonAscii)
        {
            try
            {
                _ = strictUtf8.GetString(bytes);
            }
            catch
            {
                allValidUtf8 = false;
                break;
            }
        }
        if (allValidUtf8)
            return new ZipEncodingResult(65001, "UTF-8", true);

        // 2. Score CP949 (Korean) vs Shift-JIS (Japanese)
        var score949 = ScoreCodePage(nonAscii, 949, isKorean: true);
        var score932 = ScoreCodePage(nonAscii, 932, isKorean: false);

        if (score932 > score949 && score932 > 0)
            return new ZipEncodingResult(932, "Shift-JIS (CP932)", true);

        if (score949 > 0)
            return new ZipEncodingResult(949, "Korean (CP949)", true);

        if (score932 > 0)
            return new ZipEncodingResult(932, "Shift-JIS (CP932)", true);

        return new ZipEncodingResult(949, "Korean (CP949)", true);
    }

    private static int ScoreCodePage(List<byte[]> entries, int codePage, bool isKorean)
    {
        var enc = System.Text.Encoding.GetEncoding(
            codePage,
            EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback);

        int score = 0;
        int decodedEntries = 0;

        foreach (var bytes in entries)
        {
            string decoded;
            try
            {
                decoded = enc.GetString(bytes);
                decodedEntries++;
            }
            catch
            {
                score -= 50;
                continue;
            }

            foreach (char ch in decoded)
            {
                if (ch < 0x80) continue;

                if (isKorean)
                {
                    // Hangul Syllables (가-힣) & Jamo
                    if ((ch >= 0xAC00 && ch <= 0xD7A3) || (ch >= 0x3131 && ch <= 0x318E))
                        score += 12;
                    else if (ch >= 0x4E00 && ch <= 0x9FFF) // Hanja
                        score += 2;
                    else if (ch >= 0x3040 && ch <= 0x30FF) // Kana inside CP949
                        score += 1;
                    else if (char.IsControl(ch) || ch == '\uFFFD')
                        score -= 30;
                    else
                        score -= 2;
                }
                else
                {
                    // Hiragana, Katakana, Halfwidth Katakana
                    if ((ch >= 0x3040 && ch <= 0x309F) || (ch >= 0x30A0 && ch <= 0x30FF) || (ch >= 0xFF61 && ch <= 0xFF9F))
                        score += 14;
                    else if (ch >= 0x4E00 && ch <= 0x9FFF) // Kanji
                        score += 4;
                    else if (char.IsControl(ch) || ch == '\uFFFD')
                        score -= 30;
                    else
                        score -= 3;
                }
            }
        }

        return decodedEntries == 0 ? int.MinValue : score;
    }

    private static List<byte[]> ReadRawEntryNames(FileStream fs, out bool anyNonAscii, out bool allNonAsciiHaveUtf8Flag)
    {
        var result = new List<byte[]>();
        anyNonAscii = false;
        allNonAsciiHaveUtf8Flag = true;

        long cdOffset = -1;
        long cdSize = -1;

        // Locate EOCD in the last 66KB
        int tailLen = (int)Math.Min(fs.Length, 65536 + 22);
        if (tailLen >= 22)
        {
            byte[] tail = new byte[tailLen];
            fs.Seek(fs.Length - tailLen, SeekOrigin.Begin);
            fs.ReadExactly(tail);

            for (int i = tailLen - 22; i >= 0; i--)
            {
                if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i, 4)) == EocdSignature)
                {
                    uint size = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i + 12, 4));
                    uint offset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i + 16, 4));
                    if (offset != 0xFFFFFFFF && size != 0xFFFFFFFF && offset + size <= fs.Length)
                    {
                        cdOffset = offset;
                        cdSize = size;
                    }
                    break;
                }
            }
        }

        if (cdOffset >= 0 && cdSize > 0 && cdSize <= 32 * 1024 * 1024)
        {
            byte[] cd = new byte[cdSize];
            fs.Seek(cdOffset, SeekOrigin.Begin);
            fs.ReadExactly(cd);

            int pos = 0;
            while (pos + 46 <= cd.Length && result.Count < 4000)
            {
                if (BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(pos, 4)) != CentralDirSignature)
                    break;

                ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(pos + 8, 2));
                ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(pos + 28, 2));
                ushort extraLen = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(pos + 30, 2));
                ushort commentLen = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(pos + 32, 2));

                int nameStart = pos + 46;
                if (nameStart + nameLen > cd.Length) break;

                var nameBytes = cd.AsSpan(nameStart, nameLen).ToArray();
                if (HasNonAscii(nameBytes))
                {
                    anyNonAscii = true;
                    if ((flags & Utf8FlagMask) == 0)
                        allNonAsciiHaveUtf8Flag = false;
                    result.Add(nameBytes);
                }

                pos = nameStart + nameLen + extraLen + commentLen;
            }
            return result;
        }

        // Fallback: inspect first local file header if ZIP64 or truncated
        fs.Seek(0, SeekOrigin.Begin);
        byte[] header = new byte[30];
        if (fs.Read(header, 0, 30) == 30 && BinaryPrimitives.ReadUInt32LittleEndian(header) == LocalHeaderSignature)
        {
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6, 2));
            ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(26, 2));
            byte[] nameBytes = new byte[nameLen];
            if (fs.Read(nameBytes, 0, nameLen) == nameLen && HasNonAscii(nameBytes))
            {
                anyNonAscii = true;
                allNonAsciiHaveUtf8Flag = (flags & Utf8FlagMask) != 0;
                result.Add(nameBytes);
            }
        }

        return result;
    }

    private static bool HasNonAscii(byte[] bytes)
    {
        for (int i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] >= 0x80) return true;
        }
        return false;
    }
}
