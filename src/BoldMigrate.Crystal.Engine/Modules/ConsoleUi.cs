using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace BoldReports.Convertor.CrystalReportToSSRS
{
    /// <summary>
    /// The console: section headings, status lines and prompts on one 2-space margin, and the results table, whose row of
    /// the report that converts is live (spinner, progress bar and time; under the table, the five stages from the Crystal
    /// report analysis to the visual comparison, and what runs now) and becomes its result when it is done. Every phase is still recorded in the report's report.html; --verbose
    /// also prints each phase on its own line, and a console whose output is redirected gets plain lines instead.
    /// </summary>
    /// <remarks>
    /// Non-ASCII characters are written as \u escapes: the harness scripts read `git diff` as cp1252, where their UTF-8
    /// bytes are undefined.
    /// </remarks>
    internal static class ConsoleUi
    {
        static readonly object Gate = new object();

        /// <summary>--verbose: every phase on its own line.</summary>
        public static bool Verbose;

        /// <summary>--progress: the live line even when the output looks redirected (a terminal such as mintty).</summary>
        public static bool ForceLive;

        static bool Live => !Verbose && (ForceLive || !Console.IsOutputRedirected);

        // The console's own writer while Captured redirects Console.Out (the live block keeps drawing on the console).
        static TextWriter _console;

        static TextWriter Out => _console ?? Console.Out;

        /// <summary>The left margin of every line.</summary>
        public const string Margin = "  ";

        /// <summary>
        /// Runs <paramref name="work"/> with everything it writes to Console.Out captured (the engine's progress lines,
        /// which the extraction summary reads) instead of shown; returns the captured text.
        /// </summary>
        public static string Captured(Action work)
        {
            var capture = new StringWriter(CultureInfo.InvariantCulture);
            lock (Gate)
            {
                _console = Console.Out;
                Console.SetOut(capture);
            }
            try
            {
                work();
            }
            finally
            {
                lock (Gate)
                {
                    Console.SetOut(_console);
                    _console = null;
                }
            }
            return capture.ToString();
        }

        /// <summary>The usable width of a line (one less than the window, so a live line never wraps).</summary>
        public static int Width
        {
            get
            {
                try
                {
                    return Console.IsOutputRedirected ? 110 : Math.Max(40, Math.Min(Console.WindowWidth, 170)) - 1;
                }
                catch (Exception)
                {
                    return 110;
                }
            }
        }

        /// <summary>
        /// Widens a console window narrower than the stage row (the five stages' full names on one row), up to the widest
        /// window the screen allows. A terminal that does not let a program size its window (Windows Terminal) keeps its
        /// width; the stage row then continues on a second row.
        /// </summary>
        public static void FitWindow()
        {
            if (Console.IsOutputRedirected)
            {
                return;
            }
            // The margin, five marks, the names, four separators, and the column a live row leaves free.
            int needed = Margin.Length + Stages.Sum(s => s.Length + 2) + 3 * (Stages.Length - 1) + 2;
            try
            {
                int width = Math.Min(needed, Console.LargestWindowWidth);
                if (Console.WindowWidth >= width)
                {
                    return;
                }
                if (Console.BufferWidth < width)
                {
                    Console.BufferWidth = width;
                }
                Console.WindowWidth = width;
            }
            catch (Exception)
            {
                // Not every console lets its window be sized.
            }
        }

        public static void Write(string text, ConsoleColor color, bool newLine = true)
        {
            lock (Gate)
            {
                bool redraw = newLine && _progress != null && Live;
                if (redraw)
                {
                    ClearBlock();
                }
                Paint(text, color);
                if (newLine)
                {
                    Out.WriteLine();
                }
                if (redraw)
                {
                    Reserve();
                    Draw();
                }
            }
        }

        static void Paint(string text, ConsoleColor color)
        {
            ConsoleColor previous = Console.ForegroundColor;
            Console.ForegroundColor = color;
            Out.Write(text);
            Console.ForegroundColor = previous;
        }

        /// <summary>"  Label           value", the value in its colour.</summary>
        public static void Field(string label, string value, ConsoleColor color)
        {
            lock (Gate)
            {
                Paint(Margin + label.PadRight(16), ConsoleColor.Gray);
                Paint(value, color);
                Out.WriteLine();
            }
        }

        // ----- Sections, status lines, hints and prompts ----------------------------------------------------------------

        /// <summary>The mark in front of a status line.</summary>
        public enum Mark { Ok, Fail, Warn, Ask, On, Off }

        static (string glyph, ConsoleColor color) Glyph(Mark mark)
        {
            switch (mark)
            {
                case Mark.Ok: return ("\u2713", ConsoleColor.Green);
                case Mark.Fail: return ("\u2717", ConsoleColor.Red);
                case Mark.Warn: return ("!", ConsoleColor.Yellow);
                case Mark.Ask: return ("?", ConsoleColor.Yellow);
                case Mark.On: return ("\u25CF", ConsoleColor.Green);
                default: return ("\u25CB", ConsoleColor.DarkGray);
            }
        }

        /// <summary>The width of a section heading with its rule.</summary>
        const int SectionWidth = 60;

        /// <summary>A blank line, "  Title  detail" (or "  Title \u2500\u2500\u2500\u2500" without a detail), then a blank line.</summary>
        public static void Section(string title, string detail = null)
        {
            lock (Gate)
            {
                Out.WriteLine();
                Paint(Margin + title, ConsoleColor.Cyan);
                if (detail != null)
                {
                    Paint("  " + detail, ConsoleColor.DarkGray);
                }
                else
                {
                    // Every heading's rule ends at the same column.
                    Paint(" " + new string('\u2500', Math.Max(4, Math.Min(SectionWidth, Width - Margin.Length) - title.Length - 1)), ConsoleColor.DarkGray);
                }
                Out.WriteLine();
                // A blank line between the heading and what it heads.
                Out.WriteLine();
            }
        }

        /// <summary>"  \u2713 Label                 value": the mark, the label in a column of its own, the value in its colour.</summary>
        public static void Status(Mark mark, string label, string value, ConsoleColor color, string note = null)
        {
            (string glyph, ConsoleColor markColor) = Glyph(mark);
            lock (Gate)
            {
                Paint(Margin + glyph + " ", markColor);
                Paint(label.PadRight(StatusLabelWidth), ConsoleColor.Gray);
                Paint(value, color);
                if (note != null)
                {
                    Paint(" \u00B7 " + note, ConsoleColor.DarkGray);
                }
                Out.WriteLine();
            }
        }

        /// <summary>The width of a status line's label.</summary>
        public const int StatusLabelWidth = 23;

        /// <summary>A hint under a status line: indented, wrapped at words to the window.</summary>
        public static void Hint(string text, ConsoleColor color = ConsoleColor.DarkGray)
        {
            lock (Gate)
            {
                foreach (string line in Wrap(text, Width - 4))
                {
                    Paint(Margin + "  " + line, color);
                    Out.WriteLine();
                }
            }
        }

        /// <summary>
        /// A prompt: "  label (hint)  \u203A " with the label padded to <paramref name="labelWidth"/>, so the answers of the
        /// prompts of one section line up.
        /// </summary>
        public static void Prompt(string label, string hint, int labelWidth, string indent = Margin)
        {
            lock (Gate)
            {
                Paint(indent + label, ConsoleColor.White);
                string rest = hint == null ? string.Empty : " (" + hint + ")";
                Paint(rest, ConsoleColor.DarkGray);
                Paint(new string(' ', Math.Max(1, labelWidth - label.Length - rest.Length)) + " \u203A ", ConsoleColor.Cyan);
            }
        }

        /// <summary>
        /// The answer to a prompt. Typed answers end their row with the user's Enter; answers read from a file or a pipe
        /// are written after the prompt, so each question keeps its own row there too.
        /// </summary>
        public static string ReadAnswer()
        {
            string answer = Console.ReadLine();
            if (Console.IsInputRedirected)
            {
                Write(answer ?? string.Empty, ConsoleColor.Gray);
            }
            return answer;
        }

        /// <summary><paramref name="text"/> in lines of at most <paramref name="width"/> characters, broken between words.</summary>
        public static List<string> Wrap(string text, int width)
        {
            width = Math.Max(20, width);
            var lines = new List<string>();
            var line = new StringBuilder();
            foreach (string word in (text ?? string.Empty).Split(' ').Where(w => w.Length > 0))
            {
                if (line.Length > 0 && line.Length + 1 + word.Length > width)
                {
                    lines.Add(line.ToString());
                    line.Clear();
                }
                line.Append(line.Length > 0 ? " " : string.Empty).Append(word);
            }
            if (line.Length > 0 || lines.Count == 0)
            {
                lines.Add(line.ToString());
            }
            return lines;
        }

        public enum State { Ok, Skip, Warn, Fail }

        // ----- The live block of the report being converted -----------------------------------------------------------

        sealed class Progress
        {
            public int Index, Total, Attempt, Frame, Stage = -1, Top;
            public string Name, Detail = "Starting";
            public double Percent, Mark;
            public bool Ai, AiWorking, Multi;
            public DateTime Start = DateTime.Now;
        }

        static Progress _progress;
        static Timer _timer;
        const string Spinner = "|/-\\";

        /// <summary>The stages the live block shows, each named by what it does, from the Crystal report analysis to the visual comparison.</summary>
        internal static readonly string[] Stages = { "Crystal report analysis", "Mapping to RDL", "Check generated RDL", "Generate report snap", "Visual differences" };


        /// <summary>The phases in the order they run: their stage and what the live block says while they run.</summary>
        internal static readonly (string title, int stage, string detail)[] Phases =
        {
            ("Crystal design snapshot", 0, "Reading the report in the Crystal runtime"),
            ("Crystal preview snapshot", 0, "Running the Crystal preview"),
            ("Extract properties", 1, "Extracting the report's properties"),
            ("Map to RDL", 1, "Writing the RDL"),
            ("Expression validation", 2, "Checking the expressions"),
            ("RDL confirmation", 2, "Loading the RDL in Bold Reports"),
            ("Bold designer snapshot", 3, "Opening the report in the Bold Report Designer and Viewer"),
            ("Bold preview snapshot", 3, "Rendering the preview pages in Bold Reports"),
            ("Compare design", 4, "Comparing the design with Crystal"),
            ("Compare preview", 4, "Comparing the preview pages with Crystal"),
        };

        /// <summary>
        /// The block's rows: in the results table, the report's running row, the table's bottom border, a blank line, the
        /// stages and what runs now; without the table, the progress line, the stages and what runs now.
        /// </summary>
        static int BlockRows => _table != null ? 6 : 4;

        /// <summary>A report starts: its live block (or, without one, a plain start line).</summary>
        public static void BeginReport(int index, int total, string name, bool ai)
        {
            lock (Gate)
            {
                _progress = new Progress { Index = index, Total = total, Name = name, Ai = ai };
                if (!Live)
                {
                    if (_table != null)
                    {
                        // Plain output: the report's row is written when it is done.
                        return;
                    }
                    Paint(Margin + Counter(_progress) + name, ConsoleColor.White);
                    Out.WriteLine();
                    return;
                }
                _progress.Multi = CanPosition();
                TryCursor(false);
                Reserve();
                Draw();
            }
            if (Live)
            {
                _timer = new Timer(_ => { lock (Gate) { if (_progress != null) { _progress.Frame++; Draw(); } } }, null, 120, 120);
            }
        }

        /// <summary>The report is done: its live block becomes the result line, with the first reason when it is not 100%.</summary>
        public static void EndReport(JobResult result)
        {
            _timer?.Dispose();
            _timer = null;
            lock (Gate)
            {
                Progress p = _progress ?? new Progress { Index = 1, Total = 1, Name = result.Name };
                if (Live)
                {
                    ClearBlock();
                    TryCursor(true);
                }
                _progress = null;
                string reason = result.Converted ? null : result.Blockers.FirstOrDefault() ?? result.Reasons.FirstOrDefault();
                if (_table != null)
                {
                    // The live block becomes the report's row of the table; its reason is listed under the table.
                    PaintLine(TableRow(ResultCells(result, p.Index, p.Total)));
                    if (reason != null)
                    {
                        _table.Notes.Add((ResultGlyph(result), Number(p.Index, p.Total), Plain(reason), Color(result)));
                    }
                    return;
                }
                int nameWidth = NameWidth();
                Paint(Margin + ResultGlyph(result) + " ", Color(result));
                Paint(Counter(p), ConsoleColor.DarkGray);
                Paint(Fit(result.Name, nameWidth) + "  ", ConsoleColor.White);
                Paint(Status(result).PadRight(14), Color(result));
                Paint(Rate(result).PadLeft(7), Color(result));
                Paint("   " + Clock(result.Elapsed), ConsoleColor.DarkGray);
                Out.WriteLine();
                if (reason != null)
                {
                    Paint(Margin + "    \u2514 " + Fit(Plain(reason), Width - 8, false), ConsoleColor.DarkGray);
                    Out.WriteLine();
                }
            }
        }

        /// <summary>A phase that is running: the live block shows it (with --verbose, its line is completed by <see cref="Phase"/>).</summary>
        public static void Running(string number, string title)
        {
            if (Verbose)
            {
                if (!Console.IsOutputRedirected)
                {
                    lock (Gate)
                    {
                        Paint((Margin + number + " " + title + " ").PadRight(44, '.') + " ...\r", ConsoleColor.DarkGray);
                    }
                }
                return;
            }
            Advance(number, title, false);
        }

        /// <summary>A phase is done: its own line with --verbose; otherwise the live block moves on.</summary>
        public static void Phase(string number, string title, State state, string detail)
        {
            if (Verbose || _progress == null)
            {
                lock (Gate)
                {
                    Paint((Margin + number + " " + title + " ").PadRight(44, '.') + " ", ConsoleColor.Gray);
                    ConsoleColor color = state == State.Ok ? ConsoleColor.Green : state == State.Skip ? ConsoleColor.DarkYellow : state == State.Warn ? ConsoleColor.Yellow : ConsoleColor.Red;
                    Paint(state.ToString().ToUpperInvariant().PadRight(6), color);
                    Paint(" " + detail, ConsoleColor.Gray);
                    Out.WriteLine();
                }
                return;
            }
            Advance(number, title, true);
        }

        /// <summary>
        /// Moves the live block to a phase: a running phase is shown, and a finished one shows the phase after it (the
        /// phases that only report their end are shown while they run). The static conversion fills the bar (three
        /// quarters of it when the AI assistant is on); AI fix n then fills half of what is left, so the bar never goes back.
        /// </summary>
        static void Advance(string number, string title, bool done)
        {
            lock (Gate)
            {
                Progress p = _progress;
                if (p == null)
                {
                    return;
                }
                number = number.Trim();
                Match attempt = Regex.Match(title, @"^Attempt (\d+)");
                if (number == "AI")
                {
                    if (attempt.Success)
                    {
                        p.Attempt = int.Parse(attempt.Groups[1].Value, CultureInfo.InvariantCulture);
                        p.Mark = 0;
                        (double s, double w) = Band(p);
                        p.Percent = Math.Max(p.Percent, done ? s + w : s);
                        p.AiWorking = !done;
                        p.Detail = done ? "Measuring AI fix " + p.Attempt : "The AI assistant is preparing fixes";
                    }
                    else
                    {
                        p.Percent = Math.Max(p.Percent, 99);
                        p.AiWorking = false;
                        p.Stage = Stages.Length - 1;
                        p.Detail = "Keeping the best attempt";
                    }
                    Draw();
                    return;
                }
                double index = number == "1." ? 0 : number == "2." ? 1 : number == "3." ? 2 : number == "4." ? 3 : number == "5." ? 4 : number == "6." ? 5 : number == "7." ? 6
                    : number == "8." ? 7 : title.StartsWith("Bold preview", StringComparison.Ordinal) ? 6.5 : 7.5;
                p.Mark = Math.Max(p.Mark, index + (done ? 1 : 0));
                (double start, double width) = Band(p);
                p.Percent = Math.Max(p.Percent, start + width * Math.Min(8, p.Mark) / 8);
                int phase = Array.FindIndex(Phases, f => f.title == title);
                if (phase >= 0)
                {
                    int shown = done ? Math.Min(phase + 1, Phases.Length - 1) : phase;
                    p.AiWorking = false;
                    p.Stage = Phases[shown].stage;
                    p.Detail = Phases[shown].detail;
                }
                Draw();
            }
        }

        static (double start, double width) Band(Progress p) =>
            !p.Ai ? (0, 100) : p.Attempt == 0 ? (0, 75) : (75 + 25 * (1 - Math.Pow(0.5, p.Attempt - 1)), 25 * Math.Pow(0.5, p.Attempt));

        /// <summary>A coloured run of text on a line of the live block.</summary>
        struct Run
        {
            public string Text;
            public ConsoleColor Color;
            public Run(string text, ConsoleColor color) { Text = text; Color = color; }
        }

        /// <summary>The progress line: spinner, counter, name, bar, percent and time. The time is never cut: the bar shrinks first, then the name.</summary>
        static List<Run> ProgressLine(Progress p, int width)
        {
            string percent = ((int)Math.Min(100, p.Percent)).ToString(CultureInfo.InvariantCulture).PadLeft(3) + "%";
            string clock = Clock(DateTime.Now - p.Start);
            string counter = Counter(p);
            int nameWidth = NameWidth();
            int Fixed(int name) => Margin.Length + 2 + counter.Length + name + 2 + 2 + percent.Length + 3 + clock.Length;
            int bar = Math.Min(28, width - Fixed(nameWidth));
            if (bar < 8)
            {
                nameWidth = Math.Max(8, nameWidth - (8 - bar));
                bar = Math.Max(4, width - Fixed(nameWidth));
            }
            int filled = (int)Math.Floor(Math.Min(100, p.Percent) / 100 * bar);
            return new List<Run>
            {
                new Run(Margin + Spinner[p.Frame % Spinner.Length] + " ", ConsoleColor.Cyan),
                new Run(counter, ConsoleColor.DarkGray),
                new Run(Fit(p.Name, nameWidth) + "  ", ConsoleColor.White),
                new Run(new string('\u2588', filled), ConsoleColor.Green),
                new Run(new string('\u2591', bar - filled) + "  ", ConsoleColor.DarkGray),
                new Run(percent + "   ", ConsoleColor.White),
                new Run(clock, ConsoleColor.DarkGray),
            };
        }

        /// <summary>
        /// The stages: "(done) Crystal report analysis > (current) Mapping to RDL > (to come) Check generated RDL ..." (done green
        /// with a tick, current cyan with a dot, to come grey with a circle), always with their full names: on one row where the
        /// window is wide enough, otherwise continued on a second row after a separator. Only a window too narrow for two rows
        /// gets the current stage alone, "2/5 Mapping to RDL".
        /// </summary>
        static List<List<Run>> StageLines(Progress p, int width)
        {
            // Under the table the rows start at the table's left edge; without it, under the progress line's name.
            string indent = Margin + (_table != null ? string.Empty : "  ");
            var segments = new List<List<Run>>();
            if (p.Attempt > 0 && !p.AiWorking)
            {
                segments.Add(new List<Run> { new Run("AI fix " + p.Attempt + "  \u00B7  ", ConsoleColor.Cyan) });
            }
            for (int s = 0; s < Stages.Length; s++)
            {
                bool doneStage = p.AiWorking || s < p.Stage;
                bool current = !p.AiWorking && s == p.Stage;
                var segment = new List<Run> { new Run((doneStage ? "\u2713 " : current ? "\u25CF " : "\u25CB ") + Stages[s], doneStage ? ConsoleColor.Green : current ? ConsoleColor.Cyan : ConsoleColor.DarkGray) };
                if (s < Stages.Length - 1 || p.AiWorking)
                {
                    segment.Add(new Run(" \u203A ", ConsoleColor.DarkGray));
                }
                segments.Add(segment);
            }
            if (p.AiWorking)
            {
                segments.Add(new List<Run> { new Run("\u25CF AI fix " + p.Attempt, ConsoleColor.Cyan) });
            }
            // A continued row starts under the first name (after its mark).
            var lines = new List<List<Run>>();
            var line = new List<Run> { new Run(indent, ConsoleColor.Gray) };
            int length = indent.Length;
            foreach (List<Run> segment in segments)
            {
                int size = segment.Sum(r => r.Text.Length);
                if (length + size - 1 > width && line.Count > 1)
                {
                    lines.Add(line);
                    line = new List<Run> { new Run(indent + "  ", ConsoleColor.Gray) };
                    length = indent.Length + 2;
                }
                line.AddRange(segment);
                length += size;
            }
            lines.Add(line);
            if (lines.Count <= 2 && lines.All(l => l.Sum(r => r.Text.Length) - 1 <= width))
            {
                return lines;
            }
            string folded = p.AiWorking ? "AI fix " + p.Attempt
                : p.Stage < 0 ? "Starting"
                : (p.Stage + 1).ToString(CultureInfo.InvariantCulture) + "/" + Stages.Length.ToString(CultureInfo.InvariantCulture) + " " + Stages[p.Stage] +
                  (p.Attempt > 0 ? "  \u00B7  AI fix " + p.Attempt : string.Empty);
            return new List<List<Run>> { new List<Run> { new Run(indent + Fit(folded, width - indent.Length, false), ConsoleColor.Cyan) } };
        }

        static void Draw()
        {
            Progress p = _progress;
            if (p == null || !Live)
            {
                return;
            }
            int width = Width;
            if (!p.Multi)
            {
                // One line (a console the cursor cannot be moved in): the progress line, then the stage and what runs now.
                List<Run> line = ProgressLine(p, width - 24);
                int used = line.Sum(r => r.Text.Length);
                string stage = p.Stage < 0 ? string.Empty : (p.Stage + 1).ToString(CultureInfo.InvariantCulture) + "/" + Stages.Length.ToString(CultureInfo.InvariantCulture) + " " + Stages[p.Stage] + " \u00B7 ";
                line.Add(new Run("  " + Fit(stage + p.Detail, Math.Max(0, width - used - 2)), ConsoleColor.Gray));
                Out.Write("\r");
                line.ForEach(r => Paint(r.Text, r.Color));
                return;
            }
            var rows = new List<List<Run>>();
            if (_table != null)
            {
                rows.Add(TableRow(RunningCells(p)));
                rows.Add(new List<Run> { new Run(Border('\u2514', '\u2534', '\u2518'), ConsoleColor.DarkGray) });
                rows.Add(new List<Run>());
                rows.AddRange(StageLines(p, width));
                rows.Add(new List<Run> { new Run(Margin + Fit(p.Detail + "\u2026", width - Margin.Length, false), ConsoleColor.DarkGray) });
            }
            else
            {
                rows.Add(ProgressLine(p, width));
                rows.AddRange(StageLines(p, width));
                rows.Add(new List<Run> { new Run(Margin + "    " + Fit(p.Detail + "\u2026", width - 6, false), ConsoleColor.DarkGray) });
            }
            while (rows.Count < BlockRows)
            {
                rows.Add(new List<Run>());
            }
            try
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    Console.SetCursorPosition(0, p.Top + i);
                    int length = 0;
                    foreach (Run run in rows[i])
                    {
                        string text = length + run.Text.Length > width ? run.Text.Substring(0, Math.Max(0, width - length)) : run.Text;
                        Paint(text, run.Color);
                        length += text.Length;
                    }
                    Out.Write(new string(' ', Math.Max(0, width - length)));
                }
            }
            catch (Exception)
            {
                // The window was resized or the cursor cannot be moved: the block is drawn on one line from now on.
                p.Multi = false;
            }
        }

        /// <summary>Makes room for the live block below the cursor (scrolling when it is at the bottom) and notes its first row.</summary>
        static void Reserve()
        {
            Progress p = _progress;
            if (p == null || !p.Multi)
            {
                return;
            }
            try
            {
                Out.Write(new string('\n', BlockRows));
                p.Top = Math.Max(0, Console.CursorTop - BlockRows);
            }
            catch (Exception)
            {
                p.Multi = false;
            }
        }

        /// <summary>Blanks the live block and puts the cursor at its first row (or blanks the one live line).</summary>
        static void ClearBlock()
        {
            Progress p = _progress;
            if (p == null || !p.Multi)
            {
                Clear();
                return;
            }
            try
            {
                for (int i = 0; i < BlockRows; i++)
                {
                    Console.SetCursorPosition(0, p.Top + i);
                    Out.Write(new string(' ', Width));
                }
                Console.SetCursorPosition(0, p.Top);
            }
            catch (Exception)
            {
                Clear();
            }
        }

        static bool CanPosition()
        {
            if (Console.IsOutputRedirected)
            {
                return false;
            }
            try
            {
                return Console.CursorTop >= 0 && Console.BufferWidth > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        static void Clear() => Out.Write("\r" + new string(' ', Width) + "\r");

        static void TryCursor(bool visible)
        {
            try
            {
                Console.CursorVisible = visible;
            }
            catch (Exception)
            {
                // Not every console lets the cursor be hidden.
            }
        }

        /// <summary>A step outside a report (the AI assessment): a spinner until <paramref name="work"/> returns.</summary>
        public static T Busy<T>(string text, Func<T> work)
        {
            if (!Live)
            {
                Write(Margin + text + " ...", ConsoleColor.Gray);
                return work();
            }
            DateTime start = DateTime.Now;
            int frame = 0;
            bool done = false;
            void Tick()
            {
                lock (Gate)
                {
                    if (done)
                    {
                        return;
                    }
                    Out.Write("\r");
                    Paint(Margin + Spinner[frame++ % Spinner.Length] + " ", ConsoleColor.Cyan);
                    Paint(Fit(text, Width - 14) + "  ", ConsoleColor.Gray);
                    Paint(Clock(DateTime.Now - start), ConsoleColor.DarkGray);
                }
            }
            TryCursor(false);
            Tick();
            using (new Timer(_ => Tick(), null, 120, 120))
            {
                try
                {
                    return work();
                }
                finally
                {
                    lock (Gate)
                    {
                        // A tick still on its way must not draw the line again.
                        done = true;
                        Clear();
                    }
                    TryCursor(true);
                }
            }
        }

        // ----- Results ----------------------------------------------------------------------------------------------------

        public static string Status(JobResult r) => r.Converted ? "Converted" : r.Accepted ? "Accepted" : r.Verdict == "FAILED" ? "Failed" : "Needs review";

        /// <summary>The mark of a report's result line: \u2713 converted or accepted, ! needs review, \u2717 failed.</summary>
        public static string ResultGlyph(JobResult r) => r.Converted || r.Accepted ? "\u2713" : r.Verdict == "FAILED" ? "\u2717" : "!";

        /// <summary>The report's conversion rate (its measured success rate), or "-" when no RDL was written.</summary>
        public static string Rate(JobResult r) => r.RdlFiles.Count == 0 ? "-" : JobResult.Percent(r.SuccessRate);

        public static ConsoleColor Color(JobResult r) => r.Converted ? ConsoleColor.Green : r.Accepted ? ConsoleColor.Cyan : r.Verdict == "FAILED" ? ConsoleColor.Red : ConsoleColor.Yellow;

        public static string Clock(TimeSpan time) =>
            time.TotalHours >= 1 ? ((int)time.TotalHours).ToString(CultureInfo.InvariantCulture) + ":" + time.ToString("mm\\:ss", CultureInfo.InvariantCulture)
                : time.ToString("mm\\:ss", CultureInfo.InvariantCulture);

        /// <summary>A bar of <paramref name="width"/> cells filled to <paramref name="rate"/> (0..1).</summary>
        public static void Bar(double rate, int width, ConsoleColor color)
        {
            int filled = (int)Math.Floor(Math.Max(0, Math.Min(1, rate)) * width + 1e-9);
            lock (Gate)
            {
                Paint(new string('\u2588', filled), color);
                Paint(new string('\u2591', width - filled), ConsoleColor.DarkGray);
            }
        }

        /// <summary>
        /// A boxed table: the header row, then one row per entry; <paramref name="right"/> marks the right-aligned
        /// columns and <paramref name="color"/> gives a cell's colour.
        /// </summary>
        public static void Table(string[] headers, List<string[]> rows, bool[] right, Func<int, int, ConsoleColor> color)
        {
            int[] widths = headers.Select((h, c) => Math.Max(h.Length, rows.Select(r => r[c].Length).DefaultIfEmpty(0).Max())).ToArray();
            int total = widths.Sum() + 3 * widths.Length + 1;
            int widest = Array.IndexOf(widths, widths.Max());
            if (total > Width - 2)
            {
                widths[widest] = Math.Max(10, widths[widest] - (total - (Width - 2)));
            }
            string Border(char left, char middle, char end) => Margin + left + string.Join(middle.ToString(), widths.Select(w => new string('\u2500', w + 2))) + end;
            lock (Gate)
            {
                Paint(Border('\u250C', '\u252C', '\u2510'), ConsoleColor.DarkGray);
                Out.WriteLine();
                Row(headers, (r, c) => ConsoleColor.Cyan, -1);
                Paint(Border('\u251C', '\u253C', '\u2524'), ConsoleColor.DarkGray);
                Out.WriteLine();
                for (int i = 0; i < rows.Count; i++)
                {
                    Row(rows[i], color, i);
                }
                Paint(Border('\u2514', '\u2534', '\u2518'), ConsoleColor.DarkGray);
                Out.WriteLine();
            }

            void Row(string[] cells, Func<int, int, ConsoleColor> cellColor, int row)
            {
                Paint(Margin + "\u2502", ConsoleColor.DarkGray);
                for (int c = 0; c < cells.Length; c++)
                {
                    string text = Fit(cells[c], widths[c], false);
                    Paint(" " + (right[c] && row >= 0 ? text.PadLeft(widths[c]) : text.PadRight(widths[c])) + " ", cellColor(row, c));
                    Paint("\u2502", ConsoleColor.DarkGray);
                }
                Out.WriteLine();
            }
        }

        // ----- The results table, filled in while the reports convert --------------------------------------------------

        /// <summary>The results table being filled in: its column widths and the reasons listed under it.</summary>
        sealed class ResultsTable
        {
            public int[] Widths;
            public bool Ai;
            public readonly List<(string glyph, string number, string reason, ConsoleColor color)> Notes = new List<(string, string, string, ConsoleColor)>();
        }

        static ResultsTable _table;

        /// <summary>The results table's columns (with the AI assistant, also the attempt kept).</summary>
        public static string[] TableHeaders(bool ai) =>
            ai ? new[] { "#", "Reports (.rpt)", "Status", "Conversion %", "Time", "AI" } : new[] { "#", "Reports (.rpt)", "Status", "Conversion %", "Time" };

        /// <summary>
        /// The results table starts (not with --verbose, whose phase lines would break into it; the table is then printed
        /// at the end): its top border and header. Each report then fills in its row: while it converts, its running row
        /// with the stages under the table; when it is done, its result. <see cref="EndTable"/> closes it.
        /// </summary>
        /// <returns>False when the table is printed at the end instead.</returns>
        public static bool BeginTable(IList<string> names, bool ai)
        {
            if (Verbose)
            {
                return false;
            }
            string[] headers = TableHeaders(ai);
            int digits = names.Count.ToString(CultureInfo.InvariantCulture).Length;
            int[] widths =
            {
                2 + 2 * digits + 1,
                Math.Max(headers[1].Length, names.Select(n => n.Length).DefaultIfEmpty(0).Max()),
                "Needs review".Length,
                headers[3].Length,
                5,
                "not needed".Length,
            };
            widths = widths.Take(headers.Length).ToArray();
            int total = Margin.Length + widths.Sum() + 3 * widths.Length + 1;
            if (total > Width)
            {
                widths[1] = Math.Max(10, widths[1] - (total - Width));
            }
            lock (Gate)
            {
                _table = new ResultsTable { Widths = widths, Ai = ai };
                PaintLine(new List<Run> { new Run(Border('\u250C', '\u252C', '\u2510'), ConsoleColor.DarkGray) });
                PaintLine(TableRow(headers.Select(h => new List<Run> { new Run(h, ConsoleColor.Cyan) }).ToArray()));
                PaintLine(new List<Run> { new Run(Border('\u251C', '\u253C', '\u2524'), ConsoleColor.DarkGray) });
            }
            return true;
        }

        /// <summary>The results table ends: its bottom border, then the reason of each report that is not converted.</summary>
        public static void EndTable()
        {
            lock (Gate)
            {
                if (_table == null)
                {
                    return;
                }
                PaintLine(new List<Run> { new Run(Border('\u2514', '\u2534', '\u2518'), ConsoleColor.DarkGray) });
                foreach ((string glyph, string number, string reason, ConsoleColor color) in _table.Notes)
                {
                    string head = Margin + "  " + glyph + " " + number + "  ";
                    Paint(head, color);
                    Paint(Fit(reason, Width - head.Length, false), ConsoleColor.DarkGray);
                    Out.WriteLine();
                }
                _table = null;
            }
        }

        /// <summary>"1/2": a report's place in the batch.</summary>
        static string Number(int index, int total) => index.ToString(CultureInfo.InvariantCulture) + "/" + total.ToString(CultureInfo.InvariantCulture);

        /// <summary>The kept attempt of the AI assistant, for the AI column: not needed, no gain, attempt n, or "-".</summary>
        public static string AiCell(JobResult r)
        {
            AttemptRecord kept = r.Attempts.FirstOrDefault(a => a.Chosen);
            return r.Attempts.Count <= 1 ? (r.Converted ? "not needed" : "-") : kept == null || kept.Label == "static conversion" ? "no gain" : kept.Label.Replace("AI attempt", "attempt");
        }

        /// <summary>A finished report's row: mark and number, name, status, conversion rate, time (and the AI attempt kept).</summary>
        static List<Run>[] ResultCells(JobResult r, int index, int total)
        {
            int[] w = _table.Widths;
            ConsoleColor color = Color(r);
            var cells = new List<List<Run>>
            {
                new List<Run> { new Run(ResultGlyph(r) + " ", color), new Run(Number(index, total).PadRight(w[0] - 2), ConsoleColor.DarkGray) },
                Cell(r.Name, w[1], false, ConsoleColor.White),
                Cell(Status(r), w[2], false, color),
                Cell(Rate(r), w[3], true, color),
                Cell(Clock(r.Elapsed), w[4], true, ConsoleColor.Gray),
            };
            if (_table.Ai)
            {
                cells.Add(Cell(AiCell(r), w[5], false, ConsoleColor.Gray));
            }
            return cells.ToArray();
        }

        /// <summary>The running report's row: spinner and number, name, progress bar, percent, time (and the AI fix running).</summary>
        static List<Run>[] RunningCells(Progress p)
        {
            int[] w = _table.Widths;
            int filled = (int)Math.Floor(Math.Min(100, p.Percent) / 100 * w[2]);
            var cells = new List<List<Run>>
            {
                new List<Run> { new Run(Spinner[p.Frame % Spinner.Length] + " ", ConsoleColor.Cyan), new Run(Number(p.Index, p.Total).PadRight(w[0] - 2), ConsoleColor.DarkGray) },
                Cell(p.Name, w[1], false, ConsoleColor.White),
                new List<Run> { new Run(new string('\u2588', filled), ConsoleColor.Green), new Run(new string('\u2591', w[2] - filled), ConsoleColor.DarkGray) },
                Cell(((int)Math.Min(100, p.Percent)).ToString(CultureInfo.InvariantCulture) + "%", w[3], true, ConsoleColor.White),
                Cell(Clock(DateTime.Now - p.Start), w[4], true, ConsoleColor.Gray),
            };
            if (_table.Ai)
            {
                cells.Add(Cell(p.Attempt > 0 ? "fix " + p.Attempt : string.Empty, w[5], false, ConsoleColor.Cyan));
            }
            return cells.ToArray();
        }

        /// <summary>A cell's text in its column's width: cut with "...", padded on the right or, for numbers, on the left.</summary>
        static List<Run> Cell(string text, int width, bool right, ConsoleColor color)
        {
            string fitted = Fit(text, width, false);
            return new List<Run> { new Run(right ? fitted.PadLeft(width) : fitted.PadRight(width), color) };
        }

        /// <summary>"  \u2502 cell \u2502 cell \u2502": a row of the results table.</summary>
        static List<Run> TableRow(List<Run>[] cells)
        {
            var runs = new List<Run> { new Run(Margin + "\u2502", ConsoleColor.DarkGray) };
            for (int c = 0; c < cells.Length; c++)
            {
                int length = cells[c].Sum(r => r.Text.Length);
                runs.Add(new Run(" ", ConsoleColor.Gray));
                runs.AddRange(cells[c]);
                runs.Add(new Run(new string(' ', Math.Max(0, _table.Widths[c] - length)) + " ", ConsoleColor.Gray));
                runs.Add(new Run("\u2502", ConsoleColor.DarkGray));
            }
            return runs;
        }

        /// <summary>A border of the results table: "\u250C\u2500\u2500\u2500\u252C\u2500\u2500\u2500\u2510", "\u251C\u2500\u2500\u2500\u253C\u2500\u2500\u2500\u2524" or "\u2514\u2500\u2500\u2500\u2534\u2500\u2500\u2500\u2518".</summary>
        static string Border(char left, char middle, char end) =>
            Margin + left + string.Join(middle.ToString(), _table.Widths.Select(w => new string('\u2500', w + 2))) + end;

        static void PaintLine(List<Run> runs)
        {
            runs.ForEach(r => Paint(r.Text, r.Color));
            Out.WriteLine();
        }

        /// <summary>
        /// <paramref name="text"/> in <paramref name="width"/> characters: padded, or cut with "...", at the end (a name)
        /// or, for a path, at the start.
        /// </summary>
        public static string Fit(string text, int width, bool pad = true)
        {
            width = Math.Max(0, width);
            text = text ?? string.Empty;
            if (text.Length > width)
            {
                text = width <= 3 ? text.Substring(0, width) : text.Substring(0, width - 3) + "...";
            }
            return pad ? text.PadRight(width) : text;
        }

        public static string FitPath(string path, int width) => path == null || path.Length <= width ? path : "..." + path.Substring(path.Length - (width - 3));

        /// <summary>A reason on one line: its first part (a stack trace or a second error left out), spaces collapsed.</summary>
        static string Plain(string text)
        {
            string first = (text ?? string.Empty).Split(new[] { " | ", "\n" }, StringSplitOptions.None)[0];
            return Regex.Replace(first, @"\s+", " ").Trim();
        }

        static string Counter(Progress p) => p.Total > 1 ? "[" + p.Index + "/" + p.Total + "] " : string.Empty;

        static int NameWidth() => Math.Max(14, Math.Min(32, Width / 4));
    }
}
