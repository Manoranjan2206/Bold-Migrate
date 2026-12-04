using System.IO.Compression;
using System.Text;
using BoldMigrate.Core;
using BoldMigrate.Core.Common;
using BoldMigrate.Core.Enums;
using Xunit;

namespace BoldMigrate.Core.Tests;

/// <summary>
/// Covers the Core-layer surface added for the Word and PowerPoint converters: the magic-number
/// sniffer that rejects non-Office uploads before they reach a worker, the source-kind helpers the
/// API and SPA branch on, and the OFC-* error catalogue entries.
/// </summary>
public class OfficeSourceTests
{
    private static byte[] BuildOoxmlPackage(string partPrefix)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var ct = new StreamWriter(zip.CreateEntry("[Content_Types].xml").Open(), Encoding.UTF8))
            {
                ct.Write("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\" />");
            }
            using var part = new StreamWriter(zip.CreateEntry($"{partPrefix}/document-part.xml").Open(), Encoding.UTF8);
            part.Write("<root />");
        }
        return ms.ToArray();
    }

    [Fact]
    public void LooksLikeOfficeDocument_AcceptsRealOoxmlPackages()
    {
        Assert.True(OfficeDocumentValidator.LooksLikeOfficeDocument(BuildOoxmlPackage("word"), ".docx"));
        Assert.True(OfficeDocumentValidator.LooksLikeOfficeDocument(BuildOoxmlPackage("word"), ".docm"));
        Assert.True(OfficeDocumentValidator.LooksLikeOfficeDocument(BuildOoxmlPackage("ppt"), ".pptx"));
        Assert.True(OfficeDocumentValidator.LooksLikeOfficeDocument(BuildOoxmlPackage("ppt"), ".pptm"));
    }

    [Fact]
    public void LooksLikeOfficeDocument_RejectsWrongPackageKindForExtension()
    {
        // A PowerPoint package renamed to .docx must not reach the Word worker, and vice versa.
        Assert.False(OfficeDocumentValidator.LooksLikeOfficeDocument(BuildOoxmlPackage("ppt"), ".docx"));
        Assert.False(OfficeDocumentValidator.LooksLikeOfficeDocument(BuildOoxmlPackage("word"), ".pptx"));
    }

    [Fact]
    public void LooksLikeOfficeDocument_RejectsNonOfficePayloads()
    {
        Assert.False(OfficeDocumentValidator.LooksLikeOfficeDocument(Encoding.UTF8.GetBytes("not an office file"), ".docx"));
        Assert.False(OfficeDocumentValidator.LooksLikeOfficeDocument([], ".pptx"));
        Assert.False(OfficeDocumentValidator.LooksLikeOfficeDocument([0x50, 0x4B], ".docx"));

        // A plain ZIP with no [Content_Types].xml is not an OOXML package.
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entry = new StreamWriter(zip.CreateEntry("readme.txt").Open(), Encoding.UTF8);
            entry.Write("hello");
        }
        Assert.False(OfficeDocumentValidator.LooksLikeOfficeDocument(ms.ToArray(), ".docx"));
    }

    [Fact]
    public void LooksLikeOfficeDocument_AcceptsLegacyBinaryAndRtf()
    {
        // Compound File Binary header used by .doc / .ppt.
        var cfb = new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0x00, 0x00 };
        Assert.True(OfficeDocumentValidator.LooksLikeOfficeDocument(cfb, ".doc"));
        Assert.True(OfficeDocumentValidator.LooksLikeOfficeDocument(cfb, ".ppt"));
        Assert.False(OfficeDocumentValidator.LooksLikeOfficeDocument(cfb, ".docx"));

        Assert.True(OfficeDocumentValidator.LooksLikeOfficeDocument(Encoding.ASCII.GetBytes(@"{\rtf1\ansi Hello}"), ".rtf"));
        Assert.False(OfficeDocumentValidator.LooksLikeOfficeDocument(Encoding.ASCII.GetBytes("Hello"), ".rtf"));
    }

    [Theory]
    [InlineData(SourceKind.CrystalFolder, true, false)]
    [InlineData(SourceKind.CrystalUpload, true, false)]
    [InlineData(SourceKind.WordUpload, false, true)]
    [InlineData(SourceKind.PowerPointUpload, false, true)]
    [InlineData(SourceKind.SsrsRest, false, false)]
    [InlineData(SourceKind.LocalRdlFolder, false, false)]
    public void SourceKindExtensions_ClassifyCrystalOfficeAndConverted(SourceKind kind, bool crystal, bool office)
    {
        Assert.Equal(crystal, kind.IsCrystal());
        Assert.Equal(office, kind.IsOffice());
        Assert.Equal(crystal || office, kind.IsConverted());
    }

    [Fact]
    public void OfficeSourceKindsAndFormats_HaveDistinctStableValues()
    {
        Assert.Equal(5, (int)SourceKind.PowerPointUpload);
        Assert.Equal(6, (int)SourceKind.WordUpload);
        Assert.Equal(7, (int)SourceItemFormat.Pptx);
        Assert.Equal(8, (int)SourceItemFormat.Docx);

        Assert.Equal(SourceKind.WordUpload, Enum.Parse<SourceKind>("WordUpload"));
        Assert.Equal(SourceKind.PowerPointUpload, Enum.Parse<SourceKind>("PowerPointUpload"));
    }

    [Fact]
    public void ErrorCatalogue_OfficeCodes_AreDefinedAndNotReusedByOtherFamilies()
    {
        var officeCodes = new[]
        {
            ErrorCatalogue.Ofc001, ErrorCatalogue.Ofc002, ErrorCatalogue.Ofc003, ErrorCatalogue.Ofc004
        };

        foreach (var code in officeCodes)
        {
            Assert.StartsWith("OFC-", code, StringComparison.Ordinal);
            var def = ErrorCatalogue.GetDefinition(code);
            Assert.NotNull(def);
            Assert.False(string.IsNullOrWhiteSpace(def!.MessageTemplate));
            Assert.False(string.IsNullOrWhiteSpace(def.Category));
            Assert.False(string.IsNullOrWhiteSpace(def.RaisedWhen));
        }

        Assert.Equal(officeCodes.Length, officeCodes.Distinct(StringComparer.Ordinal).Count());

        // OFC codes must not collide with the Crystal family.
        var crystalCodes = new[] { ErrorCatalogue.Cry001, ErrorCatalogue.Cry002, ErrorCatalogue.Cry003, ErrorCatalogue.Cry004 };
        Assert.Empty(officeCodes.Intersect(crystalCodes, StringComparer.Ordinal));
    }

    [Fact]
    public void ErrorCatalogue_Ofc001_SubstitutesFileName()
    {
        var message = ErrorCatalogue.FormatMessage(
            ErrorCatalogue.Ofc001,
            new Dictionary<string, string> { ["fileName"] = "Quarterly.docx" });

        Assert.Contains("Quarterly.docx", message, StringComparison.Ordinal);
    }
}
