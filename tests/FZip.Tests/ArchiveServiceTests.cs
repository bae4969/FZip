using FZip.Core.Engine;
using FZip.Core.Models;
using Xunit;

namespace FZip.Tests;

public sealed class ArchiveServiceTests
{
    [Fact]
    public void SmartExtract_SingleRootFile_ExtractsToParent()
    {
        var entries = new[]
        {
            new ArchiveEntry { FullPath = "readme.txt", IsDirectory = false }
        };
        var dest = ArchiveService.ResolveSmartExtractDirectory(@"C:\Downloads\single.zip", entries);
        Assert.Equal(@"C:\Downloads", dest);
    }

    [Fact]
    public void SmartExtract_SingleRootFolder_ExtractsToParentWithoutNesting()
    {
        var entries = new[]
        {
            new ArchiveEntry { FullPath = "project", IsDirectory = true },
            new ArchiveEntry { FullPath = "project/a.txt", IsDirectory = false },
            new ArchiveEntry { FullPath = "project/sub/b.txt", IsDirectory = false }
        };
        var dest = ArchiveService.ResolveSmartExtractDirectory(@"C:\Downloads\project.zip", entries);
        Assert.Equal(@"C:\Downloads", dest);
    }

    [Fact]
    public void SmartExtract_MultipleRoots_CreatesArchiveSubfolder()
    {
        var entries = new[]
        {
            new ArchiveEntry { FullPath = "a.txt", IsDirectory = false },
            new ArchiveEntry { FullPath = "b.txt", IsDirectory = false }
        };
        var dest = ArchiveService.ResolveSmartExtractDirectory(@"C:\Downloads\docs.tar.gz", entries);
        Assert.Equal(@"C:\Downloads\docs", dest);
    }

    [Theory]
    [InlineData("backup.tar.gz", "backup")]
    [InlineData("archive.part1.rar", "archive")]
    [InlineData("bundle.7z.001", "bundle")]
    [InlineData("photos.zip", "photos")]
    public void GetCleanArchiveBaseName_StripsCompoundSuffixes(string input, string expected)
    {
        Assert.Equal(expected, ArchiveService.GetCleanArchiveBaseName(input));
    }

    [Fact]
    public async Task Compress_Encrypted7z_And_SplitVolumes_EndToEnd()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "FZipTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var srcDir = Path.Combine(tempDir, "src");
            Directory.CreateDirectory(srcDir);
            var payload = new byte[48 * 1024];
            new Random(42).NextBytes(payload);
            var file1 = Path.Combine(srcDir, "data.bin");
            var file2 = Path.Combine(srcDir, "메모.txt");
            await File.WriteAllBytesAsync(file1, payload);
            await File.WriteAllTextAsync(file2, "FZip split & encrypted test");

            var service = new ArchiveService();

            // 1. Encrypted 7z with header encryption
            var encArchive = Path.Combine(tempDir, "secret.7z");
            await service.CompressAsync([file1, file2], new CompressOptions
            {
                OutputPath = encArchive,
                Format = ArchiveFormat.SevenZip,
                CompressionLevel = 3,
                Password = "fzip-pass-123",
                EncryptHeaders = true
            });
            Assert.True(File.Exists(encArchive));

            // Listing without password should throw ArchivePasswordRequiredException
            await Assert.ThrowsAsync<ArchivePasswordRequiredException>(
                () => service.ListArchiveAsync(encArchive));

            // Listing & extracting with correct password succeeds
            var info = await service.ListArchiveAsync(encArchive, password: "fzip-pass-123");
            Assert.Equal(2, info.Entries.Count);

            // 2. Split 7z archive (-v20k on ~48KB uncompressible random data -> >= 2 volumes)
            var splitArchive = Path.Combine(tempDir, "split.7z");
            await service.CompressAsync([file1, file2], new CompressOptions
            {
                OutputPath = splitArchive,
                Format = ArchiveFormat.SevenZip,
                CompressionLevel = 1,
                SplitVolumeSize = "20k"
            });

            var vol1 = splitArchive + ".001";
            var vol2 = splitArchive + ".002";
            Assert.True(File.Exists(vol1), "First split volume should exist");
            Assert.True(File.Exists(vol2), "Second split volume should exist");

            var splitOut = Path.Combine(tempDir, "split_out");
            await service.ExtractAsync(vol1, ExtractMode.CustomDirectory, splitOut);
            Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(splitOut, "data.bin")));
            Assert.Equal("FZip split & encrypted test", await File.ReadAllTextAsync(Path.Combine(splitOut, "메모.txt")));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ConflictResolution_Overwrite_Skip_Rename_And_ApplyAll()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "FZipTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var srcDir = Path.Combine(tempDir, "src");
            Directory.CreateDirectory(srcDir);
            await File.WriteAllTextAsync(Path.Combine(srcDir, "a.txt"), "NEW-A");
            await File.WriteAllTextAsync(Path.Combine(srcDir, "b.txt"), "NEW-B");
            await File.WriteAllTextAsync(Path.Combine(srcDir, "c.txt"), "NEW-C");

            var service = new ArchiveService();
            var zipPath = Path.Combine(tempDir, "conflict.zip");
            await service.CompressAsync(
                [Path.Combine(srcDir, "a.txt"), Path.Combine(srcDir, "b.txt"), Path.Combine(srcDir, "c.txt")],
                new CompressOptions { OutputPath = zipPath, Format = ArchiveFormat.Zip });

            // Case 1: Rename + Overwrite + Skip individually
            var out1 = Path.Combine(tempDir, "out1");
            Directory.CreateDirectory(out1);
            await File.WriteAllTextAsync(Path.Combine(out1, "a.txt"), "OLD-A");
            await File.WriteAllTextAsync(Path.Combine(out1, "b.txt"), "OLD-B");
            await File.WriteAllTextAsync(Path.Combine(out1, "c.txt"), "OLD-C");

            await service.ExtractAsync(zipPath, ExtractMode.CustomDirectory, out1, onConflict: info =>
            {
                var action = Path.GetFileName(info.DestinationPath) switch
                {
                    "a.txt" => ConflictAction.Overwrite,
                    "b.txt" => ConflictAction.Skip,
                    _ => ConflictAction.Rename
                };
                return Task.FromResult(new ConflictDecision(action, ApplyToAll: false));
            });

            Assert.Equal("NEW-A", await File.ReadAllTextAsync(Path.Combine(out1, "a.txt")));
            Assert.Equal("OLD-B", await File.ReadAllTextAsync(Path.Combine(out1, "b.txt")));
            Assert.Equal("OLD-C", await File.ReadAllTextAsync(Path.Combine(out1, "c.txt")));
            Assert.Equal("NEW-C", await File.ReadAllTextAsync(Path.Combine(out1, "c (2).txt")));

            // Case 2: ApplyToAll = true invokes callback only once
            var out2 = Path.Combine(tempDir, "out2");
            Directory.CreateDirectory(out2);
            await File.WriteAllTextAsync(Path.Combine(out2, "a.txt"), "OLD-A");
            await File.WriteAllTextAsync(Path.Combine(out2, "b.txt"), "OLD-B");
            await File.WriteAllTextAsync(Path.Combine(out2, "c.txt"), "OLD-C");

            int callbackCount = 0;
            await service.ExtractAsync(zipPath, ExtractMode.CustomDirectory, out2, onConflict: _ =>
            {
                callbackCount++;
                return Task.FromResult(new ConflictDecision(ConflictAction.Skip, ApplyToAll: true));
            });

            Assert.Equal(1, callbackCount);
            Assert.Equal("OLD-A", await File.ReadAllTextAsync(Path.Combine(out2, "a.txt")));
            Assert.Equal("OLD-B", await File.ReadAllTextAsync(Path.Combine(out2, "b.txt")));
            Assert.Equal("OLD-C", await File.ReadAllTextAsync(Path.Combine(out2, "c.txt")));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SmartExtract_NormalizesDotSlashPrefixes()
    {
        var entries = new[]
        {
            new ArchiveEntry { FullPath = ".", IsDirectory = true },
            new ArchiveEntry { FullPath = "./a.txt", IsDirectory = false },
            new ArchiveEntry { FullPath = "./b.txt", IsDirectory = false }
        };
        var dest = ArchiveService.ResolveSmartExtractDirectory(@"C:\Downloads\linux_bundle.tar.gz", entries);
        Assert.Equal(@"C:\Downloads\linux_bundle", dest);
    }

    [Fact]
    public async Task TarGz_Compress_TwoStageList_And_SmartExtract_SingleAndMultiRoot()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "FZipTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var service = new ArchiveService();

            // 1. Multi-root .tar.gz -> Smart extract creates subfolder named after archive
            var multiSrc = Path.Combine(tempDir, "multi_src");
            Directory.CreateDirectory(multiSrc);
            var f1 = Path.Combine(multiSrc, "alpha.txt");
            var f2 = Path.Combine(multiSrc, "beta.txt");
            await File.WriteAllTextAsync(f1, "ALPHA");
            await File.WriteAllTextAsync(f2, "BETA");

            var multiOutDir = Path.Combine(tempDir, "multi_work");
            Directory.CreateDirectory(multiOutDir);
            var multiTarGz = Path.Combine(multiOutDir, "bundle.tar.gz");

            await service.CompressAsync([f1, f2], new CompressOptions
            {
                OutputPath = multiTarGz,
                Format = ArchiveFormat.TarGz,
                CompressionLevel = 5
            });
            Assert.True(File.Exists(multiTarGz));

            var multiInfo = await service.ListArchiveAsync(multiTarGz);
            Assert.Contains(multiInfo.Entries, e => e.Name == "alpha.txt");
            Assert.Contains(multiInfo.Entries, e => e.Name == "beta.txt");

            await service.ExtractAsync(multiTarGz, ExtractMode.Smart);
            Assert.Equal("ALPHA", await File.ReadAllTextAsync(Path.Combine(multiOutDir, "bundle", "alpha.txt")));
            Assert.Equal("BETA", await File.ReadAllTextAsync(Path.Combine(multiOutDir, "bundle", "beta.txt")));

            // 2. Single root folder .tar.gz -> Smart extract extracts that folder directly into parent (no double nesting)
            var singleSrc = Path.Combine(tempDir, "single_src");
            var rootFolder = Path.Combine(singleSrc, "my_project");
            Directory.CreateDirectory(rootFolder);
            await File.WriteAllTextAsync(Path.Combine(rootFolder, "readme.md"), "HELLO-TARGZ");

            var singleOutDir = Path.Combine(tempDir, "single_work");
            Directory.CreateDirectory(singleOutDir);
            var singleTarGz = Path.Combine(singleOutDir, "release.tar.gz");

            await service.CompressAsync([rootFolder], new CompressOptions
            {
                OutputPath = singleTarGz,
                Format = ArchiveFormat.TarGz,
                CompressionLevel = 5
            });

            await service.ExtractAsync(singleTarGz, ExtractMode.Smart);
            Assert.Equal("HELLO-TARGZ", await File.ReadAllTextAsync(Path.Combine(singleOutDir, "my_project", "readme.md")));
            Assert.False(Directory.Exists(Path.Combine(singleOutDir, "release")));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
