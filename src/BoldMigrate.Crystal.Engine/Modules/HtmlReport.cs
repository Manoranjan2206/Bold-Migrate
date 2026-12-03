using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using BoldReports.Convertor.CrystalReportToSSRS.Compare;
using static BoldReports.Convertor.CrystalReportToSSRS.ConsoleUi;

namespace BoldReports.Convertor.CrystalReportToSSRS
{
    /// <summary>The per-report evidence page (report.html) and the batch summary (summary.html).</summary>
    internal static class HtmlReport
    {
        const string Css = @"
:root{--fg:#1d2430;--muted:#5b6575;--line:#d9dee6;--ok:#167a3e;--fail:#b3261e;--skip:#8a6100;--bg:#ffffff;--panel:#f5f7fa}
body{font:14px/1.45 'Segoe UI',system-ui,sans-serif;color:var(--fg);background:var(--bg);margin:0;padding:24px 28px;max-width:1500px}
h1{font-size:22px;margin:0 0 4px} h2{font-size:17px;margin:28px 0 10px;border-bottom:1px solid var(--line);padding-bottom:4px}
.muted{color:var(--muted)} .verdict{display:inline-block;padding:4px 12px;border-radius:4px;font-weight:600;color:#fff}
.v-ok{background:var(--ok)} .v-fail{background:var(--fail)}
table{border-collapse:collapse;width:100%;margin:6px 0 12px} th,td{border:1px solid var(--line);padding:5px 8px;text-align:left;vertical-align:top}
th{background:var(--panel);font-weight:600} .s-Ok{color:var(--ok);font-weight:600} .s-Fail{color:var(--fail);font-weight:600}
.s-Skip,.s-Warn{color:var(--skip);font-weight:600} .grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(380px,1fr));gap:14px}
figure{margin:0;border:1px solid var(--line);background:var(--panel);padding:8px} figure img{width:100%;height:auto;background:#fff;border:1px solid var(--line)}
figcaption{font-size:12px;color:var(--muted);margin-bottom:6px} code{font:12px Consolas,monospace;word-break:break-all}
.diffnote{font-size:12px;color:var(--muted)} .r{color:#c81e1e} .b{color:#1a5ae6}";

        static string E(string text) => WebUtility.HtmlEncode(CrystalSecretRedactor.RedactSecrets(text));

        static string Img(string folder, string path, string caption) =>
            path == null || !File.Exists(path) ? string.Empty
                : "<figure><figcaption>" + E(caption) + "</figcaption><a href=\"" + E(Relative(folder, path)) + "\"><img src=\"" + E(Relative(folder, path)) + "\" alt=\"" + E(caption) + "\"></a></figure>";

        const string EvidenceName = WorkFolders.EvidenceFolderName;

        static string Relative(string folder, string path) =>
            path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) ? path.Substring(folder.Length).TrimStart('\\').Replace('\\', '/') : new Uri(path).AbsoluteUri;

        static string Pct(double value) => (value * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%";

        static string Shorten(string text, int length) => text == null || text.Length <= length ? text : text.Substring(0, length) + "...";

        /// <summary>The batch's coverage success rate: the average of the reports' success rates (a report without RDL counts 0).</summary>
        public static double CoverageRate(IReadOnlyCollection<JobResult> results) => results.Count == 0 ? 0 : results.Average(r => r.RdlFiles.Count == 0 ? 0 : r.SuccessRate);

        public static void WriteReport(JobResult r, string path)
        {
            string folder = Path.GetDirectoryName(path);
            var html = new StringBuilder();
            html.Append("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><title>")
                .Append(E(r.Name)).Append(" conversion</title><style>").Append(Css).Append("</style></head><body>");
            html.Append("<h1>").Append(E(r.Name)).Append(".rpt &rarr; RDL</h1><p class=\"muted\">").Append(E(r.Source)).Append(" &middot; ")
                .Append(r.Elapsed.TotalSeconds.ToString("0", CultureInfo.InvariantCulture)).Append(" s</p>");
            html.Append("<p><span class=\"verdict ").Append(r.Converted || r.Accepted ? "v-ok" : "v-fail").Append("\">").Append(E(r.Verdict)).Append("</span>");
            if (r.DeliveredTo != null)
            {
                html.Append(" &nbsp;RDL in <code>").Append(E(r.DeliveredTo)).Append("</code>");
            }
            html.Append("</p>");
            if (r.RdlFiles.Count > 0)
            {
                html.Append("<p>Conversion rate <b>").Append(E(JobResult.Percent(r.SuccessRate))).Append("</b> (measured: the lowest of mapping ").Append(E(JobResult.Percent(r.MappingRate)))
                    .Append(", expressions ").Append(E(JobResult.Percent(r.ExpressionRate))).Append(" and design ").Append(E(JobResult.Percent(r.DesignRate)))
                    .Append(r.PreviewScores.Count > 0 ? " and the first preview page " + E(JobResult.Percent(r.PreviewRate)) : string.Empty).Append(")");
                if (r.Accepted)
                {
                    html.Append("; delivered because no check failed outright and the rate reached the accepted rate. What keeps it from 100% is listed below.");
                }
                html.Append("</p>");
            }
            if (r.Reasons.Count > 0)
            {
                html.Append("<ul>").Append(string.Concat(r.Reasons.Select(x => "<li>" + E(x) + (r.Blockers.Contains(x) ? " <b>(failed outright)</b>" : string.Empty) + "</li>"))).Append("</ul>");
            }
            if (r.AiState != null)
            {
                html.Append("<p class=\"muted\">AI assistant: ").Append(E(r.AiState)).Append("</p>");
            }

            html.Append("<h2>Phases</h2><table><tr><th>#</th><th>Phase</th><th>Result</th><th>Detail</th></tr>");
            foreach (PhaseRecord p in r.Phases)
            {
                html.Append("<tr><td>").Append(E(p.Number)).Append("</td><td>").Append(E(p.Title)).Append("</td><td class=\"s-").Append(p.State).Append("\">")
                    .Append(p.State.ToString().ToUpperInvariant()).Append("</td><td>").Append(E(p.Detail)).Append("</td></tr>");
            }
            html.Append("</table>");

            html.Append("<h2>Design</h2><div class=\"grid\">")
                .Append(Img(folder, r.CrystalDesign, "1. Crystal Reports design (from the .rpt)"))
                .Append(Img(folder, r.RdlDesign, "7. RDL design (from the converted RDL, same drawing)"))
                .Append(Img(folder, r.DesignDiff, "8. Design difference: red only in Crystal, blue only in RDL"))
                .Append(Img(folder, r.DesignerPng, "7. " + (r.DesignerWhere ?? "Bold Reports Report Designer") + " with the RDL"))
                .Append(r.Designer != null && r.Designer.ViewerChecked ? Img(folder, r.Designer.ViewerPng, "7. Bold Reports Report Viewer preview (" + (r.Designer.ViewerRendered ? "rendered" : "NOT rendered") + ")") : string.Empty)
                .Append("</div>");
            if (r.Designer != null && r.Designer.ViewerErrors.Count > 0)
            {
                html.Append("<p class=\"muted\">Viewer errors: ").Append(E(string.Join(" | ", r.Designer.ViewerErrors))).Append("</p>");
            }
            if (r.Design != null)
            {
                html.Append("<p>").Append(r.Design.Matched).Append(" of ").Append(r.Design.Total).Append(" design checks match (").Append(Pct(r.Design.Score)).Append(")");
                if (r.Design.Documented > 0) html.Append(", ").Append(r.Design.Documented).Append(" documented approximation(s)");
                html.Append(", ").Append(r.Design.Unexplained).Append(" unexplained. All checks: <a href=\"").Append(E(r.Work)).Append("8-design-checks.csv\">8-design-checks.csv</a></p>");
                List<DesignCheck> different = r.Design.Checks.Where(c => !c.Ok).Take(60).ToList();
                if (different.Count > 0)
                {
                    html.Append("<table><tr><th>Section</th><th>Object</th><th>Attribute</th><th>Crystal</th><th>RDL</th><th>Result</th></tr>");
                    foreach (DesignCheck c in different)
                    {
                        html.Append("<tr><td>").Append(E(c.Band)).Append("</td><td>").Append(E(c.Item)).Append("</td><td>").Append(E(c.Attribute)).Append("</td><td>")
                            .Append(E(c.Crystal)).Append("</td><td>").Append(E(c.Rdl)).Append("</td><td class=\"").Append(c.Documented ? "s-Warn" : "s-Fail").Append("\">")
                            .Append(c.Documented ? "documented: " + E(c.Note) : "different").Append("</td></tr>");
                    }
                    html.Append("</table>");
                }
            }

            html.Append("<h2>Preview</h2>");
            if (r.DesignerNote != null)
            {
                html.Append("<p class=\"muted\">Designer not checked: ").Append(E(r.DesignerNote)).Append("</p>");
            }
            if (r.PreviewNote != null)
            {
                html.Append("<p class=\"muted\">Previews not compared: ").Append(E(r.PreviewNote)).Append("</p>");
            }
            if (r.PreviewScores.Count > 0)
            {
                html.Append("<p>").Append(string.Join(", ", r.PreviewScores.Select((s, i) => "page " + (i + 1) + ": " + Pct(s) + " alike"))).Append("</p>");
            }
            int pages = Math.Max(r.CrystalPages.Count, r.BoldPages.Count);
            for (int i = 0; i < pages; i++)
            {
                html.Append("<div class=\"grid\">")
                    .Append(Img(folder, i < r.CrystalPages.Count ? r.CrystalPages[i] : null, "2. Crystal Reports preview, page " + (i + 1)))
                    .Append(Img(folder, i < r.BoldPages.Count ? r.BoldPages[i] : null, "7. Bold Reports preview, page " + (i + 1)))
                    .Append(Img(folder, i < r.PreviewDiffs.Count ? r.PreviewDiffs[i] : null, "8. Preview difference, page " + (i + 1)))
                    .Append("</div>");
            }

            html.Append("<h2>Mapping</h2><table><tr><th>RDL</th><th>Report</th><th>Properties</th><th>Mapped</th><th>Approximated</th><th>N/A</th><th>No equivalent</th><th>Unmapped</th><th>Expressions</th><th>Compile failures</th><th>Code</th><th>Bold load</th></tr>");
            foreach (MappingRow m in r.Mapping)
            {
                html.Append("<tr><td>").Append(E(m.Rdl)).Append("</td><td>").Append(E(m.Report)).Append("</td><td>").Append(m.Properties).Append("</td><td>").Append(m.Mapped)
                    .Append("</td><td>").Append(m.Approximated).Append("</td><td>").Append(m.NotApplicable).Append("</td><td>").Append(m.NoEquivalent).Append("</td><td>").Append(m.Unmapped)
                    .Append("</td><td>").Append(m.Expressions).Append("</td><td>").Append(m.ExpressionFailures).Append("</td><td>").Append(E(m.CodeOk)).Append("</td><td>").Append(E(m.BoldCheck)).Append("</td></tr>");
            }
            html.Append("</table><p class=\"muted\">Every property: <a href=\"").Append(E(r.Work)).Append("4-rdl/").Append(E(r.Name)).Append(".mapping.csv\">").Append(E(r.Name))
                .Append(".mapping.csv</a> &middot; summary: <a href=\"").Append(E(r.Work)).Append("4-rdl/").Append(E(r.Name)).Append(".mapping-summary.txt\">mapping-summary.txt</a></p>");

            if (r.Expressions != null)
            {
                html.Append("<h2>Expressions</h2><p>").Append(r.Expressions.Entries.Count).Append(" expressions checked with Bold Reports' engine; ").Append(r.Expressions.Repaired)
                    .Append(" repaired, ").Append(r.Expressions.Failed).Append(" failed. All: <a href=\"").Append(E(r.Work)).Append("5-expressions.csv\">5-expressions.csv</a></p>");
                if (r.Expressions.Log.Count > 0)
                {
                    html.Append("<pre>").Append(E(string.Join("\n", r.Expressions.Log))).Append("</pre>");
                }
                foreach (string error in r.Expressions.RemainingErrors.Take(10))
                {
                    html.Append("<p class=\"s-Fail\">").Append(E(error)).Append("</p>");
                }
            }
            if (r.Designer != null && r.Designer.Errors.Count > 0)
            {
                html.Append("<h2>Report Designer errors</h2><pre>").Append(E(string.Join("\n", r.Designer.Errors))).Append("</pre>");
            }
            if (r.Attempts.Count > 0)
            {
                html.Append("<h2>AI assistant</h2><p>Each attempt is a full conversion (steps 4-8) with the assistant's fixes, measured by the same checks. The kept ")
                    .Append("attempt has the fewest checks failed outright, then the highest conversion rate (on a tie, the earlier one). ").Append(E(r.AiState)).Append(". ")
                    .Append(E(r.AiUsage)).Append("</p>");
                html.Append("<table><tr><th>Attempt</th><th>Fixes used</th><th>Mapping</th><th>Expressions</th><th>Design</th><th>Conversion rate</th><th>Failed outright</th><th>Kept</th></tr>");
                foreach (AttemptRecord a in r.Attempts)
                {
                    html.Append("<tr><td>").Append(E(a.Label)).Append(a.Folder.Length > 0 ? " <span class=\"muted\">(" + E(a.Folder) + ")</span>" : string.Empty).Append("</td><td>").Append(a.Fixes)
                        .Append("</td><td>").Append(E(JobResult.Percent(a.Mapping))).Append("</td><td>").Append(E(JobResult.Percent(a.Expressions))).Append("</td><td>").Append(E(JobResult.Percent(a.Design)))
                        .Append("</td><td><b>").Append(E(JobResult.Percent(a.Rate))).Append("</b></td><td>").Append(E(a.Blocker ?? "-")).Append("</td><td class=\"").Append(a.Chosen ? "s-Ok\">yes" : "\">")
                        .Append("</td></tr>");
                }
                html.Append("</table>");
                if (r.AiFixes.Count > 0)
                {
                    html.Append("<table><tr><th>Attempt</th><th>Kind</th><th>Report</th><th>Item</th><th>Fix</th><th>Exact</th><th>Result</th></tr>");
                    foreach (Ai.AiFix f in r.AiFixes)
                    {
                        html.Append("<tr><td>").Append(f.Attempt).Append("</td><td>").Append(E(f.Kind)).Append("</td><td>").Append(E(f.Report)).Append("</td><td>").Append(E(f.Subject))
                            .Append("</td><td><code>").Append(E(Shorten(f.Change, 400))).Append("</code>").Append(string.IsNullOrEmpty(f.Note) ? string.Empty : "<br><span class=\"muted\">" + E(f.Note) + "</span>")
                            .Append("</td><td>").Append(f.Kind == "item" || f.Kind == "rdlExpression" || f.Kind == "edit" ? "-" : f.Kind == "property" ? E(f.Status) : f.Exact ? "yes" : "approximate").Append("</td><td class=\"")
                            .Append(f.Outcome == "used" ? "s-Ok" : f.Failed ? "s-Fail" : "s-Warn").Append("\">").Append(E(f.Outcome ?? "not run")).Append("</td></tr>");
                    }
                    html.Append("</table><p class=\"muted\">Each attempt's request and answer: ai-N/fix.request.json, fix.response.json (the documents it names: ai-crystal.xml and ")
                        .Append("4-rdl-as-written/); the fixes given to the converter: ai-N/ai-overrides.json.</p>");
                }
                foreach (string note in r.AiNotes)
                {
                    html.Append("<p class=\"muted\">").Append(E(note)).Append("</p>");
                }
            }
            html.Append("<h2>RDL files</h2><ul>").Append(string.Concat(r.RdlFiles.Select(f => "<li><code>" + E(f) + "</code></li>"))).Append("</ul>");
            html.Append("</body></html>");
            File.WriteAllText(path, html.ToString(), new UTF8Encoding(false));
        }

        /// <summary>
        /// summary.html in the output folder: self-contained, with each report's verdict, rates, why it is not 100% and a
        /// link to its RDL. With the working files kept (<paramref name="evidence"/>), each report also links its
        /// report.html there and summary.csv is written there.
        /// </summary>
        /// <param name="evidence">The kept working files (_evidence\ of the output), or null: nothing but RDL is kept.</param>
        /// <param name="assessment">The AI assistant's assessment of the batch (with an Anthropic API key), or null.</param>
        public static void WriteSummary(IReadOnlyList<JobResult> results, string folder, string evidence, Dictionary<string, object> assessment = null)
        {
            var html = new StringBuilder();
            html.Append("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><title>Conversion summary</title><style>")
                .Append(Css).Append("</style></head><body><h1>Crystal Reports to RDL: conversion summary</h1><p class=\"muted\">")
                .Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append(" &middot; ").Append(results.Count).Append(" report(s), ")
                .Append(results.Count(r => r.Converted)).Append(" converted 100%, ").Append(results.Count(r => r.Accepted)).Append(" accepted below 100%</p>");
            html.Append("<p>Conversion rate <b>").Append(E(JobResult.Percent(CoverageRate(results)))).Append("</b> (measured: the average of the reports' conversion rates; ")
                .Append("a report's rate is the lowest of its mapping, expression and design rates)</p>");
            if (assessment != null)
            {
                html.Append("<h2>AI assessment</h2><p>").Append(E(Ai.AiClient.Text(assessment, "summary"))).Append("</p>");
                List<string> risks = Ai.AiClient.Strings(assessment, "risks").ToList(), recommendations = Ai.AiClient.Strings(assessment, "recommendations").ToList();
                if (risks.Count > 0)
                {
                    html.Append("<p><b>Check before use</b></p><ul>").Append(string.Concat(risks.Select(x => "<li>" + E(x) + "</li>"))).Append("</ul>");
                }
                if (recommendations.Count > 0)
                {
                    html.Append("<p><b>Recommendations</b></p><ul>").Append(string.Concat(recommendations.Select(x => "<li>" + E(x) + "</li>"))).Append("</ul>");
                }
                html.Append("<p class=\"muted\">Written by the AI assistant from the measured results above; the numbers are the converter's own.")
                    .Append(evidence != null ? " Request and answer: " + E(EvidenceName) + "/ai-assessment.request.json, ai-assessment.response.json." : string.Empty).Append("</p>");
            }
            html.Append("<table><tr><th>Report</th><th>Verdict</th><th>RDL</th><th>Conversion rate</th><th>Mapping</th><th>Expressions</th><th>Design</th><th>Preview</th><th>Designer</th><th>AI</th><th>Why not 100%</th></tr>");
            foreach (JobResult r in results)
            {
                string name = E(r.Name);
                if (evidence != null && r.Folder != null)
                {
                    name = "<a href=\"" + E(Relative(folder, Path.Combine(r.Folder, "report.html"))) + "\">" + name + "</a>";
                }
                string rdl = r.DeliveredFiles.Count == 0 ? "-" : string.Join("<br>", r.DeliveredFiles.Select(f => "<a href=\"" + E(Relative(folder, f)) + "\">" + E(Relative(folder, f)) + "</a>"));
                html.Append("<tr><td>").Append(name).Append("</td><td class=\"").Append(r.Converted ? "s-Ok" : r.Accepted ? "s-Warn" : "s-Fail").Append("\">").Append(E(r.Verdict))
                    .Append("</td><td>").Append(rdl)
                    .Append("</td><td>").Append(r.RdlFiles.Count == 0 ? "-" : E(JobResult.Percent(r.SuccessRate)))
                    .Append("</td><td>").Append(r.Mapping.Count == 0 ? "-" : Pct(r.MappedShare)).Append("</td><td>")
                    .Append(r.Expressions == null ? "-" : (r.Expressions.Pass ? "ok" : "errors") + " (" + r.Expressions.Entries.Count + ")").Append("</td><td>")
                    .Append(r.Design == null ? "-" : Pct(r.Design.Score) + (r.Design.Unexplained > 0 ? ", " + r.Design.Unexplained + " unexplained" : string.Empty)).Append("</td><td>")
                    .Append(r.PreviewScores.Count > 0 ? Pct(r.PreviewScores.Min()) : E(r.PreviewNote == null ? "-" : "not compared")).Append("</td><td>")
                    .Append(r.Designer == null ? "-" : r.Designer.Captured ? (r.Designer.Errors.Count == 0 ? "ok" : r.Designer.Errors.Count + " error(s)") : "not captured").Append("</td><td>")
                    .Append(r.Attempts.Count > 1 ? E(r.Attempts.First(a => a.Chosen).Label) : r.AiState == null ? "-" : E(r.AiState.StartsWith("off", StringComparison.Ordinal) ? "off" : "not used")).Append("</td><td>")
                    .Append(E(string.Join("; ", r.Reasons))).Append("</td></tr>");
            }
            html.Append("</table></body></html>");
            File.WriteAllText(Path.Combine(folder, "summary.html"), html.ToString(), new UTF8Encoding(false));
            if (evidence == null)
            {
                return;
            }

            var csv = new List<string> { "Report,Source,Verdict,SuccessRate,Mapping,Unmapped,NoEquivalent,Expressions,ExpressionsOk,DesignScore,DesignUnexplained,PreviewLowest,DesignerErrors,AiAttempt,Delivered,Reasons" };
            csv.AddRange(results.Select(r => string.Join(",", new[]
            {
                r.Name, r.Source, r.Verdict, r.RdlFiles.Count == 0 ? string.Empty : JobResult.Percent(r.SuccessRate),
                r.Mapping.Count == 0 ? string.Empty : Pct(r.MappedShare), r.Mapping.Sum(m => m.Unmapped).ToString(CultureInfo.InvariantCulture),
                r.Mapping.Sum(m => m.NoEquivalent).ToString(CultureInfo.InvariantCulture), r.Expressions?.Entries.Count.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                r.Expressions == null ? string.Empty : r.Expressions.Pass ? "yes" : "no", r.Design == null ? string.Empty : Pct(r.Design.Score),
                r.Design?.Unexplained.ToString(CultureInfo.InvariantCulture) ?? string.Empty, r.PreviewScores.Count > 0 ? Pct(r.PreviewScores.Min()) : "not compared",
                r.Designer?.Errors.Count.ToString(CultureInfo.InvariantCulture) ?? string.Empty, r.Attempts.FirstOrDefault(a => a.Chosen)?.Label ?? string.Empty,
                r.DeliveredTo ?? string.Empty, string.Join("; ", r.Reasons),
            }.Select(Csv.Field))));
            Directory.CreateDirectory(evidence);
            File.WriteAllLines(Path.Combine(evidence, "summary.csv"), csv, new UTF8Encoding(true));
        }
    }
}
