using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace BoldReports.Convertor.CrystalReportToSSRS.Snapshots
{
    internal sealed class RenderResult
    {
        public bool Ok;
        public bool TimedOut;
        public string File;
        public double Seconds;
        public List<string> Errors = new List<string>();

        /// <summary>Limitations of the Bold writer that BoldRender reports without failing the render (for example uncoloured maps).</summary>
        public List<string> Notes = new List<string>();
    }

    /// <summary>Runs BoldRender (Bold Reports' report writer) on an RDL and reads its JSON result.</summary>
    internal static class BoldRenderer
    {
        public static RenderResult Render(Settings settings, string rdl, string output, string data, string work, string extraArguments = null)
        {
            string json = Path.ChangeExtension(output, ".render.json");
            if (File.Exists(json))
            {
                File.Delete(json);
            }
            // The license key reaches BoldRender through the environment (BOLD_LICENSE_KEY), not the command line.
            string arguments = ProcessRunner.Quote(rdl) + " " + ProcessRunner.Quote(output) + " --json " + ProcessRunner.Quote(json) + " --data " + data +
                               " --work " + ProcessRunner.Quote(work) + (extraArguments ?? string.Empty);
            ProcessRunner.Run run = ProcessRunner.Start(settings.BoldRender, arguments, settings.TimeoutSeconds);
            var result = new RenderResult { File = output, Seconds = run.Seconds, TimedOut = run.TimedOut };
            if (run.TimedOut)
            {
                result.Errors.Add("the Bold Reports render took longer than " + settings.TimeoutSeconds + " s");
                return result;
            }
            if (!File.Exists(json))
            {
                result.Errors.Add("BoldRender wrote no result (exit code " + run.ExitCode + "): " + Last(run.Output));
                return result;
            }
            var parsed = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(File.ReadAllText(json));
            result.Ok = parsed.TryGetValue("Ok", out object ok) && ok is bool b && b;
            if (parsed.TryGetValue("Errors", out object errors) && errors is IEnumerable list)
            {
                foreach (object error in list)
                {
                    if (error is Dictionary<string, object> e)
                    {
                        string message = e.TryGetValue("Message", out object m) ? m as string : null;
                        string detail = e.TryGetValue("Detail", out object d) ? d as string : null;
                        result.Errors.Add(Clean(string.IsNullOrWhiteSpace(message) ? detail : message) +
                                          (!string.IsNullOrWhiteSpace(detail) && detail.IndexOf(" at ", StringComparison.Ordinal) != 0 && !string.IsNullOrWhiteSpace(message) && !detail.StartsWith("   at", StringComparison.Ordinal) ? " | " + Clean(detail) : string.Empty));
                    }
                }
            }
            if (parsed.TryGetValue("Notes", out object notes) && notes is IEnumerable noteList)
            {
                result.Notes.AddRange(noteList.OfType<string>());
            }
            result.Errors = result.Errors.Distinct().ToList();
            return result;
        }

        static string Clean(string text) => string.Join(" ", (text ?? string.Empty).Split(new[] { '\r', '\n', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries));

        static string Last(string output) => (output ?? string.Empty).Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? string.Empty;
    }
}
