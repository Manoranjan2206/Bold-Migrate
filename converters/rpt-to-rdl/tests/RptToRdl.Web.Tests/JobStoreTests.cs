using Microsoft.Extensions.Options;

namespace BoldReports.Convertor.CrystalReportToSSRS.Web.Tests;

public sealed class JobStoreTests : IDisposable
{
    private readonly TempFolder temp = new();

    private JobStore NewStore() => new(Options.Create(new JobsOptions { Root = temp.Path }));

    public void Dispose() => temp.Dispose();

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("..")]
    [InlineData("../../Windows")]
    [InlineData("")]
    [InlineData(null)]
    public void An_id_that_is_not_a_guid_is_not_found(string? id)
    {
        var store = NewStore();
        store.Create();

        Assert.False(store.TryGet(id, out var job));
        Assert.Null(job);
    }

    [Fact]
    public void An_unknown_guid_is_not_found()
    {
        Assert.False(NewStore().TryGet(Guid.NewGuid().ToString(), out _));
    }

    [Fact]
    public void Create_makes_the_input_and_output_folders_under_the_root()
    {
        var store = NewStore();
        var job = store.Create();

        Assert.True(Directory.Exists(job.InputFolder));
        Assert.True(Directory.Exists(job.OutputFolder));
        Assert.Equal(Path.Combine(temp.Path, job.Id.ToString("D")), job.Folder);
        Assert.Equal(JobState.Queued, job.State);
        Assert.True(store.TryGet(job.Id.ToString(), out var found));
        Assert.Same(job, found);
    }

    [Fact]
    public void An_empty_root_means_the_local_application_data_folder()
    {
        var store = new JobStore(Options.Create(new JobsOptions()));

        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RptToRdlWeb", "jobs");
        Assert.Equal(expected, store.Root);
    }

    [Fact]
    public void Output_files_are_listed_relative_to_the_output_folder()
    {
        var job = NewStore().Create();
        Directory.CreateDirectory(Path.Combine(job.OutputFolder, "Sales"));
        Directory.CreateDirectory(Path.Combine(job.OutputFolder, "needs-review", "Sales"));
        File.WriteAllText(Path.Combine(job.OutputFolder, "summary.html"), "<html></html>");
        File.WriteAllText(Path.Combine(job.OutputFolder, "Sales", "Monthly.rdl"), "<Report/>");
        File.WriteAllText(Path.Combine(job.OutputFolder, "needs-review", "Sales", "Weekly.rdl"), "<Report/>");

        var files = JobStore.OutputFiles(job);

        Assert.Equal(
            new[] { Path.Combine("needs-review", "Sales", "Weekly.rdl"), Path.Combine("Sales", "Monthly.rdl"), "summary.html" },
            files);
    }
}
