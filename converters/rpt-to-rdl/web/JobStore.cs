using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using Microsoft.Extensions.Options;

namespace BoldReports.Convertor.CrystalReportToSSRS.Web;

/// <summary>Creates and finds conversion jobs; their folders live under a jobs root outside the web root.</summary>
public sealed class JobStore
{
    private readonly ConcurrentDictionary<Guid, ConversionJob> jobs = new();
    private readonly object zipGate = new();

    /// <summary>Creates the store with the configured jobs root.</summary>
    /// <param name="options">The jobs options.</param>
    public JobStore(IOptions<JobsOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var configured = options.Value.Root;
        Root = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RptToRdlWeb", "jobs")
            : Path.GetFullPath(configured);
    }

    /// <summary>The jobs root.</summary>
    public string Root { get; }

    /// <summary>Creates a queued job with empty <c>input</c> and <c>output</c> folders.</summary>
    /// <returns>The new job.</returns>
    public ConversionJob Create()
    {
        var job = Prepare();
        Register(job);
        return job;
    }

    /// <summary>Gives a new job its id and folder paths without creating anything on disk.</summary>
    /// <returns>The job, not yet known to the store.</returns>
    public ConversionJob Prepare()
    {
        var id = Guid.NewGuid();
        return new ConversionJob(id, Path.Combine(Root, id.ToString("D")));
    }

    /// <summary>Creates the job's <c>input</c> and <c>output</c> folders and makes the job known.</summary>
    /// <param name="job">A job from <see cref="Prepare"/>.</param>
    public void Register(ConversionJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        Directory.CreateDirectory(job.InputFolder);
        Directory.CreateDirectory(job.OutputFolder);
        jobs[job.Id] = job;
    }

    /// <summary>Finds a job; an id that is not a GUID is never turned into a path.</summary>
    /// <param name="id">The id from the request.</param>
    /// <param name="job">The job when found.</param>
    /// <returns><see langword="true"/> when the job is known.</returns>
    public bool TryGet(string? id, [NotNullWhen(true)] out ConversionJob? job)
    {
        job = null;
        return Guid.TryParse(id, out var guid) && TryGet(guid, out job);
    }

    /// <summary>Finds a job by its id.</summary>
    /// <param name="id">The job id.</param>
    /// <param name="job">The job when found.</param>
    /// <returns><see langword="true"/> when the job is known.</returns>
    public bool TryGet(Guid id, [NotNullWhen(true)] out ConversionJob? job)
    {
        foreach (var candidate in jobs.Values)
        {
            if (candidate.Id == id)
            {
                job = candidate;
                return true;
            }
        }

        job = null;
        return false;
    }

    /// <summary>The files the converter wrote, relative to the job's output folder.</summary>
    /// <param name="job">The job.</param>
    /// <returns>The relative paths, sorted.</returns>
    public static IReadOnlyList<string> OutputFiles(ConversionJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (!Directory.Exists(job.OutputFolder))
        {
            return [];
        }

        return Directory.EnumerateFiles(job.OutputFolder, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(job.OutputFolder, file))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Zips the job's output folder into the job folder (once) and returns the zip's path.</summary>
    /// <param name="job">An ended job.</param>
    /// <returns>The zip's full path.</returns>
    public string GetZip(ConversionJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var zip = Path.Combine(job.Folder, "output.zip");
        lock (zipGate)
        {
            if (!File.Exists(zip))
            {
                ZipFile.CreateFromDirectory(job.OutputFolder, zip);
            }
        }

        return zip;
    }
}
