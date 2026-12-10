using System.Text;
using BoldMigrate.Workers.Office;
using BoldMigrate.Workers.Protocol;
using PresentationToRDL;
using Syncfusion.Presentation;

namespace BoldMigrate.Workers.Ppt;

/// <summary>
/// PowerPoint (.ppt/.pptx/.pptm) to RDL 2016 converter plugin loaded inside an isolated
/// <c>AssemblyLoadContext</c> so its Syncfusion 28.2.3 packages and BoldReports.WPF 5.x assemblies
/// stay isolated from the host's BoldReports 15.x runtime and Word's Syncfusion 16.x binaries.
/// </summary>
public sealed class PptConverterPlugin : IOfficeConverterPlugin
{
    internal const string WorkerName = "BoldMigrate PowerPoint converter";

    private static readonly string[] SupportedExtensions = { ".pptx", ".ppt", ".pptm" };

    public OfficeWorkerResultDto Execute(OfficeWorkerRequest request, Action<OfficeWorkerEvent>? onEvent = null) =>
        OfficeWorkerShell.Execute(request, WorkerName, SupportedExtensions, Convert, onEvent);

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

        try
        {
            if (presentation.Slides.Count > 0)
            {
                presentation.PresentationRenderer ??= new Syncfusion.PresentationRenderer.PresentationRenderer();
                using var imgStream = presentation.Slides[0].ConvertToImage(Syncfusion.Presentation.ExportImageFormat.Png);
                if (imgStream != null && imgStream.Length > 0)
                {
                    var previewPath = Path.Combine(request.OutputRoot, "source-preview.png");
                    imgStream.Position = 0;
                    using var pngFile = new FileStream(previewPath, FileMode.Create, FileAccess.Write, FileShare.None);
                    imgStream.CopyTo(pngFile);
                    context.AddOutput("source-preview.png");
                }
            }
        }
        catch (Exception ex)
        {
            context.Log("Warning", "Source slide PNG preview skipped: " + ex.Message);
        }

        context.Phase("Conversion complete", null, 100);
    }
}
