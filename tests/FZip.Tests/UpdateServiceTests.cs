using FZip.Core.Update;
using Xunit;

namespace FZip.Tests;

public sealed class UpdateServiceTests
{
    [Theory]
    [InlineData("v1.0.0", 1, 0, 0)]
    [InlineData("v2.3.14", 2, 3, 14)]
    [InlineData("v2026.11.29-a1b2c3d", 2026, 11, 29)]
    [InlineData("1.5.2-beta.1", 1, 5, 2)]
    [InlineData("V0.9.1+build42", 0, 9, 1)]
    public void ParseSemVer_ParsesTagsCleanly(string tag, int maj, int min, int pat)
    {
        var v = UpdateService.ParseSemVer(tag);
        Assert.Equal(new Version(maj, min, pat), v);
    }

    [Fact]
    public void EvaluateUpdateAvailable_HandlesDateTagsAndShaMatch()
    {
        const string hashA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string hashB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

        // Exact SHA match is always up-to-date
        Assert.False(UpdateService.EvaluateUpdateAvailable(new Version(2026, 11, 29), new Version(2026, 11, 29), hashA, hashA));
        // Same date tag, different SHA -> update available
        Assert.True(UpdateService.EvaluateUpdateAvailable(new Version(2026, 11, 29), new Version(2026, 11, 29), hashA, hashB));
        // Old SemVer v1.0.7 -> date tag v2026.11.29 -> update available
        Assert.True(UpdateService.EvaluateUpdateAvailable(new Version(1, 0, 7), new Version(2026, 11, 29), hashA, hashB));
        // Newer local date -> no downgrade
        Assert.False(UpdateService.EvaluateUpdateAvailable(new Version(2026, 11, 30), new Version(2026, 11, 29), hashA, hashB));
    }

    [Fact]
    public void IsNewerVersion_ComparesCorrectly()
    {
        Assert.True(UpdateService.IsNewerVersion(new Version(1, 0, 0), new Version(1, 0, 1)));
        Assert.True(UpdateService.IsNewerVersion(new Version(1, 0, 9), new Version(1, 1, 0)));
        Assert.False(UpdateService.IsNewerVersion(new Version(1, 0, 0), new Version(1, 0, 0)));
        Assert.False(UpdateService.IsNewerVersion(new Version(1, 2, 0), new Version(1, 1, 9)));
    }

    [Fact]
    public void ParseSha256ForFile_ExtractsMatchingChecksum()
    {
        const string sample = """
            0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  FZip.exe
            aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  other.zip
            """;
        var hash = UpdateService.ParseSha256ForFile(sample, "FZip.exe");
        Assert.Equal("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", hash);
        Assert.Null(UpdateService.ParseSha256ForFile(sample, "missing.exe"));
    }
}
