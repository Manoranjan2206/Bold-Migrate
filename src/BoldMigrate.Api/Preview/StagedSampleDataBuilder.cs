using System.Data;
using System.Globalization;
using System.Xml.Linq;
using BoldMigrate.Core.Common;
using BoldMigrate.Core.Enums;
using BoldMigrate.Engine.Preview;
using BoldReports.Web;

namespace BoldMigrate.Api.Preview;

/// <summary>
/// Builds an in-memory local-processing RDL stream populated with deterministic synthetic
/// <see cref="DataTable"/> rows for each dataset, allowing reports whose source database is
/// offline (for example Crystal Reports converted from legacy <c>.mdb</c> or unreachable SQL/ODBC
/// sources) to render their layout immediately inside the Step 2 Interactive Viewer without
/// altering staged files on disk.
/// </summary>
public static class StagedSampleDataBuilder
{
    private static readonly XNamespace RdNs = "http://schemas.microsoft.com/SQLServer/reporting/reportdesigner";

    public sealed record PreparedLocalPreview(
        MemoryStream RdlStream,
        string ContextFolder,
        List<ReportDataSource> DataSources);

    public static PreparedLocalPreview? PrepareLocalPreview(
        StagedCatalog catalog,
        string? reportPath,
        string contextFolder = "/")
    {
        ArgumentNullException.ThrowIfNull(catalog);

        var reportItem = catalog.ResolveReference(reportPath, contextFolder, ItemType.Report);
        if (reportItem == null || !StagedCatalog.IsStaged(reportItem))
        {
            return null;
        }

        var rawBytes = File.ReadAllBytes(reportItem.StagedFilePath!);
        var reportFolder = StagedCatalog.ParentOf(reportItem.SourcePath);
        var doc = SafeXml.LoadBytes(rawBytes);
        var ns = doc.Root?.Name.Namespace ?? XNamespace.None;

        var paramFieldTypes = CollectParameterDatasetFieldTypes(doc, ns);
        var firstRowValues = new Dictionary<(string DataSet, string Field), object>();
        var dataSources = new List<ReportDataSource>();
        var dataSets = doc.Root?.Element(ns + "DataSets")?.Elements(ns + "DataSet").ToList()
                       ?? doc.Root?.Descendants(ns + "DataSet").ToList()
                       ?? [];

        foreach (var ds in dataSets)
        {
            var dsName = (string?)ds.Attribute("Name");
            if (string.IsNullOrWhiteSpace(dsName)) continue;

            // Resolve SharedDataSet references against StagedCatalog so SSRS reports work identically offline.
            var sharedDs = ds.Element(ns + "SharedDataSet");
            if (sharedDs != null)
            {
                var sharedRef = sharedDs.Element(ns + "SharedDataSetReference")?.Value;
                var rsdItem = catalog.ResolveReference(sharedRef, reportFolder, ItemType.DataSet);
                if (rsdItem != null && StagedCatalog.IsStaged(rsdItem))
                {
                    CopyFieldsFromSharedDataSet(ds, ns, File.ReadAllBytes(rsdItem.StagedFilePath!));
                }

                sharedDs.Remove();
                if (ds.Element(ns + "Query") == null)
                {
                    ds.AddFirst(new XElement(
                        ns + "Query",
                        new XElement(ns + "DataSourceName", "SampleLocalSource"),
                        new XElement(ns + "CommandText", "SELECT 1")));
                }
            }

            // Strip dataset filters in the transient preview copy so synthetic rows are not dropped
            // by record-selection formulas referencing external criteria.
            ds.Element(ns + "Filters")?.Remove();

            var table = BuildSampleTable(dsName, ds, ns, paramFieldTypes, firstRowValues);
            dataSources.Add(new ReportDataSource
            {
                Name = dsName,
                Value = table
            });
        }

        // Replace external connection strings in memory so Bold Reports never opens DB sockets
        // during offline sample preview.
        var dsContainer = doc.Root?.Element(ns + "DataSources");
        if (dsContainer != null)
        {
            dsContainer.ReplaceNodes(new XElement(
                ns + "DataSource",
                new XAttribute("Name", "SampleLocalSource"),
                new XElement(
                    ns + "ConnectionProperties",
                    new XElement(ns + "DataProvider", "SQL"),
                    new XElement(ns + "ConnectString", string.Empty))));

            foreach (var q in doc.Descendants(ns + "Query"))
            {
                var dsNameElem = q.Element(ns + "DataSourceName");
                if (dsNameElem != null) dsNameElem.Value = "SampleLocalSource";
            }
        }

        EnsureSampleParameterDefaults(doc, ns, firstRowValues);

        var outMs = new MemoryStream();
        doc.Save(outMs);
        outMs.Position = 0;

        return new PreparedLocalPreview(outMs, reportFolder, dataSources);
    }

    private static void CopyFieldsFromSharedDataSet(XElement targetDataSet, XNamespace ns, byte[] rsdBytes)
    {
        if (targetDataSet.Element(ns + "Fields")?.Elements(ns + "Field").Any() == true)
        {
            return;
        }

        try
        {
            var rsdDoc = SafeXml.LoadBytes(rsdBytes);
            var rsdNs = rsdDoc.Root?.Name.Namespace ?? XNamespace.None;
            var rsdFields = rsdDoc.Descendants(rsdNs + "Fields").FirstOrDefault();
            if (rsdFields == null) return;

            var clonedFields = new XElement(ns + "Fields");
            foreach (var f in rsdFields.Elements(rsdNs + "Field"))
            {
                var fName = (string?)f.Attribute("Name");
                if (string.IsNullOrWhiteSpace(fName)) continue;

                var newField = new XElement(ns + "Field", new XAttribute("Name", fName));
                var df = f.Element(rsdNs + "DataField")?.Value;
                if (!string.IsNullOrWhiteSpace(df)) newField.Add(new XElement(ns + "DataField", df));
                var val = f.Element(rsdNs + "Value")?.Value;
                if (!string.IsNullOrWhiteSpace(val)) newField.Add(new XElement(ns + "Value", val));
                var typeName = f.Descendants().FirstOrDefault(e => e.Name.LocalName == "TypeName")?.Value;
                if (!string.IsNullOrWhiteSpace(typeName)) newField.Add(new XElement(RdNs + "TypeName", typeName));
                clonedFields.Add(newField);
            }

            targetDataSet.Element(ns + "Fields")?.Remove();
            targetDataSet.Add(clonedFields);
        }
        catch
        {
            // Keep dataset intact if shared dataset XML could not be parsed cleanly.
        }
    }

    private static Dictionary<(string DataSet, string Field), string> CollectParameterDatasetFieldTypes(
        XDocument doc,
        XNamespace ns)
    {
        var map = new Dictionary<(string DataSet, string Field), string>();
        var paramsRoot = doc.Root?.Element(ns + "ReportParameters");
        if (paramsRoot == null) return map;

        foreach (var p in paramsRoot.Elements(ns + "ReportParameter"))
        {
            var dataType = p.Element(ns + "DataType")?.Value;
            var dsRef = p.Element(ns + "ValidValues")?.Element(ns + "DataSetReference");
            if (dsRef == null || string.IsNullOrWhiteSpace(dataType)) continue;

            var dsName = dsRef.Element(ns + "DataSetName")?.Value;
            var valueField = dsRef.Element(ns + "ValueField")?.Value;
            if (string.IsNullOrWhiteSpace(dsName) || string.IsNullOrWhiteSpace(valueField)) continue;

            var clrTypeName = MapParameterDataTypeToClrName(dataType);
            if (!string.IsNullOrEmpty(clrTypeName))
            {
                map[(dsName.Trim().ToUpperInvariant(), valueField.Trim().ToUpperInvariant())] = clrTypeName;
            }
        }

        return map;
    }

    private static string MapParameterDataTypeToClrName(string dataType) => dataType.Trim().ToLowerInvariant() switch
    {
        "datetime" => "System.DateTime",
        "integer" => "System.Int32",
        "float" => "System.Double",
        "boolean" => "System.Boolean",
        _ => "System.String"
    };

    private static DataTable BuildSampleTable(
        string name,
        XElement dataSet,
        XNamespace ns,
        Dictionary<(string DataSet, string Field), string> paramFieldTypes,
        Dictionary<(string DataSet, string Field), object> firstRowValues)
    {
        var table = new DataTable(name);
        var fields = dataSet.Element(ns + "Fields")?.Elements(ns + "Field").ToList() ?? [];
        var dsKey = name.Trim().ToUpperInvariant();

        foreach (var field in fields)
        {
            var colName = field.Element(ns + "DataField")?.Value ?? (string?)field.Attribute("Name");
            var fieldName = (string?)field.Attribute("Name");
            if (string.IsNullOrWhiteSpace(colName) || table.Columns.Contains(colName)) continue;

            var typeName = field.Descendants().FirstOrDefault(e => e.Name.LocalName == "TypeName")?.Value;
            if (string.IsNullOrWhiteSpace(typeName))
            {
                if (!paramFieldTypes.TryGetValue((dsKey, colName.Trim().ToUpperInvariant()), out typeName) &&
                    !string.IsNullOrWhiteSpace(fieldName))
                {
                    paramFieldTypes.TryGetValue((dsKey, fieldName.Trim().ToUpperInvariant()), out typeName);
                }
            }

            table.Columns.Add(colName, ResolveClrType(typeName));
        }

        // Bold Reports expects non-zero columns if a dataset exists with calculated/empty fields.
        if (table.Columns.Count == 0)
        {
            table.Columns.Add("_SampleRowId", typeof(int));
        }

        for (var i = 1; i <= 5; i++)
        {
            var row = table.NewRow();
            foreach (DataColumn col in table.Columns)
            {
                row[col] = SampleValue(col.DataType, col.ColumnName, i);
            }
            table.Rows.Add(row);
        }

        if (table.Rows.Count > 0)
        {
            foreach (DataColumn col in table.Columns)
            {
                firstRowValues[(dsKey, col.ColumnName.Trim().ToUpperInvariant())] = table.Rows[0][col];
            }
        }

        return table;
    }

    private static void EnsureSampleParameterDefaults(
        XDocument doc,
        XNamespace ns,
        Dictionary<(string DataSet, string Field), object> firstRowValues)
    {
        var paramsRoot = doc.Root?.Element(ns + "ReportParameters");
        if (paramsRoot == null) return;

        foreach (var p in paramsRoot.Elements(ns + "ReportParameter"))
        {
            if (p.Element(ns + "DefaultValue") != null)
            {
                continue;
            }

            var dataType = p.Element(ns + "DataType")?.Value ?? "String";
            var validValues = p.Element(ns + "ValidValues");
            var nullable = string.Equals(p.Element(ns + "Nullable")?.Value, "true", StringComparison.OrdinalIgnoreCase);

            string? defaultVal = validValues?
                .Element(ns + "ParameterValues")?
                .Elements(ns + "ParameterValue")
                .Select(pv => pv.Element(ns + "Value")?.Value)
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

            if (defaultVal == null)
            {
                var dsRef = validValues?.Element(ns + "DataSetReference");
                var dsName = dsRef?.Element(ns + "DataSetName")?.Value;
                var valueField = dsRef?.Element(ns + "ValueField")?.Value;
                if (!string.IsNullOrWhiteSpace(dsName) &&
                    !string.IsNullOrWhiteSpace(valueField) &&
                    firstRowValues.TryGetValue((dsName.Trim().ToUpperInvariant(), valueField.Trim().ToUpperInvariant()), out var firstObj))
                {
                    defaultVal = firstObj switch
                    {
                        DateTime dt => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        bool b => b ? "true" : "false",
                        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                        _ => firstObj.ToString()
                    };
                }

                // In transient Sample Data mode, replace un-defaulted DataSetReference lookups with
                // a concrete typed DefaultValue so Bold Reports renders Page 1 immediately without
                // blocking on a "Select a value" prompt.
                if (dsRef != null)
                {
                    validValues?.Remove();
                }
            }

            if (defaultVal == null)
            {
                if (nullable && validValues == null) continue;
                defaultVal = dataType.ToLowerInvariant() switch
                {
                    "datetime" => DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    "boolean" => "false",
                    "integer" or "float" => "1",
                    _ => "Sample 1"
                };
            }

            p.Add(new XElement(
                ns + "DefaultValue",
                new XElement(ns + "Values", new XElement(ns + "Value", defaultVal))));
        }
    }

    private static Type ResolveClrType(string? typeName) => (typeName ?? string.Empty).Trim() switch
    {
        "System.Int16" => typeof(short),
        "System.Int32" => typeof(int),
        "System.Int64" => typeof(long),
        "System.Byte" => typeof(byte),
        "System.Decimal" => typeof(decimal),
        "System.Double" => typeof(double),
        "System.Single" => typeof(float),
        "System.Boolean" => typeof(bool),
        "System.DateTime" => typeof(DateTime),
        "System.Guid" => typeof(Guid),
        "System.TimeSpan" => typeof(TimeSpan),
        _ => typeof(string)
    };

    private static object SampleValue(Type clrType, string columnName, int index)
    {
        if (clrType == typeof(short)) return (short)index;
        if (clrType == typeof(int)) return index * 10;
        if (clrType == typeof(long)) return index * 100L;
        if (clrType == typeof(byte)) return (byte)index;
        if (clrType == typeof(decimal)) return index * 125.50m;
        if (clrType == typeof(double)) return index * 125.5;
        if (clrType == typeof(float)) return index * 12.5f;
        if (clrType == typeof(bool)) return index % 2 == 1;
        if (clrType == typeof(DateTime)) return DateTime.Today.AddDays(-index);
        if (clrType == typeof(Guid)) return Guid.Parse($"00000000-0000-0000-0000-00000000000{index}");
        if (clrType == typeof(TimeSpan)) return TimeSpan.FromHours(index);
        return $"{columnName} {index}";
    }
}
