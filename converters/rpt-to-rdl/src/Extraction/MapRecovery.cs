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
    /// Recovers the definition of map objects. Neither object model exposes it (RAS ISCRMapObject and the engine's
    /// MapObject carry only the place, border and format), but the legacy print engine (crpe32.dll) does: the map's
    /// condition (place) and summary fields, its title, legend title and subtitle (PEGetNthMapConditionField,
    /// PEGetNthMapSummaryField, PEGetMapTitle, PEGetMapLegendTitle, PEGetMapLegendSubtitle), its style (PEGetMapStyle)
    /// and its layout (PEGetMapDataInfo). The places and values saved in the .rpt are read too (RAS rowset of the
    /// condition and summarized fields), because Crystal itself chooses the geography by matching the place names.
    /// The result is written into the map's ReportItem of the XML export as &lt;Object key="MapDefinition"&gt;.
    /// </summary>
    /// <remarks>
    /// The print engine's structures, as measured on the installed runtime (13.0) with a known report and by setting each
    /// field (PESetMapStyle accepts and returns them):
    /// <list type="bullet">
    /// <item>map style, StructSize 24: theme type (WORD at 4, 0-5 accepted; 0 = ranged); for the ranged theme the number of
    /// intervals (WORD at 6), the distribution method (WORD at 8; 1 = equal count, which the saved data confirms: two
    /// places per interval), the highest interval's colour (COLORREF at 12), the lowest interval's colour (COLORREF at 16;
    /// the report's own preview thumbnail shows its highest interval in the first colour) and "allow empty intervals"
    /// (BOOL at 20). The WORDs at 2 and 10 are not identified and are not read.</item>
    /// <item>data info, StructSize 8: the section the map summarizes (WORD at 2) and the layout (WORD at 4: 0 = advanced,
    /// a map on a condition field without groups, as in the measured report).</item>
    /// </list>
    /// Codes not verified this way are written as "Code&lt;n&gt;" rather than guessed.
    /// </remarks>
    internal static class MapRecovery
    {
        public const string ChildSwitch = "--recover-maps";

        const int MapStyleSize = 24, MapDataInfoSize = 8;
        const int SavedPlaceLimit = 500;

        /// <summary>
        /// Reads the definitions in a child process and writes them into the XML export. Returns how many maps were
        /// recovered.
        /// </summary>
        public static int Run(string rptPath, string baseName, List<string> errors)
        {
            string xmlPath = baseName + ".report.xml";
            string output = baseName + ".maps.xml";
            string list = baseName + ".maps-objects.txt";
            try
            {
                XDocument xml = XDocument.Load(xmlPath, LoadOptions.PreserveWhitespace);
                List<string> maps = MapItems(xml.Root).Select(m => m.report + "\t" + m.item.Attribute("name")?.Value).ToList();
                if (maps.Count == 0)
                {
                    return 0;
                }
                File.WriteAllLines(list, maps);
                var start = new ProcessStartInfo(RecoveryHost.Executable, ChildSwitch + " \"" + rptPath + "\" \"" + output + "\" \"" + list + "\"")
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
                        errors.Add("map recovery timed out");
                        return 0;
                    }
                    foreach (string line in (stdout + stderr).Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("!", StringComparison.Ordinal)))
                    {
                        errors.Add("map recovery: " + line.Substring(1).Trim());
                    }
                }
                return File.Exists(output) ? Apply(xml, xmlPath, XDocument.Load(output).Root) : 0;
            }
            catch (Exception ex)
            {
                errors.Add("map recovery: " + ex.Message);
                return 0;
            }
            finally
            {
                try { File.Delete(list); } catch (Exception) { }
            }
        }

        /// <summary>The map report items of the XML export, with "(main)" or the subreport name.</summary>
        static IEnumerable<(string report, XElement item)> MapItems(XElement root)
        {
            foreach (XElement owner in root.Elements().Where(e => e.Name.LocalName == "MainReport" || e.Name.LocalName == "Subreport"))
            {
                string report = owner.Name.LocalName == "MainReport" ? "(main)" : (string)owner.Attribute("name");
                foreach (XElement item in owner.Descendants("ReportItem").Where(i => (string)i.Attribute("kind") == "crReportObjectKindMap"))
                {
                    yield return (report, item);
                }
            }
        }

        static int Apply(XDocument xml, string xmlPath, XElement recovered)
        {
            int count = 0;
            List<(string report, XElement item)> items = MapItems(xml.Root).ToList();
            foreach (XElement map in recovered.Elements("Map"))
            {
                XElement item = items.FirstOrDefault(i => i.report == (string)map.Attribute("report") && (string)i.item.Attribute("name") == (string)map.Attribute("name")).item;
                XElement definition = map.Element("Object");
                if (item == null || definition == null)
                {
                    continue;
                }
                item.Elements("Object").Where(o => (string)o.Attribute("key") == "MapDefinition").Remove();
                item.Add(definition);
                count++;
            }
            if (count > 0)
            {
                xml.Save(xmlPath);
            }
            return count;
        }

        // ----- Child process -------------------------------------------------------------------------------------------

        const string Pe = "crpe32.dll";
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetDllDirectory(string path);
        [DllImport("ole32.dll")] static extern int CoInitializeEx(IntPtr reserved, int model);
        [DllImport(Pe)] static extern short PEOpenEngine();
        [DllImport(Pe)] static extern void PECloseEngine();
        [DllImport(Pe, CharSet = CharSet.Unicode)] static extern short PEOpenPrintJobW(string path);
        [DllImport(Pe)] static extern short PEClosePrintJob(short job);
        [DllImport(Pe, CharSet = CharSet.Unicode)] static extern short PEOpenSubreportW(short job, string name);
        [DllImport(Pe, CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
        static extern IntPtr PEGetObjectByName(short job, [MarshalAs(UnmanagedType.LPStr)] string name);
        [DllImport(Pe, CharSet = CharSet.Unicode)] static extern short PEGetHandleStringW(IntPtr text, [Out] char[] buffer, short length);
        [DllImport(Pe)] static extern short PEGetNMapConditionFields(short job, IntPtr obj);
        [DllImport(Pe)] static extern short PEGetNMapSummaryFields(short job, IntPtr obj);
        [DllImport(Pe)] static extern short PEGetNthMapConditionField(short job, IntPtr obj, short n, out IntPtr text, out short length);
        [DllImport(Pe)] static extern short PEGetNthMapSummaryField(short job, IntPtr obj, short n, out IntPtr text, out short length);
        [DllImport(Pe)] static extern short PEGetMapTitle(short job, IntPtr obj, out IntPtr text, out short length);
        [DllImport(Pe)] static extern short PEGetMapLegendTitle(short job, IntPtr obj, out IntPtr text, out short length);
        [DllImport(Pe)] static extern short PEGetMapLegendSubtitle(short job, IntPtr obj, out IntPtr text, out short length);
        [DllImport(Pe)] static extern short PEGetMapStyle(short job, IntPtr obj, IntPtr style);
        [DllImport(Pe)] static extern short PEGetMapDataInfo(short job, IntPtr obj, IntPtr info);

        delegate short TextGetter(short job, IntPtr obj, out IntPtr text, out short length);

        /// <summary>Entry point of the child process: <c>--recover-maps &lt;rpt&gt; &lt;out.xml&gt; &lt;maps.txt&gt;</c>.</summary>
        public static int Child(string rptPath, string outputPath, string mapList)
        {
            List<(string report, string name)> maps = File.ReadAllLines(mapList).Where(l => l.Contains("\t"))
                .Select(l => (l.Substring(0, l.IndexOf('\t')), l.Substring(l.IndexOf('\t') + 1))).ToList();
            var root = new XElement("Maps");
            var definitions = new List<(string report, string name, XElement definition)>();

            string directory = Path.GetDirectoryName(CrystalRuntime.NativeEngineLocation() ?? string.Empty);
            if (!string.IsNullOrEmpty(directory))
            {
                SetDllDirectory(directory);
            }
            _ = CoInitializeEx(IntPtr.Zero, 2); // S_FALSE when the thread already is an STA: either way it is usable
            if (PEOpenEngine() == 0)
            {
                Console.WriteLine("! the Crystal print engine did not open");
                return 2;
            }
            try
            {
                short job = PEOpenPrintJobW(rptPath);
                if (job == 0)
                {
                    Console.WriteLine("! the print engine did not open the report");
                    return 4;
                }
                try
                {
                    foreach ((string report, string name) in maps)
                    {
                        short target = report == "(main)" ? job : PEOpenSubreportW(job, report);
                        IntPtr obj = target == 0 ? IntPtr.Zero : PEGetObjectByName(target, name);
                        if (obj == IntPtr.Zero)
                        {
                            Console.WriteLine("! the print engine did not find map " + name);
                            continue;
                        }
                        definitions.Add((report, name, ReadDefinition(target, obj)));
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

            // The places and values saved with the report (main report maps).
            if (definitions.Any(d => d.report == "(main)"))
            {
                try
                {
                    ReadSavedData(rptPath, definitions.Where(d => d.report == "(main)").Select(d => d.definition).ToList());
                }
                catch (Exception ex)
                {
                    Console.WriteLine("! saved data: " + (ex.InnerException ?? ex).Message);
                }
            }

            foreach ((string report, string name, XElement definition) in definitions)
            {
                root.Add(new XElement("Map", new XAttribute("report", report), new XAttribute("name", name), definition));
            }
            new XDocument(root).Save(outputPath);
            return 0;
        }

        static XElement Value(string key, object value) =>
            new XElement("Value", new XAttribute("key", key), Convert.ToString(value, CultureInfo.InvariantCulture));

        static string Code(int value, int known, string name) =>
            value == known ? name : "Code" + value.ToString(CultureInfo.InvariantCulture);

        static XElement ReadDefinition(short job, IntPtr obj)
        {
            var definition = new XElement("Object", new XAttribute("key", "MapDefinition"));
            IntPtr buffer = Marshal.AllocHGlobal(256);
            try
            {
                if (Get(buffer, MapDataInfoSize, b => PEGetMapDataInfo(job, obj, b)))
                {
                    definition.Add(Value("Layout", Code(Marshal.ReadInt16(buffer, 4), 0, "Advanced")));
                }
                if (Get(buffer, MapStyleSize, b => PEGetMapStyle(job, obj, b)))
                {
                    int theme = Marshal.ReadInt16(buffer, 4);
                    definition.Add(Value("ThemeType", Code(theme, 0, "Ranged")));
                    if (theme == 0)
                    {
                        definition.Add(
                            Value("NumberOfIntervals", Marshal.ReadInt16(buffer, 6)),
                            Value("DistributionMethod", Code(Marshal.ReadInt16(buffer, 8), 1, "EqualCount")),
                            Value("HighestIntervalColor", unchecked((uint)Marshal.ReadInt32(buffer, 12))),
                            Value("LowestIntervalColor", unchecked((uint)Marshal.ReadInt32(buffer, 16))),
                            Value("AllowEmptyIntervals", Marshal.ReadInt32(buffer, 20) != 0 ? "true" : "false"));
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
            definition.Add(
                Value("Title", Text(job, obj, PEGetMapTitle)),
                Value("LegendTitle", Text(job, obj, PEGetMapLegendTitle)),
                Value("LegendSubtitle", Text(job, obj, PEGetMapLegendSubtitle)),
                new XElement("List", new XAttribute("key", "ConditionFields"), Fields(job, obj, PEGetNMapConditionFields(job, obj), PEGetNthMapConditionField)),
                new XElement("List", new XAttribute("key", "SummaryFields"), Fields(job, obj, PEGetNMapSummaryFields(job, obj), PEGetNthMapSummaryField)));
            return definition;
        }

        static bool Get(IntPtr buffer, int size, Func<IntPtr, short> call)
        {
            for (int i = 0; i < 256; i++)
            {
                Marshal.WriteByte(buffer, i, 0);
            }
            Marshal.WriteInt16(buffer, 0, (short)size);
            return call(buffer) != 0;
        }

        delegate short NthText(short job, IntPtr obj, short n, out IntPtr text, out short length);

        static IEnumerable<XElement> Fields(short job, IntPtr obj, short count, NthText get)
        {
            for (short n = 0; n < count; n++)
            {
                if (get(job, obj, n, out IntPtr handle, out short length) != 0)
                {
                    string text = HandleText(handle, length);
                    if (!string.IsNullOrEmpty(text))
                    {
                        yield return new XElement("Value", text);
                    }
                }
            }
        }

        static string Text(short job, IntPtr obj, TextGetter get) =>
            get(job, obj, out IntPtr handle, out short length) != 0 ? HandleText(handle, length) : string.Empty;

        // Lengths are in bytes (UTF-16, with the terminating null).
        static string HandleText(IntPtr handle, short length)
        {
            if (handle == IntPtr.Zero || length <= 0)
            {
                return string.Empty;
            }
            // As many characters as the length in bytes: enough whether the engine counts the buffer in bytes or characters.
            var buffer = new char[length + 2];
            PEGetHandleStringW(handle, buffer, (short)(length + 2));
            int end = Array.IndexOf(buffer, '\0');
            return new string(buffer, 0, end < 0 ? buffer.Length : end);
        }

        /// <summary>
        /// Adds the distinct places saved in the .rpt for each map's condition field, with the total of the summarized
        /// field per place (&lt;List key="SavedData"&gt;), read from the RAS rowset of the saved records.
        /// </summary>
        static void ReadSavedData(string rptPath, List<XElement> definitions)
        {
            CrystalRuntime runtime = CrystalRuntime.TryLoad(null, out string error);
            if (runtime == null)
            {
                Console.WriteLine("! " + error);
                return;
            }
            runtime.LoadAllAssemblies();
            dynamic doc = runtime.CreateReportDocument();
            try
            {
                doc.Load(rptPath);
                if (!(bool)doc.HasSavedData)
                {
                    return;
                }
                dynamic client = doc.ReportClientDocument;
                foreach (XElement definition in definitions)
                {
                    string place = definition.Elements("List").FirstOrDefault(l => (string)l.Attribute("key") == "ConditionFields")?.Elements("Value").FirstOrDefault()?.Value;
                    string summary = definition.Elements("List").FirstOrDefault(l => (string)l.Attribute("key") == "SummaryFields")?.Elements("Value").FirstOrDefault()?.Value;
                    int of = summary == null ? -1 : summary.IndexOf(" of ", StringComparison.Ordinal);
                    object placeField = place == null ? null : FindField(client, place);
                    if (placeField == null)
                    {
                        continue;
                    }
                    object valueField = of < 0 ? null : FindField(client, summary.Substring(of + 4));
                    List<(string place, double? value)> rows = SavedRows(runtime, client, placeField, valueField);
                    var totals = new Dictionary<string, double?>(StringComparer.Ordinal);
                    foreach ((string p, double? v) in rows)
                    {
                        if (p == null || (!totals.ContainsKey(p) && totals.Count >= SavedPlaceLimit))
                        {
                            continue;
                        }
                        totals[p] = totals.TryGetValue(p, out double? t) ? (t ?? 0) + (v ?? 0) : v;
                    }
                    definition.Add(new XElement("List", new XAttribute("key", "SavedData"),
                        totals.Select(t => new XElement("Item", Value("Place", t.Key), t.Value.HasValue ? Value("Total", t.Value.Value.ToString("R", CultureInfo.InvariantCulture)) : null))));
                }
            }
            finally
            {
                try { doc.Close(); } catch (Exception) { }
            }
        }

        /// <summary>The RAS field (database field or formula) named "Table.Field" or "@Formula", or null.</summary>
        static object FindField(dynamic client, string name)
        {
            string form = "{" + name + "}";
            foreach (dynamic table in client.DatabaseController.Database.Tables)
            {
                foreach (dynamic field in table.DataFields)
                {
                    if (string.Equals((string)field.FormulaForm, form, StringComparison.OrdinalIgnoreCase))
                    {
                        return field;
                    }
                }
            }
            foreach (dynamic field in client.DataDefController.DataDefinition.FormulaFields)
            {
                if (string.Equals((string)field.FormulaForm, form, StringComparison.OrdinalIgnoreCase))
                {
                    return field;
                }
            }
            return null;
        }

        static List<(string place, double? value)> SavedRows(CrystalRuntime runtime, dynamic client, object placeField, object valueField)
        {
            Type DataDef(string name) => runtime.Assemblies.Select(a => a.GetType("CrystalDecisions.ReportAppServer.DataDefModel." + name, false)).First(t => t != null);
            dynamic fields = Activator.CreateInstance(DataDef("FieldsClass"));
            fields.Add(placeField);
            if (valueField != null)
            {
                fields.Add(valueField);
            }
            dynamic meta = Activator.CreateInstance(DataDef("RowsetMetaDataClass"));
            meta.DataFields = fields;
            dynamic groupPath = Activator.CreateInstance(DataDef("GroupPathClass"));
            groupPath.FromString(string.Empty);
            dynamic rowset = client.RowsetController.GetRowset(groupPath, meta);
            var result = new List<(string, double?)>();
            XNamespace z = "#RowsetSchema";
            int total = rowset.TotalRecordCount;
            for (int guard = 0; guard < 200 && result.Count < Math.Min(total, 20000); guard++)
            {
                List<XElement> batch = XDocument.Parse((string)rowset.XMLData ?? "<xml/>").Descendants(z + "row").ToList();
                // XMLData holds the batches fetched so far, or only the last one.
                IEnumerable<XElement> fresh = batch.Count > result.Count ? batch.Skip(result.Count) : batch;
                int before = result.Count;
                foreach (XElement row in fresh)
                {
                    string value = (string)row.Attribute("C1");
                    result.Add(((string)row.Attribute("C0"),
                        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : (double?)null));
                }
                if (result.Count >= total || result.Count == before)
                {
                    break;
                }
                client.RowsetController.FetchRowsetBatchByRowN(groupPath, rowset, result.Count);
            }
            return result;
        }
    }
}
