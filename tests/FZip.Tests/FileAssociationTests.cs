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

    [Fact]
    public void EvaluateExtensionStatus_DetectsUserChoiceLatestLockByOtherApp()
    {
        var status = FileAssociationService.EvaluateExtensionStatus(
            ".zip",
            isRegisteredByFZip: true,
            userChoiceLatestProgId: "Bandizip.zip",
            userChoiceProgId: "Bandizip.zip",
            hkcuClassDefaultProgId: "FZip.Archive.zip");

        Assert.Equal(".zip", status.Extension);
        Assert.True(status.IsRegisteredByFZip);
        Assert.False(status.IsEffectiveDefaultFZip);
        Assert.True(status.IsLockedByOtherApp);
        Assert.Equal("Bandizip.zip", status.EffectiveProgId);
    }

    [Fact]
    public void EvaluateExtensionStatus_DetectsFZipDefaultViaUserChoiceLatest()
    {
        var status = FileAssociationService.EvaluateExtensionStatus(
            "ISO",
            isRegisteredByFZip: true,
            userChoiceLatestProgId: "FZip.Archive.iso",
            userChoiceProgId: null,
            hkcuClassDefaultProgId: "FZip.Archive.iso");

        Assert.Equal(".iso", status.Extension);
        Assert.True(status.IsEffectiveDefaultFZip);
        Assert.False(status.IsLockedByOtherApp);
        Assert.Equal("FZip.Archive.iso", status.EffectiveProgId);
    }

    [Fact]
    public void EvaluateExtensionStatus_FallsBackToHkcuClassWhenNoUserChoice()
    {
        var status = FileAssociationService.EvaluateExtensionStatus(
            ".cbz",
            isRegisteredByFZip: true,
            userChoiceLatestProgId: null,
            userChoiceProgId: null,
            hkcuClassDefaultProgId: "FZip.Archive.cbz");

        Assert.True(status.IsEffectiveDefaultFZip);
        Assert.False(status.IsLockedByOtherApp);
        Assert.Equal("FZip.Archive.cbz", status.EffectiveProgId);
    }

    [Fact]
    public void EvaluateExtensionStatus_UnassignedWhenAllNull()
    {
        var status = FileAssociationService.EvaluateExtensionStatus(
            ".7z",
            isRegisteredByFZip: false,
            userChoiceLatestProgId: null,
            userChoiceProgId: null,
            hkcuClassDefaultProgId: null);

        Assert.False(status.IsRegisteredByFZip);
        Assert.False(status.IsEffectiveDefaultFZip);
        Assert.False(status.IsLockedByOtherApp);
        Assert.Null(status.EffectiveProgId);
    }

    [Theory]
    [InlineData("FZip.Archive.zip", true, "FZip")]
    [InlineData("Bandizip.zip", true, "Bandizip")]
    [InlineData("CompressedFolder", true, "Windows 탐색기")]
    [InlineData("CompressedFolder", false, "Windows Explorer")]
    [InlineData("7-Zip.7z", true, "7-Zip")]
    [InlineData(null, true, "미연결")]
    [InlineData(null, false, "Unassigned")]
    public void FormatProgIdDisplayName_ReturnsFriendlyName(string? progId, bool ko, string expected)
    {
        Assert.Equal(expected, FileAssociationService.FormatProgIdDisplayName(progId, ko));
    }
}
