using System.Text;
using BoldMigrate.Workers.Office;
using BoldMigrate.Workers.Protocol;
using PresentationToRDL;
using Syncfusion.Presentation;

namespace BoldMigrate.Workers.Ppt;

/// <summary>
/// Out-of-process PowerPoint (.ppt/.pptx) to RDL 2016 converter worker.
/// Runs the conversion core vendored in <c>converters/ppt-to-rdl</c> against its own Syncfusion
/// Presentation assembly set, isolated from the Word worker's different Syncfusion version.
/// </summary>
internal static class Program
{
    internal const string WorkerName = "BoldMigrate PowerPoint converter";

    private static readonly string[] SupportedExtensions = { ".pptx", ".ppt", ".pptm" };

    private static int Main(string[] args) =>
        OfficeWorkerShell.Run(args ?? Array.Empty<string>(), WorkerName, SupportedExtensions, Convert);

    private static void Convert(OfficeWorkerRequest request, OfficeWorkerContext context)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        using var presentation = (Presentation)Presentation.Open(request.InputPath);

        context.Phase("Inspecting slide constructs", Path.GetFileName(request.InputPath), 25);
        try
        {
            PptFidelityInspector.Inspect(presentation, context);
        }
        catch (Exception ex)
        {
            // A failed inspection must never block the conversion itself; record it instead.
            context.Log("Warning", "Fidelity inspection skipped: " + ex.Message);
        }

        context.Phase("Converting presentation to RDL 2016", null, 55);

        var converter = new PresentationToRdlConverter();
        using var rdlStream = converter.Convert(
            presentation,
            Path.GetFileNameWithoutExtension(request.InputPath),
            request.DataProvider ?? string.Empty,
            request.ConnectionString ?? string.Empty,
            request.CsvFilePath ?? string.Empty,
            request.IsDataSourcePresent);

        if (rdlStream == null || rdlStream.Length == 0)
        {
            throw new InvalidOperationException(
                "The PowerPoint converter returned no RDL definition. The presentation may be password protected or use an unsupported layout.");
        }

        var outputPath = Path.Combine(request.OutputRoot, request.OutputFileName);
        context.Phase("Writing RDL output", request.OutputFileName, 85);

        rdlStream.Position = 0;
        using (var file = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            rdlStream.CopyTo(file);
        }

        context.AddOutput(request.OutputFileName);
        context.Phase("Conversion complete", null, 100);
    }
}
