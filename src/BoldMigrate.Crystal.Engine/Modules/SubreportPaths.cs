using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace BoldReports.Convertor.CrystalReportToSSRS
{
    /// <summary>
    /// A subreport (or a drill-through link) names its child report by the FULL PATH of the child's .rdl file: the Bold
    /// Reports designer and viewer do not search the parent's folder for a bare name ("The subreport could not be found
    /// at the specified location"). The converter writes the path of the folder it wrote the files to; when the RDL files
    /// are delivered (or moved, or the children are kept in another folder) the paths are pointed at the children's new
    /// place here.
    /// </summary>
    internal static class SubreportPaths
    {
        /// <summary>
        /// Points every subreport and drill-through ReportName in <paramref name="rdlFile"/> at the file of that name in
        /// <paramref name="childFolder"/>. A reference whose file is not there is left as it is. Returns how many were changed.
        /// </summary>
        public static int Relink(string rdlFile, string childFolder)
        {
            XDocument doc = SafeCrystalXml.LoadFile(rdlFile, LoadOptions.PreserveWhitespace);
            int changed = 0;
            foreach (XElement reference in doc.Root.Descendants().Where(e => e.Name.LocalName == "ReportName" && (e.Parent?.Name.LocalName == "Subreport" || e.Parent?.Name.LocalName == "Drillthrough")).ToList())
            {
                string file = Path.GetFileName(reference.Value.Trim().Replace('/', '\\'));
                if (file.Length == 0)
                {
                    continue;
                }
                if (!file.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase))
                {
                    file += ".rdl";
                }
                string target = Path.GetFullPath(Path.Combine(childFolder, file));
                if (File.Exists(target) && !string.Equals(reference.Value, target, StringComparison.Ordinal))
                {
                    reference.Value = target;
                    changed++;
                }
            }
            if (changed > 0)
            {
                doc.Save(rdlFile);
            }
            return changed;
        }

        /// <summary>Relinks every RDL file in <paramref name="folder"/> to the children in <paramref name="childFolder"/>.</summary>
        public static int RelinkFolder(string folder, string childFolder)
        {
            int total = 0;
            foreach (string rdl in Directory.GetFiles(folder, "*.rdl"))
            {
                total += Relink(rdl, childFolder);
            }
            return total;
        }

        /// <summary>The subreport paths of an RDL file, as written, with whether each file exists.</summary>
        public static List<(string path, bool exists)> List(string rdlFile)
        {
            XDocument doc = SafeCrystalXml.LoadFile(rdlFile);
            return doc.Root.Descendants().Where(e => e.Name.LocalName == "ReportName" && (e.Parent?.Name.LocalName == "Subreport" || e.Parent?.Name.LocalName == "Drillthrough"))
                .Select(e => e.Value.Trim()).Distinct().Select(p => (p, File.Exists(p))).ToList();
        }
    }
}
