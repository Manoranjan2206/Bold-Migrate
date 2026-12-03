using System;
using System.Collections.Generic;

namespace BoldReports.Convertor.CrystalReportToSSRS.Extraction
{
    /// <summary>
    /// Flat list of every report object (area, section, position, size and its main value) taken from the
    /// Engine object model. Each object's full property set is in the properties table.
    /// </summary>
    internal static class ReportItemsTable
    {
        public static readonly string[] Columns =
        {
            "Report", "Area", "AreaKind", "Section", "SectionKind", "ObjectName", "ObjectKind", "ObjectType",
            "Left", "Top", "Width", "Height", "Value",
        };

        public static void Write(CsvWriter csv, object document, string report, List<string> errors)
        {
            object areas;
            try
            {
                areas = Reflect.GetPath(document, "ReportDefinition.Areas");
            }
            catch (Exception ex)
            {
                errors.Add($"{report}: ReportDefinition.Areas: {ObjectDumper.Describe(ex)}");
                return;
            }

            foreach (object area in Reflect.Items(areas))
            {
                foreach (object section in Reflect.Items(Value(area, "Sections")))
                {
                    foreach (object reportObject in Reflect.Items(Value(section, "ReportObjects")))
                    {
                        csv.WriteRow(
                            report,
                            Text(area, "Name"),
                            Text(area, "Kind"),
                            Text(section, "Name"),
                            Text(section, "Kind"),
                            Text(reportObject, "Name"),
                            Text(reportObject, "Kind"),
                            reportObject.GetType().Name,
                            Text(reportObject, "Left"),
                            Text(reportObject, "Top"),
                            Text(reportObject, "Width"),
                            Text(reportObject, "Height"),
                            MainValue(reportObject));
                    }
                }
            }
        }

        /// <summary>The property that says what an object shows: its text, bound field, or subreport.</summary>
        static string MainValue(object reportObject)
        {
            foreach (string path in new[] { "Text", "DataSource.FormulaName", "SubreportName" })
            {
                try
                {
                    object value = Reflect.GetPath(reportObject, path);
                    if (value != null)
                    {
                        return Scalars.Format(value);
                    }
                }
                catch
                {
                    // This object kind does not have that member; try the next one.
                }
            }
            return "";
        }

        static object Value(object target, string name) => Reflect.TryGet(target, name, out object value) ? value : null;

        static string Text(object target, string name) => Scalars.Format(Value(target, name));
    }
}
