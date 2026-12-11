using System;
using System.Collections.Generic;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Formula;
using BoldReports.Convertor.CrystalReportToSSRS.Model;
using BoldReports.Convertor.CrystalReportToSSRS.Rdl;

namespace BoldReports.Convertor.CrystalReportToSSRS.Mapping
{
    /// <summary>Everything the mappers share while mapping one report (the main report or one subreport) to one RDL file.</summary>
    internal sealed class MapContext
    {
        public Ledger Ledger;
        public NameScope Names = new NameScope();
        public FormulaService Formulas;

        /// <summary>The extraction's report element (MainReport or Subreport).</summary>
        public CNode Report;

        /// <summary>"(main)" or the subreport name, as the ledger records it.</summary>
        public string ReportName;

        public bool IsSubreport;

        /// <summary>
        /// Set when the report emits a Bold Reports barcode item. The destination server must have the
        /// BoldReports.CRI.Barcode extension registered in its ReportExtensions.config for such a report to render,
        /// so the converter warns about it rather than letting the operator discover it at run time.
        /// </summary>
        public bool UsesBarcodeItem;

        /// <summary>
        /// Where a data file (Excel workbook, Access database, XML document) is looked for when it is not at the path the
        /// report stores: the .rpt's own folder first, then the data folders of the settings. Null: none.
        /// </summary>
        public IReadOnlyList<string> DataFolders;

        /// <summary>The main report's ReportInformation (title, author...), for special fields.</summary>
        public CNode Information;

        /// <summary>Null when the report has no data (no tables).</summary>
        public string DataSetName;

        public ImageCatalog Images;

        /// <summary>Subreport name → RDL report name (file name without extension) of its generated RDL.</summary>
        public Func<string, string> SubreportReportName;

        /// <summary>Embedded image names used by this report.</summary>
        public HashSet<string> UsedImages = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Index of the next picture in this report (pictures are matched to embedded images in order).</summary>
        public int PictureIndex;

        /// <summary>The record selection formula text (for the SelectionFormula special field).</summary>
        public string RecordSelection;

        public string GroupSelection;

        /// <summary>The innermost group's RDL name and value expression, for GroupNumber.</summary>
        public string InnermostGroupValue;

        public FormulaContext Context => Formulas.Context;

        /// <summary>RDL parameter names bound to query parameters (ReportParameter/UsedInQuery).</summary>
        public HashSet<string> QueryParameterNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The data mapper, for parameter pick lists read from the database (browse fields).</summary>
        public DataMapper Data;

        /// <summary>Fixes proposed by RptToRdl Studio's AI assistant, or null.</summary>
        public AiOverrides Overrides;

        /// <summary>How untranslated formula values are represented in generated RDL: None | Annotation | Visible.</summary>
        public string MarkerStyle = "None";

        /// <summary>
        /// Groups sorted by a summary (TopN, BottomN, sort all), by their condition field's formula form: the group value
        /// expression and sort expressions, which a chart on the same field uses too (Crystal's chart follows the group).
        /// </summary>
        public Dictionary<string, (string expression, List<XElement> sorts)> GroupOrders =
            new Dictionary<string, (string expression, List<XElement> sorts)>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Date groups by their condition field's formula form: the period keyword (Crystal's, as summaries name it:
        /// "annually") and the group value expression (the period the date falls in), in group order. A chart on the same
        /// field groups by the period too.
        /// </summary>
        public Dictionary<string, List<(string keyword, string expression)>> GroupPeriods =
            new Dictionary<string, List<(string keyword, string expression)>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Every section of the report, page header and footer included (set when the layout maps its sections).</summary>
        public IReadOnlyList<SectionSlot> Slots = new List<SectionSlot>();

        /// <summary>
        /// Vertical lines Crystal draws from the page header down to the page footer on every page (form rules: a page's
        /// frame, a table's column lines). RDL items stay in their band: the part in the page header is a line, and the
        /// parts in the rows below it and in the page footer are drawn on their background images.
        /// </summary>
        public List<PageRule> PageRules = new List<PageRule>();
    }

    /// <summary>A vertical line from the page header to the page footer (twips; <see cref="MapContext.PageRules"/>).</summary>
    internal sealed class PageRule
    {
        /// <summary>The page header section the line starts in.</summary>
        public SectionSlot Header;

        /// <summary>The page footer section the line ends in.</summary>
        public SectionSlot Footer;

        /// <summary>The line's left edge, its top in its page header section and its bottom in its page footer section.</summary>
        public double Left, Top, Bottom;

        /// <summary>Line thickness in twips.</summary>
        public double Thickness;

        /// <summary>RDL colour and border style (Solid, Dashed, Dotted, Double).</summary>
        public string Color, Style;
    }

    /// <summary>A report item's RDL name and position in twips, relative to its section.</summary>
    internal sealed class Placement
    {
        public string Name;
        public double Left, Top, Width, Height;
    }

    /// <summary>One Crystal section as placed in the RDL: its container rectangle and the scope its fields are read in.</summary>
    internal sealed class SectionSlot
    {
        public CNode Section;
        public CNode Area;
        public string AreaKind;
        public double Height;
        public double Width;
        public FieldScopeMode Scope;

        /// <summary>Report items placed in the section (positions relative to the section).</summary>
        public List<XElement> Items = new List<XElement>();

        /// <summary>Position in report order among body sections (report header … report footer), or -1 for page header/footer.</summary>
        public int BodyOrder = -1;

        /// <summary>The first textbox of the section, for drill-down toggles.</summary>
        public string FirstTextbox;

        public string Name => Section.Name;
    }
}
