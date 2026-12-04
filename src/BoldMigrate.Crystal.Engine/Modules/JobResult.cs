using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Compare;
using BoldReports.Convertor.CrystalReportToSSRS.Expressions;
using BoldReports.Convertor.CrystalReportToSSRS.Model;
using BoldReports.Convertor.CrystalReportToSSRS.Snapshots;
using BoldReports.Convertor.CrystalReportToSSRS.Validation;
using static BoldReports.Convertor.CrystalReportToSSRS.ConsoleUi;

namespace BoldReports.Convertor.CrystalReportToSSRS
{
    internal sealed class PhaseRecord
    {
        public string Number, Title, Detail;
        public State State;

        /// <summary>Milliseconds from the start of the job to the moment this phase was recorded.</summary>
        public long ElapsedMs;

        /// <summary>Milliseconds this phase itself took: the gap since the phase recorded before it.</summary>
        public long DurationMs;
    }

    /// <summary>One RDL file the engine wrote, with its mapping ledger counts and check results.</summary>
    internal sealed class MappingRow
    {
        public string Report, Rdl, CodeOk, BoldCheck;
        public int Properties, Mapped, Approximated, NotApplicable, NoEquivalent, Unmapped, Expressions, ExpressionFailures;

        /// <summary>The row of an engine result (the improved tool wrote the same values to run-summary.csv).</summary>
        public static MappingRow From(RdlResult r)
        {
            int Count(MapStatus status) => r.Counts.TryGetValue(status, out int n) ? n : 0;
            RdlCheckResult c = r.Checks;
            return new MappingRow
            {
                Report = r.Report,
                Rdl = Path.GetFileName(r.RdlPath),
                Properties = r.Counts.Values.Sum(),
                Mapped = Count(MapStatus.Mapped),
                Approximated = Count(MapStatus.Approximated),
                NotApplicable = Count(MapStatus.NotApplicable),
                NoEquivalent = Count(MapStatus.NoEquivalent),
                Unmapped = Count(MapStatus.Unmapped),
                Expressions = c.Expressions,
                ExpressionFailures = c.ExpressionFailures.Count,
                CodeOk = c.CodeError == null ? "yes" : "no",
                BoldCheck = !c.BoldChecked ? "skipped" : c.BoldError != null ? "fail" : c.BoldUnknown.Count == 0 ? "ok" : c.BoldUnknown.Count + " unknown",
            };
        }
    }

    /// <summary>One conversion of a report (the static one, then each AI attempt) and its measured rates.</summary>
    internal sealed class AttemptRecord
    {
        public string Label, Folder, Blocker;
        public double Mapping, Expressions, Design, Rate;
        public int Fixes;
        public bool Chosen;
    }

    internal sealed class JobResult
    {
        public string Name, Source, Folder, DeliveredTo, Verdict;
        public bool Converted;

        /// <summary>The RDL files as delivered to the output folder (the main report first).</summary>
        public List<string> DeliveredFiles = new List<string>();

        /// <summary>Not 100%, but no check failed outright and the conversion rate reached the accepted rate: delivered with its rate.</summary>
        public bool Accepted;

        /// <summary>Why the report is not 100%.</summary>
        public List<string> Reasons = new List<string>();

        /// <summary>
        /// The reasons that are not measured by the conversion rate - the report could not be read, the RDL check, the
        /// designer, the viewer or the preview failed - so the report needs review whatever its rate.
        /// </summary>
        public List<string> Blockers = new List<string>();

        /// <summary>Where the files of phases 4-8 are, relative to the report folder: "" or "ai-N/" (kept short: Windows paths are limited to 260 characters).</summary>
        public string Work = string.Empty;
        public List<AttemptRecord> Attempts = new List<AttemptRecord>();
        public List<Ai.AiFix> AiFixes = new List<Ai.AiFix>();
        public List<string> AiNotes = new List<string>();
        public string AiUsage, AiState;

        /// <summary>The engine's "AI fix" lines: what it applied of the overrides.</summary>
        public List<string> AiApplied = new List<string>();

        /// <summary>
        /// Copies of the RDL files exactly as the engine wrote them (4-rdl-as-written\), before the expression check
        /// repairs anything: the AI assistant's text edits are made against this text, which the engine writes again in
        /// the next attempt.
        /// </summary>
        public List<string> RdlAsWritten = new List<string>();

        public List<PhaseRecord> Phases = new List<PhaseRecord>();
        public List<MappingRow> Mapping = new List<MappingRow>();
        public string CrystalDesign, RdlDesign, DesignDiff, DesignerPng;
        public List<string> CrystalPages = new List<string>(), BoldPages = new List<string>(), PreviewDiffs = new List<string>();
        public List<double> PreviewScores = new List<double>();
        public int CrystalPageCount, BoldPageCount, PreviewDrift;
        public string CrystalMode, CrystalProblem, PreviewNote, DesignerNote, SavedData, DesignerWhere, CsvData, CsvNote;
        public bool HasSubreports;

        /// <summary>The CSV tables the previews read that are stand-in (dummy) rows, not a data folder's files.</summary>
        public int CsvDummy;

        /// <summary>
        /// Whether both previews show the report's own data: its database reached from here, the records saved in the
        /// .rpt (without subreports), a report without a database, or CSV files of all its tables from a data folder.
        /// Only then are the previews compared, and only then does a preview that cannot read its data fail the report.
        /// </summary>
        public bool RealData => CrystalMode == "live" || CrystalMode == "static" || (CrystalMode == "saved" && SavedData != null && !HasSubreports) ||
                                (CrystalMode == "csv" && CsvDummy == 0);

        /// <summary>The likeness of the Crystal and RDL design drawings (items only), 0..1; -1 before the comparison.</summary>
        public double DesignImageScore = -1;

        /// <summary>Whether the drawings are alike enough (designImageMatch).</summary>
        public bool DesignImagePass = true;
        public DesignComparison Design;
        public ExpressionReport Expressions;
        public DesignerResult Designer;
        public RenderResult BoldPreview;
        public List<string> RdlFiles = new List<string>();

        /// <summary>What the RDL confirmation (step 6) found wrong.</summary>
        public List<string> RdlProblems = new List<string>();
        public TimeSpan Elapsed;

        public int Properties => Mapping.Sum(m => m.Properties);
        public double MappedShare => Properties == 0 ? 0 : 1 - (double)Mapping.Sum(m => m.Unmapped + m.NoEquivalent) / Properties;

        // The measured conversion rate: the lowest of the shares, so no part hides another.

        /// <summary>Extracted properties with an RDL mapping (mapped, approximated or not applicable) of all.</summary>
        public double MappingRate => Mapping.Count == 0 ? 0 : MappedShare;

        /// <summary>
        /// Expressions that compile and that Bold Reports' engine accepts, of all; 0 when the report code does not
        /// compile (every function call fails then).
        /// </summary>
        public double ExpressionRate
        {
            get
            {
                if (Expressions == null || Mapping.Any(m => m.CodeOk != "yes"))
                {
                    return 0;
                }
                int total = Expressions.Entries.Count;
                int failed = Math.Max(Expressions.Failed + Expressions.RemainingErrors.Count, Mapping.Sum(m => m.ExpressionFailures));
                return total == 0 ? (failed == 0 ? 1 : 0) : Math.Max(0, (double)(total - failed) / total);
            }
        }

        /// <summary>
        /// Design checks that match Crystal (or differ only where the ledger documents an approximation), of all; when
        /// the design drawings are less alike than designImageMatch, at most their likeness.
        /// </summary>
        public double DesignRate => Design == null ? 0 : Math.Min(Design.Total == 0 ? 1 : 1 - (double)Design.Unexplained / Design.Total,
            DesignImagePass || DesignImageScore < 0 ? 1 : DesignImageScore);

        /// <summary>
        /// When the first preview pages were compared (the report's own data): 1 when they match, else their likeness;
        /// 1 when they were not compared.
        /// </summary>
        public double PreviewRate => PreviewScores.Count == 0 || PreviewPass ? 1 : PreviewScores.Min();

        /// <summary>Whether the compared first pages match (previewMatch).</summary>
        public bool PreviewPass = true;

        /// <summary>
        /// Decides the compared first pages (<see cref="PreviewScores"/>): they match when Bold has every compared page and
        /// the lowest is at least <paramref name="previewMatch"/> alike; otherwise the difference blocks the report.
        /// </summary>
        public bool ComparePreview(double previewMatch, bool missingPages)
        {
            double worst = PreviewScores.Min();
            PreviewPass = worst >= previewMatch && !missingPages;
            if (!PreviewPass)
            {
                string reason = missingPages ? "Bold has no page to compare with Crystal's first page"
                    : "preview differs: lowest page " + (worst * 100).ToString("0.0", CultureInfo.InvariantCulture) + "% alike";
                Reasons.Add(reason);
                Blockers.Add(reason);
            }
            return PreviewPass;
        }

        public double SuccessRate => Math.Min(Math.Min(MappingRate, ExpressionRate), Math.Min(DesignRate, PreviewRate));

        /// <summary>A rate as a percentage, rounded down so that only a full 100% shows as 100.0%.</summary>
        public static string Percent(double rate) => (Math.Floor(rate * 1000) / 10).ToString("0.0", CultureInfo.InvariantCulture) + "%";

        public string RateDetail => Percent(SuccessRate) + " (lowest of mapping " + Percent(MappingRate) + ", expressions " + Percent(ExpressionRate) + ", design " + Percent(DesignRate) +
                                    (PreviewScores.Count > 0 ? ", preview " + Percent(PreviewRate) : string.Empty) + ")";

        /// <summary>A copy to run another conversion from: the lists are copied, so the two do not share them.</summary>
        public JobResult Fork()
        {
            var copy = (JobResult)MemberwiseClone();
            copy.Reasons = new List<string>(Reasons);
            copy.Blockers = new List<string>(Blockers);
            copy.Phases = new List<PhaseRecord>(Phases);
            copy.Mapping = new List<MappingRow>(Mapping);
            copy.CrystalPages = new List<string>(CrystalPages);
            copy.BoldPages = new List<string>(BoldPages);
            copy.PreviewDiffs = new List<string>(PreviewDiffs);
            copy.PreviewScores = new List<double>(PreviewScores);
            copy.RdlFiles = new List<string>(RdlFiles);
            copy.RdlProblems = new List<string>(RdlProblems);
            copy.RdlAsWritten = new List<string>(RdlAsWritten);
            copy.AiApplied = new List<string>(AiApplied);
            return copy;
        }

        /// <summary>
        /// The verdict, from the measured results: CONVERTED 100% when every check passed; ACCEPTED with the conversion
        /// rate when no check failed outright, the rate reached <paramref name="acceptRate"/> and the design share
        /// <paramref name="designTarget"/> (100% stays the goal); otherwise NEEDS REVIEW, or FAILED when there is no RDL.
        /// </summary>
        public void Decide(double acceptRate, double designTarget)
        {
            bool written = RdlFiles.Count > 0;
            Converted = written && Reasons.Count == 0;
            Accepted = written && !Converted && Blockers.Count == 0 && SuccessRate * 100 >= acceptRate && DesignRate * 100 >= designTarget;
            if (written && !Converted && !Accepted && Blockers.Count == 0)
            {
                Reasons.Add("below the accepted level: conversion rate " + Percent(SuccessRate) + " (at least " +
                            acceptRate.ToString("0.#", CultureInfo.InvariantCulture) + "% needed), design " + Percent(DesignRate) +
                            " (at least " + designTarget.ToString("0.#", CultureInfo.InvariantCulture) + "% needed)");
            }
            Verdict = Converted ? "CONVERTED 100%" : Accepted ? "ACCEPTED " + Percent(SuccessRate) : written ? "NEEDS REVIEW" : "FAILED";
        }
    }
}
