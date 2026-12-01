namespace BoldReports.Convertor.CrystalReportToSSRS.Web.Tests;

public class UploadPathTests
{
    private static readonly string Input = Path.Combine(Path.GetTempPath(), "RptToRdlWebTests", "job", "input");

    [Fact]
    public void A_plain_report_name_is_resolved_inside_the_input_folder()
    {
        Assert.True(UploadPath.TryResolve("Monthly.rpt", Input, out var path, out _));
        Assert.Equal(Path.Combine(Input, "Monthly.rpt"), path);
    }

    [Theory]
    [InlineData("Sales/Monthly.rpt")]
    [InlineData("Sales\\Monthly.rpt")]
    public void A_folder_upload_keeps_its_subfolder(string name)
    {
        Assert.True(UploadPath.TryResolve(name, Input, out var path, out _));
        Assert.Equal(Path.Combine(Input, "Sales", "Monthly.rpt"), path);
    }

    [Fact]
    public void An_upper_case_extension_is_accepted()
    {
        Assert.True(UploadPath.TryResolve("REPORT.RPT", Input, out var path, out _));
        Assert.Equal(Path.Combine(Input, "REPORT.RPT"), path);
    }

    [Theory]
    [InlineData("../../evil.rpt")]
    [InlineData("..\\evil.rpt")]
    [InlineData("Sales/../../evil.rpt")]
    [InlineData("./a.rpt")]
    [InlineData("Sales//a.rpt")]
    public void A_dot_segment_or_empty_segment_is_rejected(string name)
    {
        Assert.False(UploadPath.TryResolve(name, Input, out var path, out var reason));
        Assert.Null(path);
        Assert.False(string.IsNullOrEmpty(reason));
    }

    [Theory]
    [InlineData("C:\\x.rpt")]
    [InlineData("\\\\server\\share\\x.rpt")]
    [InlineData("/x.rpt")]
    [InlineData("\\x.rpt")]
    public void A_rooted_path_is_rejected(string name)
    {
        Assert.False(UploadPath.TryResolve(name, Input, out _, out _));
    }

    [Theory]
    [InlineData("C:x.rpt")]
    [InlineData("Sales/D:x.rpt")]
    [InlineData("x.rpt:stream.rpt")]
    public void A_drive_letter_or_colon_is_rejected(string name)
    {
        Assert.False(UploadPath.TryResolve(name, Input, out _, out _));
    }

    [Theory]
    [InlineData("a<b.rpt")]
    [InlineData("a|b.rpt")]
    [InlineData("a\"b.rpt")]
    [InlineData("a?b.rpt")]
    [InlineData("a*b.rpt")]
    [InlineData("a\0b.rpt")]
    public void Characters_invalid_in_a_file_name_are_rejected(string name)
    {
        Assert.False(UploadPath.TryResolve(name, Input, out _, out _));
    }

    [Theory]
    [InlineData("notes.txt")]
    [InlineData("report.rpt.exe")]
    [InlineData("report")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void A_name_that_is_not_a_report_is_rejected(string? name)
    {
        Assert.False(UploadPath.TryResolve(name, Input, out _, out _));
    }
}
