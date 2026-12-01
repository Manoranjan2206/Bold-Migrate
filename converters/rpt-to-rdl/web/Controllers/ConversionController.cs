using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace BoldReports.Convertor.CrystalReportToSSRS.Web.Controllers;

/// <summary>Takes the uploaded reports, starts their conversion and serves the results.</summary>
public sealed class ConversionController : Controller
{
    private readonly JobStore store;
    private readonly ConverterRunner runner;
    private readonly UploadOptions upload;
    private readonly IHostApplicationLifetime lifetime;

    /// <summary>Creates the controller.</summary>
    /// <param name="store">The job store.</param>
    /// <param name="runner">The converter runner.</param>
    /// <param name="upload">The upload caps.</param>
    /// <param name="lifetime">The host lifetime (stops a running conversion when the page shuts down).</param>
    public ConversionController(JobStore store, ConverterRunner runner, IOptions<UploadOptions> upload, IHostApplicationLifetime lifetime)
    {
        ArgumentNullException.ThrowIfNull(upload);
        this.store = store;
        this.runner = runner;
        this.upload = upload.Value;
        this.lifetime = lifetime;
    }

    /// <summary>
    /// Saves the uploaded <c>.rpt</c> files (form field <c>files</c>) in a new job and starts the conversion. Every name
    /// and size is checked before anything is written; one bad file rejects the whole request.
    /// </summary>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>202 with the job id, or 400 with the reason.</returns>
    [HttpPost("/convert")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Convert(CancellationToken cancellationToken)
    {
        if (!Request.HasFormContentType)
        {
            return BadRequest(new { error = "Choose one or more .rpt files." });
        }

        var form = await Request.ReadFormAsync(cancellationToken).ConfigureAwait(false);
        var files = form.Files.GetFiles("files");
        if (files.Count == 0)
        {
            return BadRequest(new { error = "Choose one or more .rpt files." });
        }

        var job = store.Prepare();
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var accepted = new List<(IFormFile File, string Target)>(files.Count);
        foreach (var file in files)
        {
            if (!UploadPath.TryResolve(file.FileName, job.InputFolder, out var target, out var reason))
            {
                return BadRequest(new { error = reason });
            }

            if (file.Length > upload.MaxFileBytes)
            {
                return BadRequest(new { error = $"'{file.FileName}' is larger than the {upload.MaxFileBytes / (1024 * 1024)} MB a file may have." });
            }

            if (!targets.Add(target))
            {
                return BadRequest(new { error = $"'{file.FileName}' is uploaded twice." });
            }

            accepted.Add((file, target));
        }

        store.Register(job);
        foreach (var (file, target) in accepted)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await using (stream.ConfigureAwait(false))
            {
                await file.CopyToAsync(stream, cancellationToken).ConfigureAwait(false);
            }
        }

        var stopping = lifetime.ApplicationStopping;
        _ = Task.Run(() => runner.RunAsync(job, stopping), CancellationToken.None);
        return Accepted(new { id = job.Id.ToString("D") });
    }

    /// <summary>The job's state, exit code, message, output lines and output files.</summary>
    /// <param name="id">The job id (a GUID).</param>
    /// <returns>The job as JSON, or 404.</returns>
    [HttpGet("/jobs/{id:guid}")]
    public IActionResult Status(Guid id)
    {
        if (!store.TryGet(id, out var job))
        {
            return NotFound();
        }

        return Json(new
        {
            id = job.Id.ToString("D"),
            state = job.State.ToString(),
            exitCode = job.ExitCode,
            message = job.Message,
            lines = job.GetLines(),
            files = job.HasEnded ? JobStore.OutputFiles(job) : [],
        });
    }

    /// <summary>A zip of the job's output folder, once the job has ended.</summary>
    /// <param name="id">The job id (a GUID).</param>
    /// <returns>The zip, 409 while the job runs, or 404.</returns>
    [HttpGet("/jobs/{id:guid}/download")]
    public IActionResult Download(Guid id)
    {
        if (!store.TryGet(id, out var job))
        {
            return NotFound();
        }

        if (!job.HasEnded)
        {
            return Conflict(new { error = "The conversion has not ended yet." });
        }

        return PhysicalFile(store.GetZip(job), "application/zip", "rpt-to-rdl-" + job.Id.ToString("N")[..8] + ".zip");
    }

    /// <summary>The <c>summary.html</c> the converter wrote.</summary>
    /// <param name="id">The job id (a GUID).</param>
    /// <returns>The summary, or 404.</returns>
    [HttpGet("/jobs/{id:guid}/summary")]
    public IActionResult Summary(Guid id)
    {
        if (!store.TryGet(id, out var job))
        {
            return NotFound();
        }

        var summary = Path.Combine(job.OutputFolder, "summary.html");
        return System.IO.File.Exists(summary) ? PhysicalFile(summary, "text/html; charset=utf-8") : NotFound();
    }
}
