using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace BoldReports.Convertor.CrystalReportToSSRS
{
    /// <summary>
    /// Tool paths and limits of the proving flow, from Dependencies\studio.settings.ini next to the program; empty paths
    /// are found automatically (the tools under Dependencies\tools, those bound to the Crystal runtime in the folder of
    /// this process's bitness).
    /// </summary>
    internal sealed class Settings
    {
        /// <summary>The settings file, relative to the program folder.</summary>
        public const string FileName = @"Dependencies\studio.settings.ini";

        public string CrystalPreview;
        public string BoldRender;

        /// <summary>BoldDesignerHost.exe: serves Bold's Report Designer and Viewer for the headless designer snapshot.</summary>
        public string BoldHost;
        public string Designer;
        public int DesignerSeconds = 90;
        public int TimeoutSeconds = 600;
        public double PreviewMatch = 0.75;

        /// <summary>Pixels (at 96 dpi) within which preview ink must match: absorbs the engines' different font metrics.</summary>
        public int PreviewRadius = 4;
        public int ExpressionLoops = 5;

        /// <summary>
        /// How many BoldRender.exe launches one report's expression bisection may spend. Each launch is a
        /// cold WPF start; with five loops and a hundred candidates the bisector used to cost dozens of
        /// them on a single report, invisibly, inside "phase 5". 0 means no limit.
        /// </summary>
        public int ExpressionBisectBudget = 20;

        /// <summary>The first pages of each preview that are exported as evidence (only the first page is compared).</summary>
        public int PreviewPages = 2;

        /// <summary>
        /// Whether the first pages of the Crystal and Bold previews are compared: auto (the default) when both previews
        /// show the report's own data - its database reached from here, the records saved in the .rpt, a report without
        /// a database, or CSV files of its tables from a data folder - and not with stand-in rows; true always (stand-in
        /// rows too); false never. Without the report's own data, a Bold preview or viewer that cannot read the
        /// stand-in data does not fail the report: the design comparison decides.
        /// </summary>
        public string ComparePreview = "auto";

        /// <summary>
        /// How much proof the conversion produces: "full" (every phase, today's behaviour), "essential" (the
        /// conversion and the in-process design comparison, without the Crystal preview, the Bold designer host, the
        /// headless browser or the preview diff) or "none" (essential, and the design drawings are not compared
        /// either). The evidence a tier drops is recorded as absent, never as a zero score.
        /// </summary>
        public string Evidence = "full";

        /// <summary>True when the external proving tools (CrystalPreview, the designer host, the browser) may run.</summary>
        public bool FullEvidence => string.Equals(Evidence, "full", StringComparison.OrdinalIgnoreCase);

        /// <summary>True when the design drawings are rendered and compared.</summary>
        public bool CompareDesignImages => !string.Equals(Evidence, "none", StringComparison.OrdinalIgnoreCase);

        /// <summary>How alike (0..1) the Crystal and RDL design drawings, items only, must be.</summary>
        public double DesignImageMatch = 0.96;

        /// <summary>
        /// Folders of CSV files (one per table, named after it, with an optional _schema.csv) that the previews read
        /// when the report's database cannot be reached; a table without a file gets dummy rows.
        /// </summary>
        public List<string> DataFolders = new List<string>();

        /// <summary>
        /// Where the designer snapshot is taken: host (Bold's designer and viewer on a local host in a headless browser),
        /// desktop (Bold Reports Report Designer), auto (host when built and a browser is found, else desktop when
        /// installed, else none) or none. ("online" is deprecated/disabled and maps to "none".)
        /// </summary>
        public string DesignerMode = "auto";
        public string OnlineDesigner = string.Empty;
        public string Browser;
        public string MarkerStyle = "None";

        /// <summary>RptToRdlAi.exe: the AI assistant (supports Anthropic, OpenAI, Gemini, and Azure OpenAI).</summary>
        public string AiAssistant;
        public string AiProvider = "anthropic";
        public string AiModel = "claude-opus-5-5";
        public string AiEndpoint;
        public string AiDeployment;

        /// <summary>
        /// How many times at most the AI assistant may propose fixes and the conversion runs again. Each attempt
        /// re-runs phases 4-8 from scratch, including a fresh browser, so this is a real multi-minute cost per
        /// attempt. 0 means "use the default" (3); it used to mean no limit, which left an unbounded tail that the
        /// host's worker timeout then cut off, discarding the best attempt along with it.
        /// </summary>
        public int AiAttempts = 3;

        /// <summary>The AI attempts in a row without a better measured result after which the assistant stops.</summary>
        public int AiStall = 3;

        /// <summary>
        /// Wall-clock ceiling, in seconds, on the whole AI repair loop for one report. Checked between attempts, so
        /// the loop always stops with a measured result in hand rather than part-way through one.
        /// </summary>
        public int AiBudgetSeconds = 900;

        /// <summary>Whether the AI assistant may search the web (Crystal functions, RDL and Bold Reports behaviour).</summary>
        public bool AiWebSearch = true;

        /// <summary>How long one request to the AI assistant may take (it may search the web first).</summary>
        public int AiSeconds = 1800;

        /// <summary>How much the model thinks: low, medium, high, xhigh or max.</summary>
        public string AiEffort = "high";

        /// <summary>The longest answer, in output tokens.</summary>
        public int AiMaxTokens = 64000;

        /// <summary>
        /// The most characters of report documents (the Crystal report as extracted, the RDL files) sent with one request;
        /// above it the Crystal report's objects that nothing in the request names are cut to their outline.
        /// </summary>
        public int AiDocumentChars = 900000;

        /// <summary>Whether the snapshots (Crystal and Bold designs and previews) are sent to the assistant as images.</summary>
        public bool AiImages = true;

        /// <summary>Set by --no-ai: the static conversion even when an AI key is there.</summary>
        public bool AiOff;

        /// <summary>The Anthropic API key for this run (KeyStore.Ai; never written anywhere), or null: no AI assistant.</summary>
        public string AiKey;

        public bool AiOn => !string.IsNullOrEmpty(AiKey) && !AiOff;

        /// <summary>The design share (percent) a report below 100% must reach to be accepted.</summary>
        public double DesignTarget = 98;

        /// <summary>
        /// The measured conversion rate (percent) at or above which a report that is not 100% is still delivered, with
        /// its rate; below it the report needs review. 100% is always the goal.
        /// </summary>
        public double AcceptRate = 95;

        /// <summary>
        /// For the development engineer: keep each report's working files (snapshots, previews, extraction, checks,
        /// report.html, summary.csv) in _evidence\ of the output folder, linked from summary.html. Off (the default): the
        /// output folder holds only the RDL files and summary.html; the working files live in a temporary folder that is
        /// deleted as soon as each report is converted.
        /// </summary>
        public bool KeepEvidence;

        /// <summary>Reads the settings file next to the program (it may be missing: then every value is the default).</summary>
        public static Settings Load()
        {
            string home = AppDomain.CurrentDomain.BaseDirectory;
            string file = Path.Combine(home, FileName);
            return Parse(File.Exists(file) ? File.ReadAllLines(file) : new string[0], home, Environment.Is64BitProcess);
        }

        /// <summary>
        /// The settings from the lines of a settings file ("key = value", "#" comments); <paramref name="home"/> is the
        /// program folder the tool paths and relative data folders are found from.
        /// </summary>
        public static Settings Parse(IEnumerable<string> lines, string home, bool is64Bit)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in lines.Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("#", StringComparison.Ordinal)))
            {
                int equals = line.IndexOf('=');
                if (equals > 0)
                {
                    values[line.Substring(0, equals).Trim()] = line.Substring(equals + 1).Trim();
                }
            }
            string Value(string key) => values.TryGetValue(key, out string v) && v.Length > 0 ? Environment.ExpandEnvironmentVariables(v) : null;
            int Number(string key, int fallback) => int.TryParse(Value(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : fallback;
            double Fraction(string key, double fallback) => double.TryParse(Value(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : fallback;
            bool Off(string key) => string.Equals(Value(key), "false", StringComparison.OrdinalIgnoreCase);
            // 0 and negatives used to mean "no limit" for the AI loop. They now mean "the default",
            // so an old command line or options file gets a bounded loop rather than an open one.
            int Bounded(int value, int fallback, int ceiling) => value <= 0 ? fallback : Math.Min(ceiling, value);
            string effort = (Value("aiEffort") ?? "high").ToLowerInvariant();

            // The x86 console starts the x86 tools, the x64 console the x64 ones (Crystal runtime, ODBC drivers and DSNs).
            string tools = Path.Combine(home, "Dependencies", "tools");
            string bitness = Path.Combine(tools, is64Bit ? "x64" : "x86");
            return new Settings
            {
                CrystalPreview = Value("crystalPreview") ?? Path.Combine(bitness, "CrystalPreview", "CrystalPreview.exe"),
                BoldRender = Value("boldRender") ?? Path.Combine(bitness, "BoldRender", "BoldRender.exe"),
                BoldHost = Value("boldHost") ?? Path.Combine(tools, "BoldDesignerHost", "BoldDesignerHost.exe"),
                Designer = Value("designer") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Bold Reports", "Report Designer", "ReportDesigner.exe"),
                DesignerSeconds = Number("designerSeconds", 90),
                DesignerMode = NormalizeDesignerMode(Value("designerMode")),
                OnlineDesigner = string.Empty,
                Browser = Value("browser"),
                MarkerStyle = NormalizeMarkerStyle(Value("markerStyle")),
                TimeoutSeconds = Number("timeoutSeconds", 600),
                ExpressionLoops = Number("expressionLoops", 5),
                ExpressionBisectBudget = Math.Max(0, Number("expressionBisectBudget", 20)),
                PreviewRadius = Number("previewRadius", 4),
                PreviewPages = Math.Max(1, Number("previewPages", 2)),
                ComparePreview = CompareMode(Value("comparePreview")),
                Evidence = NormalizeEvidence(Value("evidence")),
                DataFolders = (Value("dataFolders") ?? string.Empty).Split(';').Select(f => f.Trim()).Where(f => f.Length > 0)
                    .Select(f => Path.IsPathRooted(f) ? f : Path.GetFullPath(Path.Combine(home, f))).ToList(),
                PreviewMatch = Fraction("previewMatch", 0.75),
                DesignImageMatch = Fraction("designImageMatch", 0.96),
                DesignTarget = Fraction("designTarget", 98),
                AcceptRate = Fraction("acceptRate", 95),
                AiAssistant = Value("aiAssistant") ?? Path.Combine(tools, "AiAssistant", "RptToRdlAi.exe"),
                AiModel = Value("aiModel") ?? "claude-opus-5-5",
                AiAttempts = Bounded(Number("aiAttempts", 3), 3, 10),
                AiStall = Math.Max(1, Number("aiStall", 3)),
                AiBudgetSeconds = Bounded(Number("aiBudgetSeconds", 900), 900, 3600),
                AiWebSearch = !Off("aiWebSearch"),
                AiSeconds = Math.Max(60, Number("aiSeconds", 1800)),
                AiEffort = new[] { "low", "medium", "high", "xhigh", "max" }.Contains(effort) ? effort : "high",
                AiMaxTokens = Math.Max(4000, Number("aiMaxTokens", 64000)),
                AiDocumentChars = Math.Max(50000, Number("aiDocumentChars", 900000)),
                AiImages = !Off("aiImages"),
                KeepEvidence = string.Equals(Value("keepEvidence"), "true", StringComparison.OrdinalIgnoreCase),
            };
        }

        /// <summary>Anything unrecognised falls back to "full", so a typo never silently drops evidence.</summary>
        internal static string NormalizeEvidence(string value)
        {
            switch ((value ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "essential": return "essential";
                case "none": return "none";
                default: return "full";
            }
        }

        internal static string NormalizeDesignerMode(string value)
        {
            string mode = (value ?? "auto").Trim().ToLowerInvariant();
            if (mode == "online" || mode == "none") return "none";
            if (mode == "host" || mode == "desktop" || mode == "auto") return mode;
            return "auto";
        }

        internal static string NormalizeMarkerStyle(string value)
        {
            string style = (value ?? "None").Trim();
            if (string.Equals(style, "Visible", StringComparison.OrdinalIgnoreCase)) return "Visible";
            if (string.Equals(style, "Annotation", StringComparison.OrdinalIgnoreCase)) return "Annotation";
            return "None";
        }

        /// <summary>comparePreview as auto, true (also always) or false (also never).</summary>
        static string CompareMode(string value)
        {
            string mode = (value ?? "auto").Trim().ToLowerInvariant();
            return mode == "true" || mode == "always" ? "true" : mode == "false" || mode == "never" ? "false" : "auto";
        }

        /// <summary>The tools that are missing, as "name: path".</summary>
        public IEnumerable<string> MissingTools()
        {
            foreach ((string name, string path) in new[] { ("crystalPreview", CrystalPreview), ("boldRender", BoldRender) })
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    yield return name + ": " + (path ?? "(not found)");
                }
            }
        }
    }
}
