using System.IO.Compression;
using System.Text;
using FZip.Core.Encoding;
using FZip.Core.Engine;
using FZip.Core.Models;
using Xunit;

namespace FZip.Tests;

public sealed class ZipEncodingDetectorTests
{
    static ZipEncodingDetectorTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    [Fact]
    public void Detects_Korean_CP949_From_RawBytes()
    {
        var cp949 = Encoding.GetEncoding(949);
        var samples = new List<byte[]>
        {
            cp949.GetBytes("보고서_2026년_최종.txt"),
            cp949.GetBytes("폴더/한글파일명_테스트.pdf")
        };

        var result = ZipEncodingDetector.DetectFromRawBytes(samples);
        Assert.Equal(949, result.CodePage);
    }

    [Fact]
    public void Detects_Japanese_ShiftJis_From_RawBytes()
    {
        var sjis = Encoding.GetEncoding(932);
        var samples = new List<byte[]>
        {
            sjis.GetBytes("テストファイル_日本語.txt"),
            sjis.GetBytes("フォルダ/おはよう世界.txt")
        };

        var result = ZipEncodingDetector.DetectFromRawBytes(samples);
        Assert.Equal(932, result.CodePage);
    }

    [Fact]
    public void Detects_Utf8_From_RawBytes()
    {
        var samples = new List<byte[]>
        {
            Encoding.UTF8.GetBytes("한글_UTF8_테스트.txt"),
            Encoding.UTF8.GetBytes("日本語_UTF8.txt")
        };

        var result = ZipEncodingDetector.DetectFromRawBytes(samples);
        Assert.Equal(65001, result.CodePage);
    }

    [Fact]
    public async Task EndToEnd_CP949_Zip_Lists_And_Extracts_Without_Mojibake()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "FZipTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var zipPath = Path.Combine(tempDir, "cp949_sample.zip");
            var cp949 = Encoding.GetEncoding(949);
            const string expectedName = "한글문서_보고서.txt";

            // Create a genuine CP949-encoded ZIP (without UTF-8 flag)
            using (var fs = File.Create(zipPath))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false, entryNameEncoding: cp949))
            {
                var entry = archive.CreateEntry(expectedName);
                using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
                writer.Write("안녕하세요 FZip!");
            }

            var detected = ZipEncodingDetector.Detect(zipPath);
            Assert.Equal(949, detected.CodePage);

            var service = new ArchiveService();
            var info = await service.ListArchiveAsync(zipPath);
            Assert.Contains(info.Entries, e => e.Name == expectedName);

            var extractDir = Path.Combine(tempDir, "out");
            await service.ExtractAsync(zipPath, ExtractMode.CustomDirectory, extractDir);
            var extractedFile = Path.Combine(extractDir, expectedName);
            Assert.True(File.Exists(extractedFile), $"Expected extracted file at {extractedFile}");
            Assert.Equal("안녕하세요 FZip!", await File.ReadAllTextAsync(extractedFile));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
