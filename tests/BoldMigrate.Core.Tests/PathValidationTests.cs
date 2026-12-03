using BoldMigrate.Core.Common;
using Xunit;

namespace BoldMigrate.Core.Tests;

public class PathValidationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "BoldMigrate_PathVal_" + Guid.NewGuid().ToString("N"));

    public PathValidationTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, true);
        }
        catch { }
    }

    [Fact]
    public void LocalFolderGuard_AllowsValidFolderInsideAllowedRoots()
    {
        var sub = Path.Combine(_root, "Crystal");
        Directory.CreateDirectory(sub);

        var resolved = LocalFolderGuard.ValidateFolderPath(sub, [_root]);
        Assert.Equal(Path.GetFullPath(sub), resolved);

        var rootResolved = LocalFolderGuard.ValidateFolderPath(_root + Path.DirectorySeparatorChar, [_root]);
        Assert.Equal(Path.GetFullPath(_root), rootResolved);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void LocalFolderGuard_RejectsEmptyPaths(string badPath)
    {
        Assert.Throws<ArgumentException>(() => LocalFolderGuard.ValidateFolderPath(badPath, null));
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData(@"C:\Reports\..\Secret")]
    [InlineData(@"..\Reports")]
    public void LocalFolderGuard_RejectsTraversal(string badPath)
    {
        Assert.Throws<InvalidOperationException>(() => LocalFolderGuard.ValidateFolderPath(badPath, null));
    }

    [Theory]
    [InlineData(@"\\fileserver\share\reports")]
    [InlineData(@"//fileserver/share/reports")]
    [InlineData(@"\\?\C:\Reports")]
    [InlineData(@"\\.\C:\Reports")]
    public void LocalFolderGuard_RejectsUncAndDevicePaths(string badPath)
    {
        Assert.Throws<UnauthorizedAccessException>(() => LocalFolderGuard.ValidateFolderPath(badPath, null));
    }

    [Fact]
    public void LocalFolderGuard_RejectsSiblingPrefixSpoofOutsideAllowedRoots()
    {
        var siblingPrefix = _root + "_Evil";
        Assert.Throws<UnauthorizedAccessException>(() => LocalFolderGuard.ValidateFolderPath(siblingPrefix, [_root]));
    }

    [Theory]
    [InlineData("Invoice.rpt")]
    [InlineData("Finance/Q1/Invoice.rpt")]
    [InlineData(@"Finance\Q1\Invoice.RPT")]
    public void UploadPathValidator_AcceptsSafeRelativePathsWithAllowedExtension(string raw)
    {
        var ok = UploadPathValidator.TryResolve(raw, _root, [".rpt"], out var targetPath, out var err);
        Assert.True(ok, err);
        Assert.Null(err);
        Assert.StartsWith(Path.GetFullPath(_root) + Path.DirectorySeparatorChar, targetPath, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("/etc/passwd.rpt")]
    [InlineData(@"\Windows\win.rpt")]
    [InlineData(@"C:\temp\evil.rpt")]
    [InlineData(@"\\server\share\evil.rpt")]
    [InlineData("C:evil.rpt")]
    [InlineData("Invoice.rpt:hiddenStream")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("Finance/../Invoice.rpt")]
    [InlineData("Finance/./Invoice.rpt")]
    [InlineData("Invoice..rpt")]
    [InlineData("Invoice.rpt.")]
    [InlineData("Invoice.rpt ")]
    [InlineData("Finance /Invoice.rpt")]
    [InlineData("Finance./Invoice.rpt")]
    [InlineData("bad*name.rpt")]
    [InlineData("bad?name.rpt")]
    [InlineData("bad<name>.rpt")]
    [InlineData("CON.rpt")]
    [InlineData("prn.rpt")]
    [InlineData("AUX.rpt")]
    [InlineData("nul.rpt")]
    [InlineData("COM1.rpt")]
    [InlineData("LPT9.rpt")]
    [InlineData("Finance/CON/Invoice.rpt")]
    [InlineData("payload.exe")]
    [InlineData("noextension")]
    [InlineData("Finance/")]
    [InlineData("")]
    public void UploadPathValidator_RejectsUnsafeOrDisallowedPaths(string raw)
    {
        var ok = UploadPathValidator.TryResolve(raw, _root, [".rpt"], out var targetPath, out var err);
        Assert.False(ok);
        Assert.Equal(string.Empty, targetPath);
        Assert.False(string.IsNullOrWhiteSpace(err));
    }
}
