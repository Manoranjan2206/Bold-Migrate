using System.Globalization;

namespace BoldReports.Convertor.CrystalReportToSSRS.Web.Tests;

/// <summary>
/// Writes a .cmd that plays the console converter: it records its arguments in <c>args.txt</c> beside the output
/// folder, writes <c>summary.html</c> and <c>a.rdl</c> into the output folder (its 3rd argument), prints two lines and
/// exits with the given code. It notes in <c>overlap.txt</c> beside itself when two runs overlapped.
/// </summary>
internal static class StandInConverter
{
    internal static string Write(string folder, int exitCode, int seconds = 0)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "converter.cmd");
        var lines = new[]
        {
            "@echo off",
            "if exist \"%~dp0running.flag\" echo overlap>>\"%~dp0overlap.txt\"",
            "echo running>\"%~dp0running.flag\"",
            ">\"%~3\\..\\args.txt\" echo %~1",
            ">>\"%~3\\..\\args.txt\" echo %~2",
            ">>\"%~3\\..\\args.txt\" echo %~3",
            ">\"%~3\\summary.html\" echo ^<html^>^<body^>summary^</body^>^</html^>",
            ">\"%~3\\a.rdl\" echo ^<Report/^>",
            "echo Converting reports",
            "echo stand-in error line 1>&2",
            seconds > 0 ? "ping -n " + (seconds + 1).ToString(CultureInfo.InvariantCulture) + " 127.0.0.1 >nul" : "rem no wait",
            "del \"%~dp0running.flag\"",
            "exit " + exitCode.ToString(CultureInfo.InvariantCulture),
        };
        File.WriteAllText(path, string.Join("\r\n", lines) + "\r\n");
        return path;
    }

    internal static string[] ReadArgs(ConversionJob job) =>
        File.ReadAllLines(Path.Combine(job.Folder, "args.txt")).Select(line => line.TrimEnd()).ToArray();
}
