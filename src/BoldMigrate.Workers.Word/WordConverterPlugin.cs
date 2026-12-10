using System.Text;
using BoldMigrate.Workers.Office;
using BoldMigrate.Workers.Protocol;
using Syncfusion.DocIO;
using Syncfusion.DocIO.DLS;
using WordToRDL;

namespace BoldMigrate.Workers.Word;

/// <summary>
/// Word (.doc/.docx/.docm/.rtf) to RDL 2016 converter plugin loaded inside an isolated
/// <c>AssemblyLoadContext</c> so its Syncfusion 16.x / BoldReports.WPF 5.x assembly set never
/// collides with the host's BoldReports 15.x runtime or PowerPoint's Syncfusion 28.x packages.
/// </summary>
public sealed class WordConverterPlugin : IOfficeConverterPlugin
{
    internal const string WorkerName = "BoldMigrate Word converter";

    private static readonly string[] SupportedExtensions = { ".docx", ".doc", ".docm", ".rtf" };

    public OfficeWorkerResultDto Execute(OfficeWorkerRequest request, Action<OfficeWorkerEvent>? onEvent = null) =>
        OfficeWorkerShell.Execute(request, WorkerName, SupportedExtensions, Convert, onEvent);

    private static void Convert(OfficeWorkerRequest request, OfficeWorkerContext context)
    {
        using var scope = LoggerManager.BeginScope();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        context.Phase("Inspecting Word constructs", Path.GetFileName(request.InputPath), 25);
        InspectSource(request.InputPath, context);

        context.Phase("Converting document to RDL 2016", null, 55);

        var helper = new RDLHelper();
        using var rdlStream = helper.ConvertToRDL(
            request.InputPath,
            request.DataProvider ?? string.Empty,
            request.ConnectionString ?? string.Empty,
            request.CsvFilePath ?? string.Empty,
            request.IsDataSourcePresent);

        foreach (var msg in LoggerManager.Messages)
        {
            context.Log("Info", msg);
        }

        if (rdlStream == null || rdlStream.Length == 0)
        {
            var reason = LoggerManager.LastError ?? "The Word converter returned no RDL definition.";
            throw new InvalidOperationException(reason);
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
            using var docStream = new FileStream(request.InputPath, FileMode.Open, FileAccess.Read);
            using var document = new WordDocument(docStream, ResolveFormat(request.InputPath));
            using var imgStream = document.RenderAsImages(0, Syncfusion.DocIO.ExportImageFormat.Png);
            if (imgStream != null && imgStream.Length > 0)
            {
                var previewPath = Path.Combine(request.OutputRoot, "source-preview.png");
                imgStream.Position = 0;
                using var pngFile = new FileStream(previewPath, FileMode.Create, FileAccess.Write, FileShare.None);
                imgStream.CopyTo(pngFile);
                context.AddOutput("source-preview.png");
            }
        }
        catch (Exception ex)
        {
            context.Log("Warning", "Source document PNG preview skipped: " + ex.Message);
        }

        context.Phase("Conversion complete", null, 100);
    }

    private static void InspectSource(string inputPath, OfficeWorkerContext context)
    {
        try
        {
            using var docStream = new FileStream(inputPath, FileMode.Open, FileAccess.Read);
            using var document = new WordDocument(docStream, ResolveFormat(inputPath));
            WordFidelityInspector.Inspect(document, context);
        }
        catch (Exception ex)
        {
            // A failed inspection must never block the conversion itself; record it instead.
            context.Log("Warning", "Fidelity inspection skipped: " + ex.Message);
        }
    }

    private static FormatType ResolveFormat(string inputPath) =>
        Path.GetExtension(inputPath).ToLowerInvariant() switch
        {
            ".doc" => FormatType.Doc,
            ".rtf" => FormatType.Rtf,
            _ => FormatType.Docx
        };
}
