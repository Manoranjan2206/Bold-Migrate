using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BoldReports.Convertor.CrystalReportToSSRS.Web.Tests;

public sealed class ConverterRunnerTests : IDisposable
{
    private readonly TempFolder temp = new();
    private readonly JobStore store;

    public ConverterRunnerTests()
    {
        store = new JobStore(Options.Create(new JobsOptions { Root = Path.Combine(temp.Path, "jobs") }));
    }

    public void Dispose() => temp.Dispose();

    private ConverterRunner NewRunner(string executable) =>
        new(Options.Create(new ConverterOptions { ExecutablePath = executable }), new Environment(temp.Path), NullLogger<ConverterRunner>.Instance);

    [Fact]
    public async Task The_converter_gets_exactly_input_out_output()
    {
        using var runner = NewRunner(StandInConverter.Write(Path.Combine(temp.Path, "tool"), 0));
        var job = store.Create();

        await runner.RunAsync(job);

        Assert.Equal(new[] { job.InputFolder, "--out", job.OutputFolder }, StandInConverter.ReadArgs(job));
    }

    [Fact]
    public async Task Standard_output_and_error_lines_are_captured()
    {
        using var runner = NewRunner(StandInConverter.Write(Path.Combine(temp.Path, "tool"), 0));
        var job = store.Create();

        await runner.RunAsync(job);

        var lines = job.GetLines().Select(line => line.TrimEnd()).ToArray();
        Assert.Contains("Converting reports", lines);
        Assert.Contains("stand-in error line", lines);
    }

    [Theory]
    [InlineData(0, JobState.Finished)]
    [InlineData(2, JobState.Finished)]
    [InlineData(1, JobState.Failed)]
    [InlineData(3, JobState.Failed)]
    public async Task The_exit_code_decides_the_state(int exitCode, JobState expected)
    {
        using var runner = NewRunner(StandInConverter.Write(Path.Combine(temp.Path, "tool"), exitCode));
        var job = store.Create();

        await runner.RunAsync(job);

        Assert.Equal(expected, job.State);
        Assert.Equal(exitCode, job.ExitCode);
        Assert.NotNull(job.Started);
        Assert.NotNull(job.Ended);
        Assert.Contains("summary.html", JobStore.OutputFiles(job));
    }

    [Fact]
    public async Task A_missing_converter_fails_the_job_naming_build_source()
    {
        var missing = Path.Combine(temp.Path, "nowhere", "CrystalReportToSSRSConverter.exe");
        using var runner = NewRunner(missing);
        var job = store.Create();

        await runner.RunAsync(job);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Null(job.ExitCode);
        Assert.Contains("build-source.bat", job.Message, StringComparison.Ordinal);
        Assert.Contains(missing, job.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_relative_path_is_resolved_against_the_content_root()
    {
        using var runner = NewRunner(Path.Combine("..", "console", "bin", "Release", "CrystalReportToSSRSConverter.exe"));

        Assert.Equal(Path.GetFullPath(Path.Combine(temp.Path, "..", "console", "bin", "Release", "CrystalReportToSSRSConverter.exe")), runner.ExecutablePath);
    }

    [Fact]
    public async Task Two_jobs_never_run_at_the_same_time()
    {
        var tool = Path.Combine(temp.Path, "tool");
        using var runner = NewRunner(StandInConverter.Write(tool, 0, seconds: 1));
        var first = store.Create();
        var second = store.Create();

        await Task.WhenAll(Task.Run(() => runner.RunAsync(first)), Task.Run(() => runner.RunAsync(second)));

        Assert.Equal(JobState.Finished, first.State);
        Assert.Equal(JobState.Finished, second.State);
        Assert.False(File.Exists(Path.Combine(tool, "overlap.txt")), "the two conversions overlapped");
        var (earlier, later) = first.Started <= second.Started ? (first, second) : (second, first);
        Assert.True(later.Started >= earlier.Ended, "the second conversion started before the first ended");
    }

    private sealed class Environment : IHostEnvironment
    {
        public Environment(string contentRoot)
        {
            ContentRootPath = contentRoot;
            ContentRootFileProvider = new NullFileProvider();
        }

        public string EnvironmentName { get; set; } = "Test";

        public string ApplicationName { get; set; } = "RptToRdl.Web";

        public string ContentRootPath { get; set; }

        public IFileProvider ContentRootFileProvider { get; set; }
    }
}
