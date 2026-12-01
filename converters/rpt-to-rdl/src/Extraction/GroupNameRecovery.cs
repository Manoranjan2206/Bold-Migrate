using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;

namespace BoldReports.Convertor.CrystalReportToSSRS.Extraction
{
    /// <summary>
    /// Recovers the group name formulas (Group Options, "Customize Group Name Field" with a formula). RAS reports the
    /// text of another formula for them (with the length of the right one), so the text is read again from the legacy
    /// print engine (crpe32.dll, PEGetNthGroupNameFormula) and written over the group's crGroupName text in the XML
    /// export. The print engine runs in a child process, as for the cross-tab recovery.
    /// </summary>
    internal static class GroupNameRecovery
    {
        public const string ChildSwitch = "--recover-groupnames";

        /// <summary>Reads the formulas in a child process and corrects the XML export. Returns how many were corrected.</summary>
        public static int Run(string rptPath, string baseName, IEnumerable<string> subreports, List<string> errors)
        {
            string output = baseName + ".groupnames.xml";
            string list = baseName + ".groupnames-subreports.txt";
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
                        errors.Add("group name recovery timed out");
                        return 0;
                    }
                    foreach (string line in (stdout + stderr).Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("!", StringComparison.Ordinal)))
                    {
                        errors.Add("group name recovery: " + line.Substring(1).Trim());
                    }
                }
                return File.Exists(output) ? Apply(baseName + ".report.xml", XDocument.Load(output).Root) : 0;
            }
            catch (Exception ex)
            {
                errors.Add("group name recovery: " + ex.Message);
                return 0;
            }
            finally
            {
                try { File.Delete(list); } catch (Exception) { }
            }
        }

        // The n-th Group of each report's Groups list gets the print engine's text.
        static int Apply(string xmlPath, XElement recovered)
        {
            XDocument xml = XDocument.Load(xmlPath, LoadOptions.PreserveWhitespace);
            int corrected = 0;
            foreach (XElement entry in recovered.Elements("Group"))
            {
                string report = (string)entry.Attribute("report");
                XElement owner = report == "(main)" ? xml.Root.Element("MainReport")
                    : xml.Root.Elements("Subreport").FirstOrDefault(s => (string)s.Attribute("name") == report);
                XElement group = owner?.Element("Groups")?.Elements("Group").ElementAtOrDefault((int)entry.Attribute("index"));
                XElement text = group?.Elements("Object").FirstOrDefault(o => (string)o.Attribute("key") == "Options")
                    ?.Elements("Object").FirstOrDefault(o => (string)o.Attribute("key") == "ConditionFormulas")
                    ?.Elements("Object").FirstOrDefault(o => (string)o.Attribute("key") == "crGroupName")
                    ?.Elements("Value").FirstOrDefault(v => (string)v.Attribute("key") == "Text");
                if (text != null && text.Value != entry.Value)
                {
                    text.Value = entry.Value;
                    corrected++;
                }
            }
            if (corrected > 0)
            {
                xml.Save(xmlPath);
            }
            return corrected;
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
        [DllImport(Pe)] static extern short PEGetNGroups(short job);
        [DllImport(Pe)] static extern short PEGetNthGroupNameFormula(short job, short groupN, out IntPtr text, out short length);
        [DllImport(Pe, CharSet = CharSet.Unicode)] static extern short PEGetHandleStringW(IntPtr text, StringBuilder buffer, short length);

        /// <summary>Entry point of the child process: <c>--recover-groupnames &lt;rpt&gt; &lt;out.xml&gt; &lt;subreports.txt&gt;</c>.</summary>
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
            var root = new XElement("GroupNames");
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
                    Read(job, "(main)", root);
                    foreach (string name in File.ReadAllLines(subreportList).Where(n => n.Length > 0))
                    {
                        short sub = PEOpenSubreportW(job, name);
                        if (sub != 0)
                        {
                            Read(sub, name, root);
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

        static void Read(short job, string report, XElement root)
        {
            short groups = PEGetNGroups(job);
            for (short n = 0; n < groups; n++)
            {
                // Both lengths are in bytes (UTF-16, with the terminating null).
                if (PEGetNthGroupNameFormula(job, n, out IntPtr handle, out short length) == 0 || handle == IntPtr.Zero)
                {
                    continue;
                }
                var buffer = new StringBuilder(length / 2 + 2);
                PEGetHandleStringW(handle, buffer, (short)(length + 2));
                root.Add(new XElement("Group", new XAttribute("report", report), new XAttribute("index", n), buffer.ToString()));
            }
        }
    }
}
