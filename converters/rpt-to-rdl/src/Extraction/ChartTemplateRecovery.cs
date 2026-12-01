using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Xml.Linq;

namespace BoldReports.Convertor.CrystalReportToSSRS.Extraction
{
    /// <summary>
    /// Recovers chart formatting that neither public Crystal API exposes (the RAS chart style's Template is empty): each
    /// chart's template is a Three D Graphics "TIFFGRAPH" document, stored encrypted in the .rpt. The legacy print engine
    /// (crpe32.dll) hands it to the chart engine as an in-memory file: its imports of the chart engine's RAM-file
    /// functions are hooked in this process, so asking for a chart's template (PEGetGraphTemplate) lets us read the plain
    /// document as the engine saves it.
    /// </summary>
    /// <remarks>
    /// The document is a list of records (tag u16, length u16, payload; the engine's saves put "MRET" before each record
    /// and end with tag 9999). Area-colour records (tag 9001) carry an index, an
    /// object id and an RGB16 colour (each component's high byte is the 8-bit value). Object 2132 is the series riser
    /// colour, one record per series; this was verified by rendering a chart with these records changed. The other
    /// settings read are listed on <see cref="Decode"/>. The work runs in a child process and is written to
    /// &lt;name&gt;.charts.xml, which the XML export merges into the chart items.
    /// </remarks>
    internal static class ChartTemplateRecovery
    {
        public const string ChildSwitch = "--recover-charts";

        const int AreaColorTag = 9001, LineShapeTag = 9003, FontTag = 9008, TextTag = 9017, AxisTag = 6060, NumberFormatTag = 6050, DataTextTag = 2130;
        const int SeriesRiserObject = 2132;
        const int NoFill = 9999;
        const int AreaTable = 2007, ChartBackgroundArea = 1, LegendArea = 2, PlotAreaArea = 3;
        const int LineTable = 2011, ValueGridLine = 5, PlotAreaBorderLine = 21, CategoryGridLine = 25, LegendBorderLine = 35;
        const int CategoryLabelText = 2018, DataLabelText = 2024, ValueLabelText = 2026, FontTable = 1021;
        const int ValueAxis = 2061, CategoryAxis = 2064, DataLabelFormat = 6057;

        /// <summary>Runs the recovery for one report in a child process. Returns the result file, or null.</summary>
        public static string Run(string rptPath, string baseName, IEnumerable<string> subreports, List<string> errors)
        {
            string output = baseName + ".charts.xml";
            string list = baseName + ".charts.subreports.txt";
            try
            {
                File.WriteAllLines(list, subreports);
                string exe = RecoveryHost.Executable;
                var start = new ProcessStartInfo(exe, ChildSwitch + " \"" + rptPath + "\" \"" + output + "\" \"" + list + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using (Process process = Process.Start(start))
                {
                    string stdout = process.StandardOutput.ReadToEnd();
                    string stderr = process.StandardError.ReadToEnd();
                    if (!process.WaitForExit(300000))
                    {
                        process.Kill();
                        errors.Add("chart template recovery timed out");
                        return null;
                    }
                    foreach (string line in (stdout + stderr).Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("!", StringComparison.Ordinal)))
                    {
                        errors.Add("chart template recovery: " + line.Substring(1).Trim());
                    }
                }
                return File.Exists(output) ? output : null;
            }
            catch (Exception ex)
            {
                errors.Add("chart template recovery: " + ex.Message);
                return null;
            }
            finally
            {
                try { File.Delete(list); } catch (Exception) { }
            }
        }

        // ----- Child process -------------------------------------------------------------------------------------------

        const string Pe = "crpe32.dll";
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetDllDirectory(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll")] static extern bool VirtualProtect(IntPtr address, UIntPtr size, uint protect, out uint old);
        [DllImport("ole32.dll")] static extern int CoInitializeEx(IntPtr reserved, int model);
        [DllImport(Pe)] static extern short PEOpenEngine();
        [DllImport(Pe)] static extern void PECloseEngine();
        [DllImport(Pe, CharSet = CharSet.Unicode)] static extern short PEOpenPrintJobW(string path);
        [DllImport(Pe)] static extern short PEClosePrintJob(short job);
        [DllImport(Pe, CharSet = CharSet.Unicode)] static extern short PEOpenSubreportW(short job, string name);
        [DllImport(Pe)] static extern short PEGetNSections(short job);
        [DllImport(Pe)] static extern short PEGetSectionCode(short job, short sectionN);
        [DllImport(Pe)] static extern short PEGetGraphTemplate(short job, short section, short graphN, IntPtr data, IntPtr size);
        [DllImport(Pe)] static extern void PEFreeGraphTemplate(IntPtr template);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate IntPtr RamFunction(IntPtr a, IntPtr b, IntPtr c, IntPtr d);

        static readonly List<RamFunction> Hooks = new List<RamFunction>();
        static RamFunction _getBuffer;
        static IntPtr _lastRamFile;
        static byte[] _saved;

        /// <summary>Entry point of the child process: <c>--recover-charts &lt;rpt&gt; &lt;out.xml&gt; &lt;subreports.txt&gt;</c>.</summary>
        public static int Child(string rptPath, string outputPath, string subreportList)
        {
            string directory = Path.GetDirectoryName(CrystalRuntime.NativeEngineLocation() ?? string.Empty);
            if (!string.IsNullOrEmpty(directory))
            {
                SetDllDirectory(directory);
            }
            _ = CoInitializeEx(IntPtr.Zero, 2); // S_OK, S_FALSE (already initialised) and RPC_E_CHANGED_MODE all leave the thread usable
            if (PEOpenEngine() == 0)
            {
                Console.WriteLine("! the Crystal print engine did not open");
                return 2;
            }
            var root = new XElement("ChartTemplates");
            try
            {
                if (!HookRamFiles())
                {
                    Console.WriteLine("! the print engine's chart-engine imports were not found");
                    return 3;
                }
                short job = PEOpenPrintJobW(rptPath);
                if (job == 0)
                {
                    Console.WriteLine("! the print engine did not open the report");
                    return 4;
                }
                try
                {
                    ReadCharts(job, "(main)", root);
                    foreach (string name in File.ReadAllLines(subreportList).Where(n => n.Length > 0))
                    {
                        short sub = PEOpenSubreportW(job, name);
                        if (sub != 0)
                        {
                            ReadCharts(sub, name, root);
                        }
                    }
                }
                finally
                {
                    PEClosePrintJob(job);
                }
            }
            finally
            {
                PECloseEngine();
            }
            new XDocument(root).Save(outputPath);
            return 0;
        }

        /// <summary>Every chart of a report: for each section, graph 0, 1, … until the engine has no more.</summary>
        static void ReadCharts(short job, string report, XElement root)
        {
            IntPtr data = Marshal.AllocHGlobal(16), size = Marshal.AllocHGlobal(16);
            try
            {
                short sections = PEGetNSections(job);
                for (short n = 0; n < sections; n++)
                {
                    short code = PEGetSectionCode(job, n);
                    for (short graph = 0; graph < 100; graph++)
                    {
                        Marshal.WriteInt64(data, 0);
                        Marshal.WriteInt64(size, 0);
                        _saved = null;
                        if (PEGetGraphTemplate(job, code, graph, data, size) == 0)
                        {
                            break;
                        }
                        IntPtr encrypted = Marshal.ReadIntPtr(data);
                        if (encrypted != IntPtr.Zero)
                        {
                            PEFreeGraphTemplate(encrypted);
                        }
                        var chart = new XElement("ChartTemplate",
                            new XAttribute("report", report),
                            // Section codes are WORDs (report footer 48000 reads as a negative short).
                            new XAttribute("section", ((ushort)code).ToString(CultureInfo.InvariantCulture)),
                            new XAttribute("index", graph.ToString(CultureInfo.InvariantCulture)));
                        if (_saved == null)
                        {
                            chart.Add(new XElement("Note", "the chart engine did not save the template"));
                        }
                        else
                        {
                            Decode(_saved, chart);
                        }
                        root.Add(chart);
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(data);
                Marshal.FreeHGlobal(size);
            }
        }

        /// <summary>
        /// Reads the chart engine's graph type, the series colours and the chart settings the mapper uses from a plain
        /// TIFFGRAPH document. Each setting becomes a Setting element (name, value); a setting whose record is missing
        /// is not written.
        /// </summary>
        /// <remarks>
        /// What each record holds was found by changing one record of the template the print engine loads for a render
        /// and comparing Crystal's preview, and by saving reports whose chart style was changed through the RAS:
        /// <list type="bullet">
        /// <item>area colours (9001, length 16: index, object, -, -, fill code, RGB16): object 2007 index 1 is the chart
        /// background, 2 the legend, 3 the plot area; fill code 9999 is "no fill";</item>
        /// <item>line colours (9001) and line shapes (9003, length 12: index, object, -, style, width in 1/100 pt) of
        /// object 2011: index 5 the value grid lines, 21 the plot area border, 25 the category grid lines, 35 the legend
        /// border; colour fill code 9999 is "no line", style 0 solid, 1 dashed, 2 dotted, 3 dash-dot, 4 dash-dot-dot;</item>
        /// <item>text (9017, length 48): field 12 is the orientation (0 horizontal, 2 stacked, 8 90°, 16 180°, 32 270°,
        /// 64 45°, 128 -45°) of object 2018 (category labels) and 2026 (value labels); field 2 is the font (9008 records of
        /// object 1021: index, object, name in UTF-16) and field 4 the size (1/32767 of the chart height) of object 2024
        /// (data labels), whose colour is its 9001 record;</item>
        /// <item>axes (6060, length 132): field 2 of object 2061 (value axis) and 2064 (category axis) has flag 4 for major
        /// and flag 8 for minor grid lines;</item>
        /// <item>data labels (2130, length 2): flag 1 shows the value, flag 2 the series label (Crystal's "show label");
        /// their number format is the 6050 record of object 6057, all zero when none is set (the general number).</item>
        /// </list>
        /// </remarks>
        internal static void Decode(byte[] d, XElement chart)
        {
            if (d.Length < 0x104 || d[0] != (byte)'T')
            {
                chart.Add(new XElement("Note", "not a TIFFGRAPH document"));
                return;
            }
            var colors = new SortedDictionary<int, string>();
            var areas = new Dictionary<int, string>();
            var lineColors = new Dictionary<int, string>();
            var lineShapes = new Dictionary<int, (int style, int width)>();
            var angles = new Dictionary<int, string>();
            var axisFlags = new Dictionary<int, int>();
            var fonts = new Dictionary<int, string>();
            int? dataFlags = null, labelFont = null, labelSize = null;
            string labelColor = null, labelFormat = null;
            int i = 0x100;
            while (i + 4 <= d.Length)
            {
                // The engine's own saves put an "MRET" marker before each record; stored templates do not.
                if (d[i] == (byte)'M' && d[i + 1] == (byte)'R' && d[i + 2] == (byte)'E' && d[i + 3] == (byte)'T')
                {
                    i += 4;
                    continue;
                }
                int tag = BitConverter.ToUInt16(d, i), length = BitConverter.ToUInt16(d, i + 2);
                if (i + 4 + length > d.Length || tag == 9999)
                {
                    break;
                }
                int start = i + 4;
                int Field(int n) => BitConverter.ToUInt16(d, start + 2 * n);
                if (tag == AreaColorTag && length == 16)
                {
                    string color = string.Format(CultureInfo.InvariantCulture, "#{0:x2}{1:x2}{2:x2}", d[start + 11], d[start + 13], d[start + 15]);
                    string fill = Field(4) == NoFill ? "None" : color;
                    switch (Field(1))
                    {
                        case SeriesRiserObject: colors[Field(0)] = color; break;
                        case AreaTable: areas[Field(0)] = fill; break;
                        case LineTable: lineColors[Field(0)] = fill; break;
                        case DataLabelText: labelColor = color; break;
                    }
                }
                else if (tag == LineShapeTag && length == 12 && Field(1) == LineTable)
                {
                    lineShapes[Field(0)] = (Field(3), Field(4));
                }
                else if (tag == TextTag && length == 48)
                {
                    if (Field(1) == CategoryLabelText || Field(1) == ValueLabelText)
                    {
                        angles[Field(1)] = Orientation(Field(12));
                    }
                    else if (Field(1) == DataLabelText)
                    {
                        labelFont = Field(2);
                        labelSize = Field(4);
                    }
                }
                else if (tag == FontTag && length == 72 && Field(1) == FontTable)
                {
                    int end = start + 4;
                    while (end + 1 < start + length && (d[end] != 0 || d[end + 1] != 0))
                    {
                        end += 2;
                    }
                    fonts[Field(0)] = System.Text.Encoding.Unicode.GetString(d, start + 4, end - start - 4);
                }
                else if (tag == AxisTag && length == 132 && (Field(1) == ValueAxis || Field(1) == CategoryAxis))
                {
                    axisFlags[Field(1)] = Field(2);
                }
                else if (tag == DataTextTag && length == 2)
                {
                    dataFlags = Field(0);
                }
                else if (tag == NumberFormatTag && length == 952 && Field(1) == DataLabelFormat)
                {
                    bool general = true;
                    for (int k = start + 4; k < start + length && general; k++)
                    {
                        general = d[k] == 0;
                    }
                    labelFormat = general ? "General" : "Set";
                }
                else if (tag == 2001 && length == 2)
                {
                    chart.SetAttributeValue("engineGraphType", Field(0).ToString(CultureInfo.InvariantCulture));
                }
                i += 4 + length;
            }
            foreach (KeyValuePair<int, string> c in colors)
            {
                chart.Add(new XElement("SeriesColor", new XAttribute("index", c.Key.ToString(CultureInfo.InvariantCulture)), c.Value));
            }

            void Setting(string name, string value)
            {
                if (value != null)
                {
                    chart.Add(new XElement("Setting", new XAttribute("name", name), value));
                }
            }
            string Get<TKey>(Dictionary<TKey, string> map, TKey key) => map.TryGetValue(key, out string value) ? value : null;
            void Line(string name, int index)
            {
                Setting(name + "Color", Get(lineColors, index));
                if (lineShapes.TryGetValue(index, out var shape))
                {
                    Setting(name + "Style", LineStyle(shape.style));
                    Setting(name + "Width", (shape.width / 100.0).ToString("0.##", CultureInfo.InvariantCulture));
                }
            }
            Setting("ChartBackground", Get(areas, ChartBackgroundArea));
            Setting("PlotAreaBackground", Get(areas, PlotAreaArea));
            Line("PlotAreaBorder", PlotAreaBorderLine);
            Setting("LegendBackground", Get(areas, LegendArea));
            Line("LegendBorder", LegendBorderLine);
            foreach (var axis in new[] { (name: "Category", record: CategoryAxis, grid: CategoryGridLine, labels: CategoryLabelText), (name: "Value", record: ValueAxis, grid: ValueGridLine, labels: ValueLabelText) })
            {
                if (axisFlags.TryGetValue(axis.record, out int flags))
                {
                    bool major = (flags & 4) != 0, minor = (flags & 8) != 0;
                    Setting(axis.name + "GridLines", major && minor ? "Both" : major ? "Major" : minor ? "Minor" : "None");
                }
                Line(axis.name + "GridLine", axis.grid);
                Setting(axis.name + "LabelAngle", Get(angles, axis.labels));
            }
            if (dataFlags.HasValue)
            {
                bool value = (dataFlags.Value & 1) != 0, series = (dataFlags.Value & 2) != 0;
                Setting("DataLabels", series && value ? "SeriesName Value" : series ? "SeriesName" : value ? "Value" : "None");
            }
            Setting("DataLabelNumberFormat", labelFormat);
            Setting("DataLabelFont", labelFont.HasValue ? Get(fonts, labelFont.Value) : null);
            Setting("DataLabelFontSize", labelSize?.ToString(CultureInfo.InvariantCulture));
            Setting("DataLabelColor", labelColor);
        }

        /// <summary>A text orientation code of the chart engine as Crystal's angle (counter-clockwise degrees), or Stacked.</summary>
        static string Orientation(int code)
        {
            switch (code)
            {
                case 2: return "Stacked";
                case 8: return "90";
                case 16: return "180";
                case 32: return "270";
                case 64: return "45";
                case 128: return "-45";
                default: return "0";
            }
        }

        /// <summary>
        /// A line style code of the chart engine as an RDL border style: 0 solid, 1 long dashes, 2 dots, 3 dash-dot, 4
        /// dash-dot-dot (5 and 6, other dash lengths, stay codes).
        /// </summary>
        static string LineStyle(int code)
        {
            switch (code)
            {
                case 0: return "Solid";
                case 1: return "Dashed";
                case 2: return "Dotted";
                case 3: return "DashDot";
                case 4: return "DashDotDot";
                default: return "Code" + code.ToString(CultureInfo.InvariantCulture);
            }
        }

        /// <summary>Hooks crpe32's imports of AllocRamFile, GetRamFileBuffer and Save_TIFFGraphPath (from cslibu).</summary>
        static bool HookRamFiles()
        {
            IntPtr crpe = GetModuleHandle(Pe);
            if (crpe == IntPtr.Zero)
            {
                return false;
            }
            const string library = "cslibu-3-0.dll";
            bool ok = Hook(crpe, library, "GetRamFileBuffer", original => { _getBuffer = original; return original; });
            ok &= Hook(crpe, library, "AllocRamFile", original => (a, b, c, d) =>
            {
                IntPtr ram = original(a, b, c, d);
                _lastRamFile = ram;
                return ram;
            });
            ok &= Hook(crpe, library, "FreeRamFile", original => (a, b, c, d) =>
            {
                if (a == _lastRamFile)
                {
                    _lastRamFile = IntPtr.Zero;
                }
                return original(a, b, c, d);
            });
            ok &= Hook(crpe, library, "Save_TIFFGraphPath", original => (a, b, c, d) =>
            {
                IntPtr result = original(a, b, c, d);
                IntPtr ram = _lastRamFile;
                if (ram != IntPtr.Zero && _getBuffer != null)
                {
                    // RAM file: capacity (int) at 0, length (int) at 4.
                    int capacity = Marshal.ReadInt32(ram, 0), length = Marshal.ReadInt32(ram, 4);
                    IntPtr buffer = _getBuffer(ram, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                    if (buffer != IntPtr.Zero && length > 0 && length <= capacity)
                    {
                        _saved = new byte[length];
                        Marshal.Copy(buffer, _saved, 0, length);
                    }
                }
                return result;
            });
            return ok;
        }

        static bool Hook(IntPtr module, string dll, string function, Func<RamFunction, RamFunction> make)
        {
            int pe = Marshal.ReadInt32(module, 0x3C);
            int importRva = Marshal.ReadInt32(module, pe + 24 + 112 + 8);
            for (IntPtr descriptor = module + importRva; Marshal.ReadInt32(descriptor, 12) != 0; descriptor += 20)
            {
                if (!string.Equals(Marshal.PtrToStringAnsi(module + Marshal.ReadInt32(descriptor, 12)), dll, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                IntPtr names = module + Marshal.ReadInt32(descriptor, 0), table = module + Marshal.ReadInt32(descriptor, 16);
                for (int i = 0; ; i++)
                {
                    long entry = Marshal.ReadInt64(names, i * 8);
                    if (entry == 0)
                    {
                        break;
                    }
                    if (entry < 0 || Marshal.PtrToStringAnsi(module + (int)entry + 2) != function)
                    {
                        continue;
                    }
                    IntPtr slot = table + i * 8;
                    var original = Marshal.GetDelegateForFunctionPointer<RamFunction>(Marshal.ReadIntPtr(slot));
                    RamFunction hook = make(original);
                    Hooks.Add(hook);
                    if (hook != original)
                    {
                        VirtualProtect(slot, (UIntPtr)8, 0x04, out uint old);
                        Marshal.WriteIntPtr(slot, Marshal.GetFunctionPointerForDelegate(hook));
                        VirtualProtect(slot, (UIntPtr)8, old, out old);
                    }
                    return true;
                }
            }
            return false;
        }
    }
}
