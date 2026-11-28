using FZip.Core.Integration;
using Xunit;

namespace FZip.Tests;

public sealed class FileAssociationTests
{
    [Theory]
    [InlineData(".zip", "FZip.Archive.zip", "FZip ZIP Archive")]
    [InlineData(".7z", "FZip.Archive.7z", "FZip 7Z Archive")]
    [InlineData("rar", "FZip.Archive.rar", "FZip RAR Archive")]
    [InlineData(".tar", "FZip.Archive.tar", "FZip TAR Archive")]
    public void PerExtension_ProgId_And_FriendlyName_AreDistinct(string ext, string expectedProgId, string expectedName)
    {
        Assert.Equal(expectedProgId, FileAssociationService.GetProgIdForExtension(ext));
        Assert.Equal(expectedName, FileAssociationService.GetFriendlyTypeName(ext));
    }

    [Fact]
    public void EveryDefaultExtension_HasMatchingIcoAsset()
    {
        var probe = AppContext.BaseDirectory;
        string? repoRoot = null;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(probe); i++)
        {
            if (Directory.Exists(Path.Combine(probe, "assets", "icons", "ext")))
            {
                repoRoot = probe;
                break;
            }
            probe = Path.GetDirectoryName(probe);
        }

        Assert.NotNull(repoRoot);
        foreach (var ext in FileAssociationService.DefaultExtensions)
        {
            var ico = Path.Combine(repoRoot!, "assets", "icons", "ext", ext.TrimStart('.') + ".ico");
            Assert.True(File.Exists(ico), $"Missing icon file for {ext}: {ico}");
        }
    }
}
