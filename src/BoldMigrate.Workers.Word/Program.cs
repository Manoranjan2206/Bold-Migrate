using System.Text;
using BoldMigrate.Workers.Office;
using BoldMigrate.Workers.Protocol;
using Syncfusion.DocIO;
using Syncfusion.DocIO.DLS;
using WordToRDL;

namespace BoldMigrate.Workers.Word;

/// <summary>
/// Out-of-process Word (.doc/.docx) to RDL 2016 converter worker.
/// Runs the conversion core vendored in <c>converters/word-to-rdl</c> against its own Syncfusion
/// DocIO assembly set, isolated from the PowerPoint worker's different Syncfusion version.
/// </summary>
internal static class Program
{
    internal const string WorkerName = "BoldMigrate Word converter";

    private static readonly string[] SupportedExtensions = { ".docx", ".doc", ".docm", ".rtf" };

    private static int Main(string[] args) =>
        OfficeWorkerShell.Run(args ?? Array.Empty<string>(), WorkerName, SupportedExtensions, Convert);

    private static void Convert(OfficeWorkerRequest request, OfficeWorkerContext context)
    {
        LoggerManager.Reset();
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
