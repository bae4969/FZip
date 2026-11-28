using FZip.Core.Update;
using Xunit;

namespace FZip.Tests;

public sealed class UpdateServiceTests
{
    [Theory]
    [InlineData("v1.0.0", 1, 0, 0)]
    [InlineData("v2.3.14", 2, 3, 14)]
    [InlineData("1.5.2-beta.1", 1, 5, 2)]
    [InlineData("V0.9.1+build42", 0, 9, 1)]
    public void ParseSemVer_ParsesTagsCleanly(string tag, int maj, int min, int pat)
    {
        var v = UpdateService.ParseSemVer(tag);
        Assert.Equal(new Version(maj, min, pat), v);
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
