using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Formula;
using BoldReports.Convertor.CrystalReportToSSRS.Model;
using BoldReports.Convertor.CrystalReportToSSRS.Rdl;

namespace BoldReports.Convertor.CrystalReportToSSRS.Mapping
{
    /// <summary>
    /// Crystal database (connections, tables, links, used fields, SQL expressions) → RDL DataSources and DataSets named as
    /// Crystal's Field Explorer names the tables. The report's dataset, which its data regions read, is named after the
    /// first table (the source of the first link) of Crystal's first table's group of linked tables, or after the stored
    /// procedure it reads; its query joins the tables as Crystal's links do and selects the fields the report uses. Every
    /// other table gets a dataset of its own, named by its alias: the first table of another group of linked tables reads
    /// its group, any other table itself. One data source per connection. The record selection formula becomes a filter of
    /// the report's dataset with the same meaning.
    /// </summary>
    internal sealed class DataMapper
    {
        static readonly Regex FieldReference = new Regex(@"\{(?<table>[^{}@?#%][^{}]*?)\.(?<field>[^{}.]+)\}", RegexOptions.Compiled);

        readonly MapContext _ctx;
        string _provider;
        SqlDialect _dialect = SqlDialect.SqlServer;
        int _tableCount = 1;
        List<TableInfo> _tables;

        public DataMapper(MapContext ctx)
        {
            _ctx = ctx;
        }

        sealed class TableInfo
        {
            public CNode Node;
            public string Alias;
            public string QualifiedName;
            public string CommandText;
            public string Type = "Table";
            public string Connection;
            public List<CNode> Fields = new List<CNode>();

            /// <summary>The RDL data source that reads the table's connection, and that connection.</summary>
            public string Source;
            public DatabaseTarget Target;

            public bool IsProcedure => Type.IndexOf("Procedure", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        sealed class SelectedField
        {
            public TableInfo Table;
            public CNode Field;
            public string Name;
            public string RdlName;
            public string Type;

            /// <summary>The element an XML data source reads for the field, when it is not the field's own name.</summary>
            public string XmlName;
        }

        public XElement DataSources { get; private set; }

        public XElement DataSets { get; private set; }

        /// <summary>
        /// Builds the data sources and datasets, and registers every database field's RDL name and type, and every SQL
        /// expression field, in the formula context. Returns false when the report has no tables.
        /// </summary>
        public bool Build()
        {
            CNode report = _ctx.Report;
            List<TableInfo> tables = report.ListOf("DataConnections", "Table").Select(Table).ToList();
            if (tables.Count == 0)
            {
                return false;
            }

            // Fields the report uses: every {table.field} in this report's definition outside the table definitions (where
            // each field names itself), plus fields Crystal counts as used.
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (XElement leaf in report.Element.Elements().Where(e => e.Name.LocalName != "DataConnections").SelectMany(e => e.DescendantsAndSelf()).Where(e => !e.HasElements))
            {
                foreach (Match m in FieldReference.Matches(leaf.Value))
                {
                    used.Add(m.Groups["table"].Value.Trim() + "." + m.Groups["field"].Value.Trim());
                }
            }
            bool IsUsed(TableInfo table, CNode field) => used.Contains(table.Alias + "." + field.Peek("Name")) || (field.PeekNumber("UseCount") ?? 0) > 0;

            // A report that uses no field of its tables (in an item, formula, group, sort, selection or summary) and no SQL
            // expression reads no records in Crystal: its details section prints once, whatever the tables hold (checked
            // with Crystal on rows given to it). Its RDL then has no dataset, so the details are body items, not the rows
            // of a data table repeated for every record of the table. A stored procedure keeps its dataset (it is run).
            bool sqlExpressionUsed = report.Element.Elements("Formulas").Elements("SQLExpressionField")
                .Any(e => (new CNode(e, null).PeekNumber("UseCount") ?? 0) > 0);
            if (!tables.Any(t => t.IsProcedure) && !sqlExpressionUsed && !tables.Any(t => t.Fields.Any(f => IsUsed(t, f))))
            {
                const string NoRecords = "the report uses no field of its tables, so Crystal reads no records and prints the details once: the RDL has no dataset";
                foreach (TableInfo table in tables)
                {
                    table.Node.Rest(MapStatus.NotApplicable, null, NoRecords);
                }
                report.ListOf("TableLinks", "TableLink").ToList().ForEach(l => l.Rest(MapStatus.NotApplicable, null, NoRecords));
                report.ListOf("TableJoins", "TableJoin").ToList().ForEach(j => j.Rest(MapStatus.NotApplicable, null, NoRecords));
                foreach (CNode sql in report.Element.Elements("Formulas").Elements("SQLExpressionField").Select(e => new CNode(e, _ctx.Ledger)))
                {
                    sql.Rest(MapStatus.NotApplicable, null, "SQL expression not used; " + NoRecords);
                }
                return false;
            }

            // Dataset names as Crystal's Field Explorer lists the tables, each by its alias. A group of linked tables is
            // named by its first table: the source of its first link. The report's dataset is that of Crystal's first
            // table's group (or the stored procedure it reads, without its ";1").
            TableInfo storedProcedure = tables.FirstOrDefault(t => t.IsProcedure);
            List<CNode> links = report.ListOf("TableLinks", "TableLink").ToList();
            List<List<TableInfo>> groups = LinkGroups(tables, links);
            TableInfo FirstOf(List<TableInfo> group) => group.Count == 1 ? group[0]
                : links.Select(l => group.FirstOrDefault(t => Is(l.Peek("SourceTableAlias"), t))).FirstOrDefault(t => t != null) ?? group[0];

            // Crystal leaves out of its query a table none of whose fields the report uses (a link is not enforced unless
            // set so): checked with the Crystal runtime on two linked tables whose link matches one record of three - all
            // three print when the report uses only the second table's fields. Such a table at the end of a chain of links
            // (or linked to nothing) is left out of the report's dataset, again and again; one joining two tables the report
            // reads stays. It keeps its own dataset. The report's dataset is then named after the tables it reads.
            List<TableInfo> queried = new List<TableInfo>(tables);
            List<CNode> queriedLinks = new List<CNode>(links);
            bool Reads(TableInfo t) => t.Fields.Any(f => IsUsed(t, f));
            bool Touches(CNode link, TableInfo t) => Is(link.Peek("SourceTableAlias"), t) || Is(link.Peek("TargetTableAlias"), t);
            for (bool removed = storedProcedure == null; removed;)
            {
                removed = false;
                foreach (TableInfo t in queried.ToList())
                {
                    if (queried.Count > 1 && !Reads(t) && queriedLinks.Count(l => Touches(l, t)) <= 1)
                    {
                        queried.Remove(t);
                        queriedLinks = queriedLinks.Where(l => !Touches(l, t)).ToList();
                        removed = true;
                    }
                }
            }
            foreach (CNode link in links.Except(queriedLinks))
            {
                link.Rest(MapStatus.NotApplicable, null, "link to a table the report uses no field of: Crystal leaves that table out of its query (the link is not enforced)");
            }
            _tableCount = tables.Count;
            _tableFiles = tables.Select(t => TableFile(t.Node)).Where(f => f != null).ToList();
            _tableNames = tables.Where(t => !t.IsProcedure && t.CommandText == null).Select(t => t.QualifiedName ?? t.Alias).Where(n => !string.IsNullOrEmpty(n)).ToList();
            TableInfo head = storedProcedure ?? FirstOf(LinkGroups(queried, queriedLinks).First(g => g.Contains(queried[0])));
            if (storedProcedure == null && XmlRows(queried) is List<TableInfo> xmlChain && !xmlChain.Contains(head))
            {
                // ADO.NET (XML): the report's dataset reads the element path that holds the rows, so its data regions repeat
                // what Crystal's joined rows repeat. It is named after the first table on that path.
                head = queried.First(xmlChain.Contains);
            }
            var dataSetNames = new Dictionary<TableInfo, string>();
            foreach (TableInfo table in new[] { head }.Concat(tables.Where(t => t != head && !t.IsProcedure)))
            {
                dataSetNames[table] = _ctx.Names.Unique(Regex.Replace(table.Alias ?? string.Empty, @";\d+$", string.Empty), "DataSet1");
            }
            string dataSetName = dataSetNames[head];
            _ctx.DataSetName = dataSetName;
            foreach (KeyValuePair<TableInfo, string> named in dataSetNames)
            {
                List<TableInfo> group = groups.First(g => g.Contains(named.Key));
                string role = named.Key == head ? "the report's dataset, read by its data regions"
                    : storedProcedure != null ? "its own dataset, read by no data region (the report's dataset reads the stored procedure only)"
                    : !queried.Contains(named.Key) ? "its own dataset, read by no data region: the report uses none of its fields, so Crystal leaves it out of the report's query"
                    : group.Contains(head) || FirstOf(group) != named.Key ? "its own dataset, read by no data region; the report's dataset " + dataSetName + " joins the table"
                    : "its own dataset" + (group.Count > 1 ? " joining its group of linked tables" : string.Empty) + ", read by no data region; the report's dataset " +
                      dataSetName + " combines it with the other tables by a CROSS JOIN, as Crystal combines unlinked tables";
                named.Key.Node.Take("Alias", "DataSet/@Name", named.Value + ": " + role);
            }

            // A stored procedure is the dataset on its own: other tables' fields cannot be read with it.
            var selected = new List<SelectedField>();
            var unused = new List<CNode>();
            foreach (TableInfo table in tables)
            {
                if (storedProcedure != null && table != storedProcedure)
                {
                    table.Node.Rest(MapStatus.NoEquivalent, null, "Crystal joins a stored procedure with other tables on the client; an RDL dataset reads the procedure only");
                    continue;
                }
                foreach (CNode field in table.Fields)
                {
                    if (IsUsed(table, field))
                    {
                        selected.Add(new SelectedField { Table = table, Field = field, Name = field.Peek("Name"), Type = field.Peek("Type") });
                    }
                    else
                    {
                        unused.Add(field);
                    }
                }
            }
            if (selected.Count == 0 && tables[0].Fields.Count > 0)
            {
                CNode first = tables[0].Fields[0];
                selected.Add(new SelectedField { Table = tables[0], Field = first, Name = first.Peek("Name"), Type = first.Peek("Type") });
            }

            TableInfo primary = queried[0];
            DatabaseTarget target = Connection(primary.Node);
            _folderTables = target.DataFolder != null;
            string provider = target.Provider;
            _dialect = target.Dialect;
            _provider = provider;
            TableInfo procedure = storedProcedure;
            bool singleCommand = procedure == null && queried.Count == 1 && primary.CommandText != null;
            bool xml = provider == "XML";
            bool odata = provider == "OData";
            bool aliased = procedure == null && !singleCommand && !xml && !odata;
            _links = links;
            _application = target.Application;
            _head = procedure != null ? Head.Procedure : xml ? Head.Xml : odata ? Head.OData : singleCommand ? Head.Command : Head.Table;
            _commandAlias = singleCommand ? primary.Alias : null;

            // A report on one command with SQL expression fields: the command is read as a derived table, so the
            // expressions are computed columns of it, as they are of a table query.
            bool hasSqlExpressions = report.Element.Elements("Formulas").Elements("SQLExpressionField").Any(e => !string.IsNullOrWhiteSpace(new CNode(e, null).Peek("Text")));
            string commandRefusal = singleCommand && hasSqlExpressions ? DerivedTableRefusal(primary.CommandText) : null;
            bool computedOnCommand = singleCommand && hasSqlExpressions && commandRefusal == null;
            _commandWrapped = computedOnCommand;
            if (odata && queried.Count > 1)
            {
                // Bold Reports' OData data source reads one entity set: the report's dataset is the first table's.
                const string OneEntitySet = "Bold Reports' OData data source reads one entity set per dataset and cannot join entity sets as Crystal does";
                foreach (SelectedField f in selected.Where(f => f.Table != primary).ToList())
                {
                    f.Field.Rest(MapStatus.NoEquivalent, null, OneEntitySet + "; the report's dataset reads " + primary.Alias);
                    selected.Remove(f);
                }
                foreach (CNode link in queriedLinks)
                {
                    link.Rest(MapStatus.NoEquivalent, null, OneEntitySet);
                }
            }

            string xmlPath = xml ? XmlFields(primary, queried, queriedLinks, selected, target, dataSetNames) : null;

            // RDL field names: the field name, or table_field where two tables share a name.
            HashSet<string> names = FieldNames(selected);
            foreach (SelectedField f in selected)
            {
                _ctx.Context.WithFieldName(f.Table.Alias, f.Name, f.RdlName);
                _ctx.Context.WithField(f.Table.Alias, f.Name, FormulaContext.ToFormulaType(f.Type));
                f.Field.Take("Name", "DataSet/Fields/Field/DataField", aliased ? f.RdlName : f.XmlName ?? f.Name);
                f.Field.Take("Type", "DataSet/Fields/Field/rd:TypeName", TypeName(f.Type));
                f.Field.Take("FormulaForm", "DataSet/Fields/Field", "referenced as Fields!" + f.RdlName + ".Value");
                f.Field.Take("TableAlias", "DataSet/Query/CommandText", "column qualified by its table alias");
                f.Field.Rest(MapStatus.NotApplicable, null, "Crystal field bookkeeping (length, use count, kind)");
            }

            // SQL expression fields become computed columns of the query.
            var sqlExpressions = new List<(string sql, string rdlName, string type)>();
            foreach (CNode sql in report.Element.Elements("Formulas").Elements("SQLExpressionField").Select(e => new CNode(e, _ctx.Ledger)))
            {
                string name = sql.Peek("Name") ?? sql.Name;
                string text = sql.Peek("Text");
                if (string.IsNullOrWhiteSpace(text))
                {
                    sql.Rest(MapStatus.NotApplicable, null, "empty SQL expression");
                    continue;
                }
                if (!aliased && !computedOnCommand)
                {
                    string why = procedure != null ? "this report reads a stored procedure, which RDL calls by name: its rows cannot be given a computed column"
                        : xml || odata ? "this report reads " + (xml ? "an XML document" : "an OData service") + ", which is not read with SQL"
                        : "this report reads a command that cannot be read as a derived table: " + commandRefusal;
                    sql.Rest(MapStatus.NoEquivalent, null, "a SQL expression needs a table query; " + why);
                    continue;
                }
                string rdlName = RdlNames.Unique(RdlNames.Identifier("SQL_" + name, "SQLExpression"), names);
                string type = sql.Peek("Type") ?? sql.Peek("ValueType");
                sqlExpressions.Add((computedOnCommand ? OnDerivedTable(text, primary.Alias) : text, rdlName, type));
                _ctx.Context.WithSqlExpression(name, rdlName, FormulaContext.ToFormulaType(type));
                sql.Take("Text", "DataSet/Query/CommandText", "computed column " + rdlName +
                                                               (computedOnCommand ? " of the command, read as the derived table " + primary.Alias : string.Empty));
                sql.Take("Name", "DataSet/Fields/Field", rdlName);
                sql.Rest(MapStatus.Mapped, "DataSet/Fields/Field", "SQL expression field definition");
            }

            // Connections: one data source per connection (provider, connect string, logon). Credentials only where
            // Crystal logs on with them: Windows authentication, or a database user (prompted); a file (Access, Excel, XML,
            // text) or a DSN holding its own logon needs none, and the viewer must not ask.
            var sources = new Dictionary<string, string>(StringComparer.Ordinal);
            var dataSources = new List<XElement>();
            string SourceOf(TableInfo table, DatabaseTarget connection)
            {
                string prompt = Prompt(table.Node, connection);
                string key = string.Join("\n", connection.Provider, connection.ConnectString, connection.Integrated, prompt);
                if (!sources.TryGetValue(key, out string name))
                {
                    name = _ctx.Names.Unique(connection.Name, "DataSource1");
                    sources[key] = name;
                    string security = connection.Integrated ? "Integrated" : prompt != null ? "DataBase" : "None";
                    dataSources.Add(R.E("DataSource", new XAttribute("Name", name),
                        R.E("ConnectionProperties", R.E("DataProvider", connection.Provider), R.E("ConnectString", connection.ConnectString),
                            connection.Integrated ? R.E("IntegratedSecurity", "true") : null, prompt == null ? null : R.E("Prompt", prompt)),
                        R.RdE("SecurityType", security),
                        R.RdE("DataSourceID", Guid.NewGuid().ToString())));
                }
                table.Source = name;
                table.Target = connection;
                return name;
            }
            string sourceName = SourceOf(primary, target);
            foreach (TableInfo other in tables.Where(t => t != primary))
            {
                if (other.Connection == primary.Connection)
                {
                    SourceOf(other, Connection(other.Node));
                    continue;
                }
                DatabaseTarget otherTarget = DatabaseTarget.Resolve(other.Node.Obj("ConnectionInfo")?.Element, _tableCount);
                otherTarget.Locate(_ctx.DataFolders, _tableFiles);
                if (otherTarget.ODataService != null)
                {
                    otherTarget = otherTarget.ForEntitySet(EntitySet(other.Node));
                }
                string own = SourceOf(other, otherTarget);
                other.Node.Approx("ConnectionInfo", "DataSource", "table on another connection (data source " + own + ", read by its own dataset): the report's dataset joins it in " +
                                                                 "the same query; Crystal joins it on the client");
            }
            DataSources = R.E("DataSources", dataSources);

            var queryParameters = new List<XElement>();
            string commandType = null;
            string query;
            if (procedure != null)
            {
                // A stored procedure is called by name; its parameters come from the report parameters of the same name.
                query = ProcedureName(procedure.QualifiedName ?? procedure.Alias);
                commandType = "StoredProcedure";
                // Crystal's type is crParameterFieldTypeStoredProcedureParameter.
                foreach (CNode parameter in report.ListOf("Parameters", "Parameter").Where(x => (x.Peek("ParameterType") ?? string.Empty).Contains("StoredProcedure")))
                {
                    string name = parameter.Peek("Name") ?? parameter.Name;
                    string bare = name.TrimStart('@', '?', ':');
                    queryParameters.Add(R.E("QueryParameter", new XAttribute("Name", _dialect == SqlDialect.Oracle ? bare : "@" + bare),
                        R.E("Value", "=Parameters!" + RdlNames.Parameter(name) + ".Value")));
                }
                if (_dialect == SqlDialect.PostgreSql)
                {
                    // A PostgreSQL "procedure" Crystal reads is a function returning rows: selected from, with its arguments.
                    query = "SELECT * FROM " + QuoteQualified(query) + "(" + string.Join(", ", queryParameters.Select(q => (string)q.Attribute("Name"))) + ")";
                    commandType = null;
                }
                procedure.Node.Take("QualifiedName", "DataSet/Query/CommandText (stored procedure)", query);
                foreach (CNode link in links.Concat(report.ListOf("TableJoins", "TableJoin")))
                {
                    link.Rest(MapStatus.NoEquivalent, null, "link to a stored procedure: Crystal joins it on the client; an RDL dataset reads the procedure only");
                }
            }
            else if (singleCommand)
            {
                string command = primary.CommandText.Trim();
                if (computedOnCommand)
                {
                    // SELECT "Command".*, (expression) AS "SQL_Name" FROM (command) "Command": the command's columns keep
                    // their names, so its fields read them as before.
                    command = "SELECT " + Quote(primary.Alias) + ".*" + string.Concat(sqlExpressions.Select(s => ",\r\n       (" + s.sql.Trim() + ") AS " + Quote(s.rdlName))) +
                              ColumnsEnd + "\r\nFROM (" + WithoutFinalSemicolon(command) + ") " + Quote(primary.Alias);
                }
                query = CommandParameters(command, queryParameters);
            }
            else if (xml)
            {
                // Bold Reports' XML data source finds the rows by their element path from the document's root.
                string table = primary.QualifiedName ?? primary.Alias;
                string path = xmlPath ?? XmlElementPath(target.ConnectString, table);
                query = XmlQuery(path);
                if (path == null)
                {
                    primary.Node.Approx("QualifiedName", "DataSet/Query (XML)", "the XML document could not be read here to find the path of " + table +
                                                                              "; the query names no element path, so Bold Reports reads the document's first repeating element");
                }
                else
                {
                    primary.Node.Take("QualifiedName", "DataSet/Query (XML ElementPath)", path);
                }
            }
            else if (odata)
            {
                query = ODataQuery(primary, selected);
                primary.Node.Take("QualifiedName", "DataSet/Query/CommandText (OData entity set)", EntitySet(primary.Node));
            }
            else
            {
                query = Query(report, queried, selected, sqlExpressions, queriedLinks);
                query = CommandParameters(query, queryParameters);
            }

            _tables = tables;
            var dataSets = new List<XElement>
            {
                R.E("DataSet", new XAttribute("Name", dataSetName),
                    R.E("Query", R.E("DataSourceName", sourceName),
                        commandType == null ? null : R.E("CommandType", commandType),
                        R.E("CommandText", query),
                        queryParameters.Count == 0 ? null : R.E("QueryParameters", queryParameters)),
                    R.E("Fields", selected.Select(f => Field(f, aliased, xml))
                        .Concat(sqlExpressions.Select(s => R.E("Field", new XAttribute("Name", s.rdlName), R.E("DataField", s.rdlName), R.RdE("TypeName", TypeName(s.type))))))),
            };

            // Every other table: its own dataset, in Crystal's table order. The first table of another group of linked
            // tables reads its group (the report's dataset holds the head's group).
            foreach (TableInfo table in tables.Where(t => t != head && dataSetNames.ContainsKey(t)))
            {
                List<TableInfo> group = groups.First(g => g.Contains(table));
                List<TableInfo> members = FirstOf(group) == table && !group.Contains(head)
                    ? new[] { table }.Concat(group.Where(t => t != table && !t.IsProcedure)).ToList() : new List<TableInfo> { table };
                dataSets.Add(OwnDataSet(report, dataSetNames[table], members, links, IsUsed));
            }
            foreach (CNode field in unused)
            {
                field.Rest(MapStatus.NotApplicable, null, "field not used by the report; not selected (Crystal reads only used fields)");
            }

            foreach (XElement value in dataSets.Descendants(R.Ns + "QueryParameter").Select(q => q.Element(R.Ns + "Value")))
            {
                Match bound = Regex.Match(value.Value, @"^=Parameters!(\w+)\.Value$");
                if (bound.Success)
                {
                    _ctx.QueryParameterNames.Add(bound.Groups[1].Value);
                }
            }
            _ctx.RecordSelection = report.TextElement("RecordSelectionFormula");
            DataSets = R.E("DataSets", dataSets);
            return true;
        }

        /// <summary>
        /// The dataset of a table that is not the report's own (with its group when it is the first table of another group
        /// of linked tables): its own SELECT, joined by the group's links, of the columns the report uses, or of every
        /// column, listed, when it uses none. It reads the data source of its first table.
        /// </summary>
        XElement OwnDataSet(CNode report, string name, List<TableInfo> tables, List<CNode> links, Func<TableInfo, CNode, bool> isUsed)
        {
            List<SelectedField> Columns(bool all) => tables.SelectMany(t => t.Fields.Where(f => all || isUsed(t, f))
                .Select(f => new SelectedField { Table = t, Field = f, Name = f.Peek("Name"), Type = f.Peek("Type") })).ToList();
            List<SelectedField> fields = Columns(false);
            if (fields.Count == 0)
            {
                fields = Columns(true);
                fields.ForEach(f => f.Field.Rest(MapStatus.Mapped, "DataSet/Fields/Field", "column of dataset " + name + ", which lists every column: the report uses no field of " +
                                                                                            string.Join(", ", tables.Select(t => t.Alias))));
            }
            FieldNames(fields);
            // A table the report's dataset cannot join (XmlFields): the formulas read its fields from here.
            foreach (SelectedField f in fields.Where(f => _ctx.Context.GetTableDataSet(f.Table.Alias) == name))
            {
                _ctx.Context.WithFieldName(f.Table.Alias, f.Name, f.RdlName);
                _ctx.Context.WithField(f.Table.Alias, f.Name, FormulaContext.ToFormulaType(f.Type));
            }
            TableInfo first = tables[0];
            bool xml = first.Target.Provider == "XML";
            bool odata = first.Target.Provider == "OData";
            if (odata)
            {
                fields = fields.Where(f => f.Table == first).ToList();
            }
            if (xml && first.Target.AdoNetXml)
            {
                // The relation key columns the data set adds are not in the document.
                fields = fields.Where(f => !RelationKey(f.Name, _tables ?? tables)).ToList();
            }
            List<CNode> own = links.Where(l => tables.Any(t => Is(l.Peek("SourceTableAlias"), t)) && tables.Any(t => Is(l.Peek("TargetTableAlias"), t))).ToList();
            var parameters = new List<XElement>();
            string query = For(first.Target, () => xml
                ? XmlQuery(XmlElementPath(first.Target.ConnectString, first.QualifiedName ?? first.Alias))
                : odata ? ODataQuery(first, fields)
                : CommandParameters(Query(report, tables, fields, new List<(string, string, string)>(), own).Replace(ColumnsEnd, string.Empty), parameters));
            return R.E("DataSet", new XAttribute("Name", name),
                R.E("Query", R.E("DataSourceName", first.Source), R.E("CommandText", query), parameters.Count == 0 ? null : R.E("QueryParameters", parameters)),
                R.E("Fields", fields.Select(f => Field(f, !xml && !odata, xml))));
        }

        /// <summary>Runs <paramref name="build"/> with the SQL dialect and provider of <paramref name="target"/>.</summary>
        T For<T>(DatabaseTarget target, Func<T> build)
        {
            (SqlDialect dialect, string provider) = (_dialect, _provider);
            (_dialect, _provider) = (target.Dialect, target.Provider);
            try
            {
                return build();
            }
            finally
            {
                (_dialect, _provider) = (dialect, provider);
            }
        }

        /// <summary>Each field's RDL name: the field name, or table_field where two tables share a name. Returns the names.</summary>
        static HashSet<string> FieldNames(List<SelectedField> fields)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (SelectedField f in fields)
            {
                bool shared = fields.Count(o => string.Equals(o.Name, f.Name, StringComparison.OrdinalIgnoreCase)) > 1;
                f.RdlName = RdlNames.Unique(RdlNames.Identifier(shared ? f.Table.Alias + "_" + f.Name : f.Name, "Field"), names);
            }
            return names;
        }

        static XElement Field(SelectedField f, bool aliased, bool xml = false)
        {
            // Bold's XML data source converts a value with Boolean.Parse, which refuses the 0/1 a data set writes for a bit
            // column: such a field is read as text (VB compares "1" with True as True, so the report's tests still hold).
            string type = TypeName(f.Type);
            if (xml && type == "System.Boolean")
            {
                type = "System.String";
            }
            return R.E("Field", new XAttribute("Name", f.RdlName), R.E("DataField", aliased ? f.RdlName : f.XmlName ?? f.Name), R.RdE("TypeName", type));
        }

        /// <summary>
        /// The element path an ADO.NET (XML) report's dataset reads and the tables on it, or null when the report does not
        /// read such a document. The path is the deepest of the tables' paths (nested elements hold the rows), and of paths
        /// of one depth (sibling elements, as a data set of several tables related by key columns is written) the one with
        /// the most elements: Crystal's linked rows are the rows of that table.
        /// </summary>
        (string path, List<TableInfo> chain)? XmlPath(List<TableInfo> queried)
        {
            XmlDataFile data = _xmlData;
            if (data == null)
            {
                return null;
            }
            var paths = queried.ToDictionary(t => t, t => data.PathOf(t.QualifiedName ?? t.Alias));
            string deepest = paths.Values.Where(p => p != null).Select((p, i) => (p, i))
                .OrderByDescending(x => x.p.Count(c => c == '/')).ThenByDescending(x => data.Rows(x.p)).ThenBy(x => x.i).Select(x => x.p).FirstOrDefault();
            if (deepest == null)
            {
                return null;
            }
            bool OnPath(TableInfo t) => paths[t] != null && (paths[t] == deepest || deepest.StartsWith(paths[t] + "/", StringComparison.Ordinal));
            return (deepest, queried.Where(OnPath).OrderBy(t => paths[t].Count(c => c == '/')).ToList());
        }

        /// <summary>
        /// The tables on the element path of an ADO.NET (XML) report's rows (see <see cref="XmlPath"/>), or null when the
        /// report does not read such a document. Reads the document once (the connection's own reading of it is cached).
        /// </summary>
        List<TableInfo> XmlRows(List<TableInfo> queried)
        {
            DatabaseTarget probe = DatabaseTarget.Resolve(queried[0].Node.Obj("ConnectionInfo")?.Element, _tableCount);
            if (!probe.AdoNetXml)
            {
                return null;
            }
            probe.Locate(_ctx.DataFolders, _tableFiles);
            return AdoNetXml(probe).Provider == "XML" ? XmlPath(queried)?.chain : null;
        }

        /// <summary>
        /// The tables of an ADO.NET (XML) report read through one element path of the document: Bold Reports' XML data
        /// source flattens nested elements (Root/Header/Line/Detail gives one row per Detail with the values of its Line
        /// and Header), which is how Crystal's linked tables of a nested data set combine. A table that is not on that path
        /// (a sibling element) cannot be joined: its fields are read from its own dataset, its first row (its last after
        /// the data), which is the joined value when it has one row, as a document's header tables do. A key column the
        /// data set adds for a nested relation (Line_Id) is not in the document: it is left out, the nesting relates the
        /// rows. A field whose name a deeper element also has (in any case) reads that element, as Bold's reader does.
        /// Returns the path, or null when the document was not read here.
        /// </summary>
        string XmlFields(TableInfo primary, List<TableInfo> queried, List<CNode> queriedLinks, List<SelectedField> selected, DatabaseTarget target,
            Dictionary<TableInfo, string> dataSetNames)
        {
            XmlDataFile data = _xmlData;
            (string path, List<TableInfo> chain)? found = data != null && target.AdoNetXml ? XmlPath(queried) : null;
            if (found == null)
            {
                return null;
            }
            (string deepest, List<TableInfo> chain) = found.Value;
            var paths = queried.ToDictionary(t => t, t => data.PathOf(t.QualifiedName ?? t.Alias));
            int Depth(TableInfo t) => paths[t].Count(c => c == '/');

            foreach (SelectedField f in selected.Where(f => !chain.Contains(f.Table)).ToList())
            {
                if (dataSetNames.TryGetValue(f.Table, out string own))
                {
                    _ctx.Context.WithTableDataSet(f.Table.Alias, own);
                    f.Field.Approx("Name", "DataSet/Fields/Field (dataset " + own + ")", "Bold Reports' XML data source reads one element path (" + deepest + ") and cannot join " +
                                                                                     f.Table.Alias + ", which is not nested on it: the field is read from dataset " + own +
                                                                                     ", its first row (its last after the data), the joined value when " + f.Table.Alias + " has one row");
                    f.Field.Take("Type", "DataSet/Fields/Field/rd:TypeName (dataset " + own + ")", TypeName(f.Type));
                    f.Field.Rest(MapStatus.NotApplicable, null, "Crystal field bookkeeping (length, use count, kind)");
                }
                else
                {
                    f.Field.Rest(MapStatus.NoEquivalent, null, "Bold Reports' XML data source reads one element path (" + deepest + "); " + f.Table.Alias + " is not nested on it, so it cannot be joined as Crystal does");
                }
                selected.Remove(f);
            }
            foreach (CNode link in queriedLinks)
            {
                bool nested = chain.Any(t => Is(link.Peek("SourceTableAlias"), t)) && chain.Any(t => Is(link.Peek("TargetTableAlias"), t));
                if (nested)
                {
                    link.Rest(MapStatus.Mapped, "DataSet/Query (XML ElementPath)", "the tables are nested in the document (" + deepest + "): each row holds its own parent elements' values");
                }
                else
                {
                    link.Rest(MapStatus.Approximated, "DataSet (each table its own)", "Bold Reports' XML data source reads one element path (" + deepest +
                                                                                    ") and cannot join a table that is not nested on it: that table is read from its own dataset, its first row");
                }
            }

            foreach (SelectedField f in selected.ToList())
            {
                if (RelationKey(f.Name, queried))
                {
                    f.Field.Rest(MapStatus.NotApplicable, null, "a key column the ADO.NET data set adds for its nested " + f.Name.Substring(0, f.Name.Length - 3) +
                                                                " relation; it is not in the document, where the nesting relates the rows");
                    _syntheticKeys.Add("{" + f.Table.Alias + "." + f.Name + "}");
                    selected.Remove(f);
                    continue;
                }
                CNode deeper = chain.Where(t => Depth(t) > Depth(f.Table)).Reverse()
                    .SelectMany(t => t.Fields.Where(o => string.Equals(o.Peek("Name"), f.Name, StringComparison.OrdinalIgnoreCase))).FirstOrDefault();
                if (deeper != null)
                {
                    string name = deeper.Peek("Name");
                    f.XmlName = name;
                    f.Field.Approx("Name", "DataSet/Fields/Field/DataField", "Bold Reports' XML data source matches element names in any case and reads the deepest of a nested path: " +
                                                                              f.Table.Alias + "." + f.Name + " reads the nested element " + name);
                }
            }
            return deepest;
        }

        /// <summary>
        /// A column the ADO.NET data set adds when it reads nested XML (Parent_Id, Parent one of the tables), which the
        /// document does not have as an element.
        /// </summary>
        bool RelationKey(string name, IEnumerable<TableInfo> tables)
        {
            Match key = Regex.Match(name ?? string.Empty, @"^(?<parent>.+)_Id$", RegexOptions.IgnoreCase);
            string parent = key.Groups["parent"].Value;
            return key.Success && _xmlData != null && !_xmlData.Names.Contains(name) &&
                   tables.Any(t => string.Equals(t.Alias, parent, StringComparison.OrdinalIgnoreCase) || string.Equals(t.QualifiedName, parent, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The ADO.NET relation key columns of an XML report ({Table.Parent_Id}), not in its document.</summary>
        readonly HashSet<string> _syntheticKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static bool Is(string alias, TableInfo t) => string.Equals(alias, t.Alias, StringComparison.OrdinalIgnoreCase);

        /// <summary>The groups of tables Crystal's links join (each in Crystal's table order), in the order of their first table.</summary>
        static List<List<TableInfo>> LinkGroups(List<TableInfo> tables, List<CNode> links)
        {
            var groupOf = tables.ToDictionary(t => t, t => new List<TableInfo> { t });
            foreach (CNode link in links)
            {
                TableInfo a = tables.FirstOrDefault(t => Is(link.Peek("SourceTableAlias"), t));
                TableInfo b = tables.FirstOrDefault(t => Is(link.Peek("TargetTableAlias"), t));
                if (a == null || b == null || groupOf[a] == groupOf[b])
                {
                    continue;
                }
                List<TableInfo> merged = groupOf[a], joined = groupOf[b];
                merged.AddRange(joined);
                joined.ForEach(t => groupOf[t] = merged);
            }
            return tables.Select(t => groupOf[t]).Distinct().Select(g => g.OrderBy(tables.IndexOf).ToList()).ToList();
        }

        /// <summary>
        /// The query of Bold Reports' OData data source, as its Report Designer writes it: the entity set and the columns
        /// it hides (the table's columns the dataset does not read); the others are read by name.
        /// </summary>
        static string ODataQuery(TableInfo table, List<SelectedField> fields)
        {
            var read = new HashSet<string>(fields.Where(f => f.Table == table).Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
            var hidden = table.Fields.Select(f => f.Peek("Name")).Where(n => !string.IsNullOrEmpty(n) && !read.Contains(n))
                .Select(n => new Dictionary<string, object> { ["Name"] = n, ["IsHidden"] = true, ["AliasName"] = string.Empty }).ToList();
            return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(new Dictionary<string, object> { ["Name"] = EntitySet(table.Node), ["Columns"] = hidden });
        }

        /// <summary>The OData entity set of a table: Crystal names it Model.Container/Invoices.</summary>
        static string EntitySet(CNode table)
        {
            string name = (table.Peek("QualifiedName") ?? table.Peek("Name") ?? table.Peek("Alias") ?? string.Empty).Trim();
            int slash = name.LastIndexOf('/');
            return slash >= 0 ? name.Substring(slash + 1) : name;
        }

        static string XmlQuery(string path) =>
            path == null ? "<Query></Query>" : "<Query><ElementPath IgnoreNamespaces=\"true\">" + System.Security.SecurityElement.Escape(path) + "</ElementPath></Query>";

        /// <summary>
        /// A dataset listing the distinct values of a database field, for a parameter whose Crystal pick list is read
        /// from that field (browse field). Returns the dataset name, or null when the field is not in the report's tables.
        /// A cascading prompt's values are those that go with the value of each parent (<paramref name="parents"/>, whose
        /// <see cref="ParentPrompt.Problem"/> or <see cref="ParentPrompt.Condition"/> this sets): a WHERE on the parent's
        /// browse column, bound to the parent report parameter, its table joined as Crystal's links join it.
        /// </summary>
        public string ValuesDataSet(string fieldReference, string parameterName, IList<ParentPrompt> parents = null)
        {
            Match m = FieldReference.Match(fieldReference ?? string.Empty);
            if (!m.Success || DataSets == null || _tables == null)
            {
                return null;
            }
            TableInfo table = _tables.FirstOrDefault(t => Is(m.Groups["table"].Value.Trim(), t));
            if (table == null || !TableQuery(table))
            {
                return null;
            }
            string field = m.Groups["field"].Value.Trim();
            string name = _ctx.Names.Unique(parameterName + "_Values", "ParameterValues");
            var queryParameters = new List<XElement>();
            string query = For(table.Target, () =>
            {
                var joined = new List<TableInfo> { table };
                var from = new StringBuilder(QuoteQualified(table.QualifiedName) + " " + Quote(table.Alias));
                var where = new List<string>();
                foreach (ParentPrompt parent in parents ?? new List<ParentPrompt>())
                {
                    string condition = ParentCondition(parent, table, joined, from);
                    if (condition != null)
                    {
                        where.Add(condition);
                    }
                }
                string sql = "SELECT DISTINCT " + Quote(table.Alias) + "." + Quote(field) + " AS " + Quote("Value") + "\r\nFROM " + from +
                             (where.Count == 0 ? string.Empty : "\r\nWHERE " + string.Join("\r\n  AND ", where)) + "\r\nORDER BY 1";
                return CommandParameters(sql, queryParameters);
            });
            DataSets.Add(R.E("DataSet", new XAttribute("Name", name),
                R.E("Query", R.E("DataSourceName", table.Source), R.E("CommandText", query), queryParameters.Count == 0 ? null : R.E("QueryParameters", queryParameters)),
                R.E("Fields", R.E("Field", new XAttribute("Name", "Value"), R.E("DataField", "Value")))));
            return name;
        }

        /// <summary>A table read by a SQL query of its own (not a command, a stored procedure, an XML document or an OData service).</summary>
        static bool TableQuery(TableInfo table) =>
            table.CommandText == null && !table.IsProcedure && table.Target != null && table.Target.Provider != "XML" && table.Target.Provider != "OData";

        /// <summary>
        /// The condition a cascading prompt's values meet for one parent (its browse column equal to, or for a multi-value
        /// parent in, the parent's value, as a {?Parent} marker that becomes the query parameter), joining the parent's
        /// table to <paramref name="from"/> through Crystal's links when it is another table. Null, with the parent's
        /// <see cref="ParentPrompt.Problem"/> set, when the values cannot be filtered so.
        /// </summary>
        string ParentCondition(ParentPrompt parent, TableInfo child, List<TableInfo> joined, StringBuilder from)
        {
            if (parent.Problem != null)
            {
                return null;
            }
            Match m = FieldReference.Match(parent.BrowseField ?? string.Empty);
            TableInfo table = m.Success ? _tables.FirstOrDefault(t => Is(m.Groups["table"].Value.Trim(), t)) : null;
            bool named = _provider == "SQL" || _provider == "PostgreSQL" || _provider == "MySQL" || _provider == "MariaDB" || _provider == "Oracle";
            if (parent.BrowseField == null)
            {
                parent.Problem = "parent " + parent.Name + " has no list of values read from a database field, so the column its value selects is not known";
            }
            else if (parent.Range)
            {
                parent.Problem = "parent " + parent.Name + " is a range parameter (a From/To pair in RDL)";
            }
            else if (table == null || !TableQuery(table))
            {
                parent.Problem = "the browse field of parent " + parent.Name + " (" + parent.BrowseField + ") is not a column of a table query";
            }
            else if (parent.MultiValue && !named)
            {
                parent.Problem = "parent " + parent.Name + " takes several values and the " + _provider + " data source binds query parameters by position (?), one value each";
            }
            if (parent.Problem != null)
            {
                return null;
            }

            if (!joined.Contains(table))
            {
                List<(CNode link, TableInfo from, TableInfo to)> path = LinkPath(joined, table);
                if (path == null)
                {
                    parent.Problem = "no Crystal link joins " + child.Alias + " to " + table.Alias + ", the table of parent " + parent.Name + "'s browse field";
                    return null;
                }
                TableInfo other = path.Select(p => p.to).FirstOrDefault(t => !TableQuery(t) || t.Source != child.Source);
                if (other != null)
                {
                    parent.Problem = other.Alias + " (on the way to parent " + parent.Name + "'s table) " +
                                     (TableQuery(other) ? "is on another data source than " + child.Alias + ": one query cannot join them" : "is not read by a table query");
                    return null;
                }
                foreach ((CNode link, _, TableInfo next) in path)
                {
                    // Only the rows that have the parent's value are listed, so an outer link keeps no other row: every
                    // link is an inner join with the link's comparison.
                    (string[] sourceFields, string[] targetFields) = LinkFields(link);
                    string op = Join(link.Peek("JoinType")).op;
                    string condition = string.Join(" AND ", sourceFields.Zip(targetFields, (s, t) =>
                        Quote(link.Peek("SourceTableAlias")) + "." + Quote(s) + " " + op + " " + Quote(link.Peek("TargetTableAlias")) + "." + Quote(t)));
                    if (_dialect == SqlDialect.Access && joined.Count > 1)
                    {
                        // Access nests every join after the first in parentheses.
                        from.Insert(0, "(").Append(')');
                    }
                    from.Append("\r\n  INNER JOIN ").Append(QuoteQualified(next.QualifiedName)).Append(' ').Append(Quote(next.Alias)).Append(" ON ").Append(condition);
                    joined.Add(next);
                }
            }
            string column = Quote(table.Alias) + "." + Quote(m.Groups["field"].Value.Trim());
            string marker = "{?" + parent.Name + "}";
            parent.Condition = column + (parent.MultiValue ? " IN (" + marker + ")" : " = " + marker);
            return parent.Condition;
        }

        /// <summary>
        /// The links (each with the table it starts from and the table it adds) that join <paramref name="target"/> to the
        /// tables already joined, by the fewest links; null when no chain of links joins them.
        /// </summary>
        List<(CNode link, TableInfo from, TableInfo to)> LinkPath(List<TableInfo> joined, TableInfo target)
        {
            var reached = joined.ToDictionary(t => t, t => new List<(CNode, TableInfo, TableInfo)>());
            var queue = new Queue<TableInfo>(joined);
            while (queue.Count > 0)
            {
                TableInfo at = queue.Dequeue();
                foreach (CNode link in _links ?? new List<CNode>())
                {
                    TableInfo next = Is(link.Peek("SourceTableAlias"), at) ? _tables.FirstOrDefault(t => Is(link.Peek("TargetTableAlias"), t))
                        : Is(link.Peek("TargetTableAlias"), at) ? _tables.FirstOrDefault(t => Is(link.Peek("SourceTableAlias"), t)) : null;
                    if (next == null || reached.ContainsKey(next))
                    {
                        continue;
                    }
                    reached[next] = new List<(CNode, TableInfo, TableInfo)>(reached[at]) { (link, at, next) };
                    if (next == target)
                    {
                        return reached[next];
                    }
                    queue.Enqueue(next);
                }
            }
            return null;
        }

        /// <summary>The fields a link compares, on its source table and on its target table, in pairs.</summary>
        static (string[] source, string[] target) LinkFields(CNode link)
        {
            string[] sourceFields = link.Items("SourceFieldNames").Select(v => v.Text).ToArray();
            string[] targetFields = link.Items("TargetFieldNames").Select(v => v.Text).ToArray();
            if (sourceFields.Length == 0)
            {
                sourceFields = new[] { link.Peek("SourceFieldNames/Value") };
                targetFields = new[] { link.Peek("TargetFieldNames/Value") };
            }
            return (sourceFields, targetFields);
        }

        /// <summary>A parent parameter of a cascading prompt, and what became of it in the child's list of values.</summary>
        internal sealed class ParentPrompt
        {
            /// <summary>The parent's Crystal name.</summary>
            public string Name;

            /// <summary>The parent's browse field ({Table.Field}), or null when its values are not read from the database.</summary>
            public string BrowseField;

            public bool MultiValue;

            public bool Range;

            /// <summary>The WHERE condition written (with the parent's {?Name} marker before it became a query parameter).</summary>
            public string Condition;

            /// <summary>Why the child's values are not filtered by this parent, or null.</summary>
            public string Problem;
        }

        // ----- The report's dataset: what it is, and its record limit ---------------------------------------------------

        enum Head
        {
            Table,
            Command,
            Procedure,
            Xml,
            OData,
        }

        /// <summary>What the report's dataset reads.</summary>
        Head _head;

        /// <summary>The application supplies the report's rows at run time: its query is not run.</summary>
        bool _application;

        /// <summary>The alias of the command the report's dataset reads, or null.</summary>
        string _commandAlias;

        /// <summary>The report's dataset reads its command as a derived table (SELECT "Command".* ... FROM (command) "Command").</summary>
        bool _commandWrapped;

        /// <summary>The report's table links.</summary>
        List<CNode> _links;

        /// <summary>
        /// Makes the report's dataset read at most <paramref name="records"/> rows, in the SQL of its database: TOP (SQL
        /// Server, Access), LIMIT (MySQL, MariaDB, PostgreSQL), FETCH FIRST ... ROWS ONLY (Oracle, DB2). A command is read
        /// as a derived table for it. Returns the ledger status, RDL target and note for Crystal's record limit: not
        /// written (NoEquivalent) where a limit in the query would not keep Crystal's records, or no query reads them.
        /// </summary>
        public (MapStatus status, string target, string note) LimitRecords(long records)
        {
            XElement dataSet = DataSets?.Element(R.Ns + "DataSet");
            XElement command = dataSet?.Element(R.Ns + "Query")?.Element(R.Ns + "CommandText");
            if (command == null)
            {
                return (MapStatus.NotApplicable, null, "the report reads no records (its RDL has no dataset), so no record limit applies");
            }
            string selection = _ctx.Report.TextElement("RecordSelectionFormula");
            string refusal =
                _head == Head.Procedure ? "the report reads a stored procedure, which RDL calls by name: the rows it returns cannot be limited in the query"
                : _head == Head.Xml ? "the report reads an XML document: Bold Reports' XML data source has no row limit"
                : _head == Head.OData ? "the report reads an OData service: Bold Reports' OData data source has no row limit"
                : _application ? "the application supplies the rows at run time: the dataset's query is not run, so a row limit in it would not apply"
                : dataSet.Element(R.Ns + "Filters") != null ? "the record selection formula is written as a filter of the dataset, applied to the rows the query returns: " +
                                                              "a row limit in the query would cut the rows before the selection"
                : !string.IsNullOrWhiteSpace(selection) ? "the record selection formula is not applied by the dataset (it was not translated): a row limit in the query " +
                                                          "would keep other records than Crystal keeps"
                : _dialect == SqlDialect.Ansi ? "the database's SQL dialect is not known (" + _provider + " data source), so no row limit clause can be chosen for it"
                : null;
            if (refusal == null && _head == Head.Command && !_commandWrapped)
            {
                // The command as it is: read it as a derived table, which the limit then applies to.
                string why = DerivedTableRefusal(command.Value);
                if (why != null)
                {
                    refusal = "the command cannot be read as a derived table (" + why + "), so its rows cannot be limited";
                }
                else
                {
                    command.Value = "SELECT " + Quote(_commandAlias) + ".*\r\nFROM (" + WithoutFinalSemicolon(command.Value.Trim()) + ") " + Quote(_commandAlias);
                    _commandWrapped = true;
                }
            }
            if (refusal != null)
            {
                return (MapStatus.NoEquivalent, null, refusal);
            }

            string n = records.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string clause;
            switch (_dialect)
            {
                case SqlDialect.SqlServer:
                case SqlDialect.Access:
                    clause = "TOP " + n;
                    command.Value = Regex.Replace(command.Value, @"^\s*SELECT\s+(DISTINCT\s+)?", "$0" + clause + " ", RegexOptions.IgnoreCase);
                    break;
                case SqlDialect.MySql:
                case SqlDialect.PostgreSql:
                    clause = "LIMIT " + n;
                    command.Value = command.Value.TrimEnd() + "\r\n" + clause;
                    break;
                default:
                    clause = "FETCH FIRST " + n + " ROWS ONLY";
                    command.Value = command.Value.TrimEnd() + "\r\n" + clause;
                    break;
            }
            string note = "the query reads the first " + n + " rows the database returns; Crystal stops reading after " + n + " records, in the order the database returns them" +
                          (_dialect == SqlDialect.Oracle ? " (FETCH FIRST needs Oracle 12c or later)" : string.Empty);
            return (MapStatus.Approximated, "DataSet/Query/CommandText (" + clause + ")", note);
        }

        /// <summary>
        /// Why a command cannot be read as a derived table (SELECT ... FROM (command) alias), or null when it can: it must
        /// be one SELECT statement, without a final ORDER BY (a derived table keeps no order; SQL Server refuses it).
        /// </summary>
        internal static string DerivedTableRefusal(string command)
        {
            string top = TopLevel(command ?? string.Empty);
            Match first = Regex.Match(top, @"^\s*(?<word>\w+)");
            if (!first.Success || !first.Groups["word"].Value.Equals("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                return "it does not start with SELECT" + (first.Success ? " but with " + first.Groups["word"].Value.ToUpperInvariant() : string.Empty);
            }
            if (Regex.IsMatch(top.TrimEnd().TrimEnd(';'), ";"))
            {
                return "it holds more than one statement";
            }
            if (Regex.IsMatch(top, @"(?i)\bORDER\s+BY\b"))
            {
                return "it orders its rows (ORDER BY), which a derived table does not keep";
            }
            return null;
        }

        /// <summary>
        /// The SQL with what is not at its top level blanked: string literals, quoted names, comments, and everything
        /// inside brackets. The same length, so a position found in it is the position in the SQL.
        /// </summary>
        static string TopLevel(string sql)
        {
            var top = new StringBuilder(sql.Length);
            int depth = 0;
            for (int i = 0; i < sql.Length; i++)
            {
                char c = sql[i];
                char close = c == '\'' ? '\'' : c == '"' ? '"' : c == '`' ? '`' : c == '[' ? ']' : '\0';
                if (close != '\0')
                {
                    int end = sql.IndexOf(close, i + 1);
                    while (end >= 0 && close != ']' && end + 1 < sql.Length && sql[end + 1] == close)
                    {
                        end = sql.IndexOf(close, end + 2);
                    }
                    end = end < 0 ? sql.Length - 1 : end;
                    top.Append(' ', end - i + 1);
                    i = end;
                    continue;
                }
                if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
                {
                    int end = sql.IndexOf('\n', i);
                    end = end < 0 ? sql.Length - 1 : end;
                    top.Append(' ', end - i + 1);
                    i = end;
                    continue;
                }
                if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
                {
                    int end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    end = end < 0 ? sql.Length - 1 : end + 1;
                    top.Append(' ', end - i + 1);
                    i = end;
                    continue;
                }
                if (c == '(')
                {
                    depth++;
                }
                top.Append(depth > 0 ? ' ' : c);
                if (c == ')' && depth > 0)
                {
                    depth--;
                }
            }
            return top.ToString();
        }

        /// <summary>A command without the semicolon that ends it (a derived table holds no statement end).</summary>
        static string WithoutFinalSemicolon(string command) => command.TrimEnd().TrimEnd(';').TrimEnd();

        /// <summary>
        /// A SQL expression of a report on a command, its references to the command's columns ("Command"."Col",
        /// Command.Col, [Command].[Col], `Command`.`Col`) pointed at the derived table of that alias, quoted in the
        /// database's way. String literals are left as they are.
        /// </summary>
        string OnDerivedTable(string expression, string alias)
        {
            string a = Regex.Escape(alias);
            var reference = new Regex("'(?:[^']|'')*'|(?<![\\w\"`\\]])(?:\"" + a + "\"|`" + a + "`|\\[" + a + "\\]|\\b" + a + "\\b)\\s*\\.\\s*" +
                                      "(?:\"(?<column>[^\"]+)\"|`(?<column>[^`]+)`|\\[(?<column>[^\\]]+)\\]|(?<column>\\w+))", RegexOptions.IgnoreCase);
            return reference.Replace(expression, m => m.Groups["column"].Success ? Quote(alias) + "." + Quote(m.Groups["column"].Value) : m.Value);
        }

        // Where the query's select list ends (removed by Finish): the row-number column for Next is added there.
        const string ColumnsEnd = " /*RptToRdl:columns*/";
        const string RowField = "RptToRdl_Row";
        bool _distinct;
        string _rowOrder;
        bool _rowUsed;

        /// <summary>
        /// Crystal's record order (the groups, then the record sorts) as an ORDER BY of the query, for Next. Each key is a
        /// field reference ({table.field}), its date interval when the group is on a period, and its direction. A key
        /// that is not a column of the query (a formula, a summary) leaves the order unknown, and Next untranslated.
        /// </summary>
        public void SetRecordOrder(IEnumerable<(string field, string interval, bool descending)> keys)
        {
            _rowOrder = null;
            bool numbered = _dialect == SqlDialect.SqlServer || _dialect == SqlDialect.PostgreSql || _dialect == SqlDialect.MySql || _dialect == SqlDialect.Oracle;
            if (!numbered || _provider == "XML" || _distinct || DataSets == null || _tables == null)
            {
                return;
            }
            var order = new List<string>();
            foreach ((string field, string interval, bool descending) in keys)
            {
                Match m = FieldReference.Match(field ?? string.Empty);
                TableInfo table = m.Success && m.Value == field.Trim()
                    ? _tables.FirstOrDefault(t => string.Equals(t.Alias, m.Groups["table"].Value.Trim(), StringComparison.OrdinalIgnoreCase)) : null;
                if (table == null || table.Type.IndexOf("Procedure", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return;
                }
                string column = Quote(table.Alias) + "." + Quote(m.Groups["field"].Value.Trim());
                string key = Period(column, interval);
                if (key == null)
                {
                    return;
                }
                order.Add(key + (descending ? " DESC" : string.Empty));
            }
            // No key: any order (Oracle's window needs one; a constant is enough there).
            _rowOrder = order.Count == 0 ? (_dialect == SqlDialect.Oracle ? "NULL" : "(SELECT NULL)") : string.Join(", ", order);
        }

        // A date group's period in the database's SQL (the order of the periods, then the record sorts inside each). Weeks
        // start on Sunday, as Crystal's do. Null when the dialect has no such expression here.
        string Period(string column, string interval)
        {
            string c = column;
            string kind = (interval ?? string.Empty).Replace("crDateCondition", string.Empty);
            if (kind.Length == 0)
            {
                return column;
            }
            switch (_dialect)
            {
                case SqlDialect.SqlServer:
                    switch (kind)
                    {
                        case "Daily": return "CAST(" + c + " AS date)";
                        case "Weekly": return "DATEADD(day, 1 - DATEPART(weekday, " + c + "), CAST(" + c + " AS date))";
                        case "SemiMonthly": return "(YEAR(" + c + ") * 100 + MONTH(" + c + ")) * 2 + CASE WHEN DAY(" + c + ") <= 15 THEN 0 ELSE 1 END";
                        case "Monthly": return "YEAR(" + c + ") * 100 + MONTH(" + c + ")";
                        case "Quarterly": return "YEAR(" + c + ") * 10 + DATEPART(quarter, " + c + ")";
                        case "SemiAnnually": return "YEAR(" + c + ") * 10 + CASE WHEN MONTH(" + c + ") <= 6 THEN 1 ELSE 2 END";
                        case "Annually": return "YEAR(" + c + ")";
                        case "ByHour": return "DATEADD(hour, DATEDIFF(hour, 0, " + c + "), 0)";
                        case "ByMinute": return "DATEADD(minute, DATEDIFF(minute, 0, " + c + "), 0)";
                    }
                    break;
                case SqlDialect.PostgreSql:
                case SqlDialect.Oracle:
                    string Part(string part) => "EXTRACT(" + part + " FROM " + c + ")";
                    bool pg = _dialect == SqlDialect.PostgreSql;
                    switch (kind)
                    {
                        case "Daily": return pg ? "CAST(" + c + " AS date)" : "TRUNC(" + c + ")";
                        case "Weekly": return pg ? "CAST(" + c + " AS date) - CAST(" + Part("DOW") + " AS integer)" : null;
                        case "SemiMonthly": return "(" + Part("YEAR") + " * 100 + " + Part("MONTH") + ") * 2 + CASE WHEN " + Part("DAY") + " <= 15 THEN 0 ELSE 1 END";
                        case "Monthly": return Part("YEAR") + " * 100 + " + Part("MONTH");
                        case "Quarterly": return Part("YEAR") + " * 10 + " + (pg ? Part("QUARTER") : "TO_NUMBER(TO_CHAR(" + c + ", 'Q'))");
                        case "SemiAnnually": return Part("YEAR") + " * 10 + CASE WHEN " + Part("MONTH") + " <= 6 THEN 1 ELSE 2 END";
                        case "Annually": return Part("YEAR");
                        case "ByHour": return pg ? "date_trunc('hour', " + c + ")" : "TRUNC(" + c + ", 'HH24')";
                        case "ByMinute": return pg ? "date_trunc('minute', " + c + ")" : "TRUNC(" + c + ", 'MI')";
                    }
                    break;
                case SqlDialect.MySql:
                    switch (kind)
                    {
                        case "Daily": return "DATE(" + c + ")";
                        case "Weekly": return "DATE_SUB(DATE(" + c + "), INTERVAL DAYOFWEEK(" + c + ") - 1 DAY)";
                        case "SemiMonthly": return "(YEAR(" + c + ") * 100 + MONTH(" + c + ")) * 2 + CASE WHEN DAY(" + c + ") <= 15 THEN 0 ELSE 1 END";
                        case "Monthly": return "YEAR(" + c + ") * 100 + MONTH(" + c + ")";
                        case "Quarterly": return "YEAR(" + c + ") * 10 + QUARTER(" + c + ")";
                        case "SemiAnnually": return "YEAR(" + c + ") * 10 + CASE WHEN MONTH(" + c + ") <= 6 THEN 1 ELSE 2 END";
                        case "Annually": return "YEAR(" + c + ")";
                        case "ByHour": return "DATE_FORMAT(" + c + ", '%Y-%m-%d %H:00:00')";
                        case "ByMinute": return "DATE_FORMAT(" + c + ", '%Y-%m-%d %H:%i:00')";
                    }
                    break;
            }
            return null;
        }

        /// <summary>The data set field numbering the rows in Crystal's record order (for Next), or null when the query cannot.</summary>
        public string NextRowField()
        {
            if (_rowOrder == null)
            {
                return null;
            }
            _rowUsed = true;
            return RowField;
        }

        /// <summary>Completes the query: the row-number column when Next used it.</summary>
        public void Finish()
        {
            XElement dataSet = DataSets?.Element(R.Ns + "DataSet");
            XElement command = dataSet?.Element(R.Ns + "Query")?.Element(R.Ns + "CommandText");
            if (command == null || !command.Value.Contains(ColumnsEnd))
            {
                return;
            }
            if (!_rowUsed)
            {
                command.Value = command.Value.Replace(ColumnsEnd, string.Empty);
                return;
            }
            // The data set is read in the same order, so rows with equal keys keep one order in the query and the report.
            command.Value = command.Value.Replace(ColumnsEnd, ",\r\n       ROW_NUMBER() OVER (ORDER BY " + _rowOrder + ") AS " + Quote(RowField)) +
                            "\r\nORDER BY " + Quote(RowField);
            dataSet.Element(R.Ns + "Fields").Add(R.E("Field", new XAttribute("Name", RowField), R.E("DataField", RowField), R.RdE("TypeName", "System.Int64")));
        }

        /// <summary>Adds the record selection formula as a dataset filter (called once formulas, groups and parameters are known).</summary>
        /// <param name="selectionText">a selection to use in place of the report's own (null: the report's)</param>
        public void AddRecordSelection(string selectionText = null)
        {
            CNode report = _ctx.Report;
            string selection = selectionText ?? report.TextElement("RecordSelectionFormula");
            report.RecordText("SavedDataSelectionFormula", MapStatus.NotApplicable, null, "applies to data saved inside the .rpt; RDL reads live data");
            if (DataSets == null || string.IsNullOrWhiteSpace(selection))
            {
                return;
            }
            string keyNote = null;
            if (_syntheticKeys.Count > 0 && _syntheticKeys.Any(k => selection.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                // Conditions on an ADO.NET relation key ({Shipment.BOLLine_Id} = 0) pick which nested rows Crystal joins; in the
                // XML document each row already holds its own parent and child elements, and the key column is not there.
                keyNote = "conditions on ADO.NET relation keys (" + string.Join(", ", _syntheticKeys.Where(k => selection.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0)) +
                          ") are left out: the key columns are not in the XML document, whose nesting relates each row to its own parent and child elements";
                List<string> parts = AndParts(selection);
                bool KeyTest(string part) => _syntheticKeys.Any(k => part.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0);
                if (parts == null || parts.Where(KeyTest).Any(p => Regex.IsMatch(p, @"(?i)\b(and|or|not)\b")))
                {
                    report.RecordText("RecordSelectionFormula", MapStatus.NoEquivalent, "DataSet/Filters", "the selection tests ADO.NET relation keys inside a compound condition: " + keyNote);
                    return;
                }
                selection = string.Join(" and ", parts.Where(p => !KeyTest(p)));
                if (string.IsNullOrWhiteSpace(selection))
                {
                    report.RecordText("RecordSelectionFormula", MapStatus.Approximated, "DataSet (no filter)", keyNote);
                    return;
                }
            }
            string expression = _ctx.Formulas.Translate(selection, FieldScopeMode.Row, "record selection");
            if (expression == null)
            {
                if (_ctx.Formulas.LastError == null)
                {
                    report.RecordText("RecordSelectionFormula", MapStatus.NotApplicable, null, "empty selection formula");
                }
                else
                {
                    report.RecordText("RecordSelectionFormula", MapStatus.NoEquivalent, "DataSet/Filters", "selection formula not translated: " + _ctx.Formulas.LastError);
                }
                return;
            }
            XElement dataSet = DataSets.Element(R.Ns + "DataSet");
            dataSet.Add(R.E("Filters", R.E("Filter",
                R.E("FilterExpression", expression),
                R.E("Operator", "Equal"),
                R.E("FilterValues", R.E("FilterValue", new XAttribute("DataType", "Boolean"), "true")))));
            report.RecordText("RecordSelectionFormula", keyNote == null ? MapStatus.Mapped : MapStatus.Approximated, "DataSet/Filters/Filter", keyNote == null ? expression : expression + "; " + keyNote);
        }

        /// <summary>
        /// The conditions a Crystal formula joins with "and" at its top level, each without the brackets around it; null
        /// when it also has a top-level "or" or "not" (the conditions cannot be dropped one by one).
        /// </summary>
        internal static List<string> AndParts(string formula)
        {
            string Unwrap(string text)
            {
                string t = text.Trim();
                while (t.Length > 1 && t[0] == '(' && t[t.Length - 1] == ')' && Depths(t).Take(t.Length - 1).All(d => d > 0))
                {
                    t = t.Substring(1, t.Length - 2).Trim();
                }
                return t;
            }
            // The bracket depth after each character; inside a string, a depth no top-level word has.
            IEnumerable<int> Depths(string t)
            {
                int depth = 0;
                char quote = '\0';
                foreach (char c in t)
                {
                    if (quote != '\0')
                    {
                        quote = c == quote ? '\0' : quote;
                        yield return depth + 1000;
                        continue;
                    }
                    else if (c == '"' || c == '\'')
                    {
                        quote = c;
                    }
                    else if (c == '(')
                    {
                        depth++;
                    }
                    else if (c == ')')
                    {
                        depth--;
                    }
                    yield return depth;
                }
            }
            string text = Unwrap(formula ?? string.Empty);
            int[] depths = Depths(text).ToArray();
            var parts = new List<string>();
            int start = 0;
            foreach (Match word in Regex.Matches(text, @"(?i)\b(and|or|not)\b"))
            {
                if (word.Index > 0 && depths[word.Index - 1] != 0)
                {
                    continue;
                }
                if (!word.Value.Equals("and", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
                parts.Add(Unwrap(text.Substring(start, word.Index - start)));
                start = word.Index + word.Length;
            }
            parts.Add(Unwrap(text.Substring(start)));
            return parts.Where(p => p.Length > 0).ToList();
        }

        TableInfo Table(CNode table)
        {
            var info = new TableInfo
            {
                Node = table,
                Alias = table.Peek("Alias") ?? table.Peek("Name"),
                QualifiedName = table.Take("QualifiedName", "DataSet/Query/CommandText (FROM)") ?? table.Peek("Name"),
                CommandText = table.Peek("CommandText"),
                Connection = string.Join("|", (table.Find("ConnectionInfo")?.Descendants() ?? Enumerable.Empty<XElement>()).Where(e => !e.HasElements).Select(e => (string)e.Attribute("key") + "=" + e.Value)),
                Fields = table.Items("DataFields").ToList(),
                Type = table.Take("TableType", "DataSet/Query/CommandType") ?? "Table",
            };
            table.Take("Name", "DataSet/Query/CommandText", "table name");
            if (info.CommandText != null)
            {
                table.Take("CommandText", "DataSet/Query/CommandText", "Crystal command used as a derived table");
            }
            // A command's (or procedure's) parameter list: the {?name} markers of its text become query parameters bound
            // to the report parameters of the same name, which carry the prompts, types and values.
            foreach (CNode parameter in table.Items("Parameters"))
            {
                parameter.Rest(MapStatus.Mapped, "DataSet/Query/QueryParameters/QueryParameter", "query parameter bound to report parameter " + (parameter.Peek("Name") ?? string.Empty));
            }
            return info;
        }

        /// <summary>
        /// The RDL data source for a table's Crystal connection (<see cref="DatabaseTarget"/>), recorded in the ledger: a
        /// connection no RDL data provider reads is NoEquivalent, one read differently is Approximated.
        /// </summary>
        DatabaseTarget Connection(CNode table)
        {
            CNode info = table.Obj("ConnectionInfo");
            DatabaseTarget target = DatabaseTarget.Resolve(info?.Element, _tableCount);
            target.Locate(_ctx.DataFolders, _tableFiles);
            if (target.ODataService != null)
            {
                // One OData data source per entity set: its URL names the set.
                target = target.ForEntitySet(EntitySet(table));
            }
            if (target.AdoNetXml)
            {
                target = AdoNetXml(target);
            }
            if (target.NoEquivalent != null)
            {
                table.None("ConnectionInfo", target.NoEquivalent);
            }
            else if (target.Approximation != null)
            {
                table.Approx("ConnectionInfo", "DataSource", target.Approximation);
            }
            if (info != null)
            {
                string provider = target.Provider + (target.Source != null ? " (Crystal: " + target.Source + ")" : string.Empty);
                info.Take("Attributes/Database DLL", "DataSource/ConnectionProperties/DataProvider", provider);
                info.Take("Attributes/QE_DatabaseType", "DataSource/ConnectionProperties/DataProvider", provider);
                info.Take("Attributes/QE_ServerDescription", "DataSource/@Name");
                info.RecordObject("Attributes/QE_LogonProperties", MapStatus.Mapped, "DataSource/ConnectionProperties/ConnectString",
                    target.ConnectString + (target.Relocation != null ? " (" + target.Relocation + ")" : string.Empty));
                info.NotApplicable("Attributes/QE_SQLDB", "Crystal query engine flag");
                info.NotApplicable("Attributes/SSO Enabled", "single sign-on is configured on the report server");
                info.NotApplicable("Kind", "Crystal connection kind");
                if (Prompt(table, target) != null)
                {
                    info.Take("UserName", "DataSource/ConnectionProperties/Prompt", "credentials are prompted, as Crystal asks for the database logon");
                }
                else
                {
                    info.NotApplicable("UserName", "credentials are set on the report server for the data source");
                }
                info.Rest(MapStatus.Mapped, "DataSource/ConnectionProperties", "connection property");
            }
            return target;
        }

        /// <summary>
        /// Crystal's ADO.NET (XML) driver on a document: Bold Reports' XML data source when the document holds the data
        /// (a data set written with its schema, as an .xml or .xsd), found at its stored path, by name in the data folders,
        /// or as the document of the data folders holding an element for every table; otherwise ApplicationData (the
        /// application supplies the rows, as with a schema alone).
        /// </summary>
        DatabaseTarget AdoNetXml(DatabaseTarget target)
        {
            if (_xmlTargets.TryGetValue(target.DataFile, out DatabaseTarget known))
            {
                return known;
            }
            string stored = target.DataFile;
            XmlDataFile data = XmlDataFile.Read(target.DataFile);
            if (data == null)
            {
                string found = XmlDataFile.Find(_ctx.DataFolders, _tableNames);
                if (found != null)
                {
                    target.ConnectString = found;
                    target.Relocation = Path.GetFileName(stored) + " is not at " + stored + " (where the report was designed) on this machine; the RDL reads " + found +
                                        ", the data set beside the report with an element for each of its tables, which must be where the report runs";
                    target.DataFile = found;
                    data = XmlDataFile.Read(found);
                }
            }
            DatabaseTarget result = target;
            if (data == null || !data.HasData)
            {
                result = DatabaseTarget.ApplicationData(true, stored, data == null
                    ? "the document was not found here, so whether it holds the rows is not known"
                    : "the document is a schema without rows");
            }
            else
            {
                _xmlData = data;
            }
            _xmlTargets[stored] = result;
            return result;
        }

        readonly Dictionary<string, DatabaseTarget> _xmlTargets = new Dictionary<string, DatabaseTarget>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The data elements of the XML document an ADO.NET (XML) report reads, or null.</summary>
        XmlDataFile _xmlData;

        /// <summary>The report's table names, as elements of an ADO.NET (XML) document.</summary>
        List<string> _tableNames = new List<string>();

        /// <summary>
        /// The files of the report's tables in a folder of text or dBASE files (see <see cref="TableFile"/>): a missing
        /// folder is replaced by the data folder that holds any of them, the same for every table of the connection.
        /// </summary>
        List<string> _tableFiles = new List<string>();

        /// <summary>
        /// The file of a table in a folder of text or dBASE files: Crystal names it Customer#csv (or Customer), the file is
        /// Customer.csv. Null when the table has no name.
        /// </summary>
        static string TableFile(CNode table)
        {
            string name = table.Peek("QualifiedName") ?? table.Peek("Name") ?? table.Peek("Alias");
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }
            name = name.Trim().Replace('#', '.');
            int slash = name.LastIndexOfAny(new[] { '\\', '/' });
            return slash >= 0 ? name.Substring(slash + 1) : name;
        }

        /// <summary>
        /// The credentials prompt of a table's data source: Crystal never stores the password, so it asks for the database
        /// logon of a database user, and RDL prompts for credentials. Null for Windows authentication, application data and
        /// files.
        /// </summary>
        static string Prompt(CNode table, DatabaseTarget target)
        {
            string user = table.Obj("ConnectionInfo")?.Peek("UserName");
            // An OData service's credentials are part of its connection in Bold Reports (Basic HTTP), not a prompt.
            return !target.Integrated && !target.Application && !target.FileData && target.ODataService == null && !string.IsNullOrEmpty(user)
                ? "Enter the user name and password for " + target.Name + " (Crystal logon: " + user + ")" : null;
        }

        /// <summary>A quoted identifier: `name` for MySQL, "name" for the others (ANSI).</summary>
        string Quote(string identifier) => _dialect == SqlDialect.MySql
            ? "`" + identifier.Replace("`", "``") + "`"
            : "\"" + identifier.Replace("\"", "\"\"") + "\"";

        /// <summary>
        /// The element path of an XML data source's rows, from the document's root (Root/Parent/Row), read from the XML file
        /// when it can be read here. A table name that is already a path is used as it is. Null when neither.
        /// </summary>
        static string XmlElementPath(string file, string table)
        {
            string name = (table ?? string.Empty).Trim().TrimStart('/');
            if (name.Contains("/"))
            {
                return name;
            }
            try
            {
                if (string.IsNullOrEmpty(file) || !File.Exists(file))
                {
                    return null;
                }
                var path = new List<string>();
                using (var reader = System.Xml.XmlReader.Create(file, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Ignore }))
                {
                    while (reader.Read())
                    {
                        if (reader.NodeType == System.Xml.XmlNodeType.Element)
                        {
                            while (path.Count > reader.Depth)
                            {
                                path.RemoveAt(path.Count - 1);
                            }
                            path.Add(reader.LocalName);
                            if (string.Equals(reader.LocalName, name, StringComparison.OrdinalIgnoreCase))
                            {
                                return string.Join("/", path);
                            }
                            if (reader.IsEmptyElement)
                            {
                                path.RemoveAt(path.Count - 1);
                            }
                        }
                    }
                }
            }
            catch (Exception)
            {
                // An unreadable document: no path.
            }
            return null;
        }

        static readonly Regex CommandParameter = new Regex(@"\{\?(?<name>[^{}]+)\}", RegexOptions.Compiled);

        /// <summary>
        /// Crystal command parameters ({?Name}) become query parameters in the database's syntax: @Name for SQL Server,
        /// PostgreSQL and MySQL, :Name for Oracle, ? (by position) for ODBC and OLE DB. Each is bound to the report
        /// parameter of the same name. Crystal puts the parameter's value into the command as text, so a string parameter
        /// is written inside quotes ('{?Name}'); a query parameter is a value, so the quotes go: '{?Name}' is @Name, and a
        /// literal with more text around it ('%{?Name}%') is joined from its parts ('%' + @Name + '%', in the database's
        /// syntax).
        /// </summary>
        string CommandParameters(string sql, List<XElement> queryParameters)
        {
            int position = 0;
            // Named parameters for the providers that bind by name; ODBC and OLE DB bind by position.
            bool named = _provider == "SQL" || _provider == "PostgreSQL" || _provider == "MySQL" || _provider == "MariaDB" || _provider == "Oracle";
            // One pass, left to right, so positional parameters keep their order: a string literal holding a parameter is
            // unquoted, a parameter outside literals is replaced as it is.
            return LiteralOrParameter.Replace(sql, literal =>
            {
                if (!literal.Value.StartsWith("'", StringComparison.Ordinal))
                {
                    return Placeholder(literal);
                }
                string body = literal.Value.Substring(1, literal.Value.Length - 2);
                if (!CommandParameter.IsMatch(body))
                {
                    return literal.Value;
                }
                var parts = new List<string>();
                int at = 0;
                foreach (Match m in CommandParameter.Matches(body))
                {
                    if (m.Index > at)
                    {
                        parts.Add("'" + body.Substring(at, m.Index - at) + "'");
                    }
                    parts.Add(Placeholder(m));
                    at = m.Index + m.Length;
                }
                if (at < body.Length)
                {
                    parts.Add("'" + body.Substring(at) + "'");
                }
                return parts.Count == 1 ? parts[0] : Concat(parts);
            });

            string Placeholder(Match m)
            {
                string name = m.Groups["name"].Value.Trim();
                string rdl = RdlNames.Parameter(name);
                string queryName;
                string placeholder;
                if (named)
                {
                    queryName = (_dialect == SqlDialect.Oracle ? ":" : "@") + rdl;
                    placeholder = queryName;
                }
                else
                {
                    queryName = "Parameter" + (++position).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    placeholder = "?";
                }
                if (!named || queryParameters.All(q => (string)q.Attribute("Name") != queryName))
                {
                    queryParameters.Add(R.E("QueryParameter", new XAttribute("Name", queryName), R.E("Value", "=Parameters!" + rdl + ".Value")));
                }
                return placeholder;
            }
        }

        // A SQL string literal ('' is a quote inside it), or a command parameter outside one.
        static readonly Regex LiteralOrParameter = new Regex(@"'(?:[^']|'')*'|\{\?(?<name>[^{}]+)\}", RegexOptions.Compiled);

        /// <summary>Text parts joined in the database's syntax (CONCAT converts a number or date parameter to text).</summary>
        string Concat(List<string> parts)
        {
            switch (_dialect)
            {
                case SqlDialect.SqlServer:
                case SqlDialect.MySql:
                case SqlDialect.PostgreSql:
                    return "CONCAT(" + string.Join(", ", parts) + ")";
                case SqlDialect.Access:
                    return "(" + string.Join(" & ", parts) + ")";
                default:
                    return "(" + string.Join(" || ", parts) + ")";
            }
        }

        /// <summary>schema.procedure from Crystal's qualified name (database.schema.procedure;1).</summary>
        static string ProcedureName(string qualified)
        {
            string name = (qualified ?? string.Empty).Split(';')[0];
            string[] parts = name.Split('.');
            return parts.Length >= 2 ? parts[parts.Length - 2] + "." + parts[parts.Length - 1] : name;
        }

        string QuoteQualified(string name) => _folderTables ? Quote(FolderTable(name)) : string.Join(".", name.Split('.').Select(Quote));

        /// <summary>The data source is a folder of text (CSV) or dBASE files: each table is a file, named with its extension.</summary>
        bool _folderTables;

        /// <summary>
        /// A table of a folder of text or dBASE files as the Access engine's drivers name it: customer.csv is customer#csv
        /// ("customer"."csv" would be a table csv of a schema customer).
        /// </summary>
        static string FolderTable(string name)
        {
            string file = Path.GetFileName((name ?? string.Empty).Trim().Replace('/', '\\'));
            int dot = file.LastIndexOf('.');
            return dot > 0 ? file.Substring(0, dot) + "#" + file.Substring(dot + 1) : file;
        }

        string Query(CNode report, List<TableInfo> tables, List<SelectedField> selected, List<(string sql, string rdlName, string type)> sqlExpressions, List<CNode> groupLinks = null)
        {
            var sql = new StringBuilder("SELECT ");
            bool distinct = report.Obj("ReportOptions")?.PeekBool("EnableSelectDistinctRecords") ?? false;
            if (distinct)
            {
                sql.Append("DISTINCT ");
            }
            var columns = selected.Select(f => Quote(f.Table.Alias) + "." + Quote(f.Name) + " AS " + Quote(f.RdlName))
                .Concat(sqlExpressions.Select(s => "(" + s.sql.Trim() + ") AS " + Quote(s.rdlName)));
            sql.Append(string.Join(",\r\n       ", columns));
            _distinct = distinct;
            sql.Append(ColumnsEnd);
            sql.Append("\r\nFROM ");
            int fromStart = sql.Length;
            int joins = 0;

            // Access SQL nests every join after the first in parentheses (FROM ((A JOIN B ON ..) JOIN C ON ..) JOIN D ON ..)
            // and has no CROSS JOIN (a comma lists the tables).
            void AppendJoin(string keyword, string source, string condition)
            {
                if (_dialect == SqlDialect.Access && joins > 0 && condition != null)
                {
                    sql.Insert(fromStart, "(");
                    sql.Append(')');
                }
                sql.Append("\r\n  ").Append(condition == null && _dialect == SqlDialect.Access ? ", " : keyword + " ").Append(source);
                if (condition != null)
                {
                    sql.Append(" ON ").Append(condition);
                }
                joins++;
            }

            string Source(TableInfo t) => t.CommandText != null
                ? "(" + t.CommandText.Trim() + ") " + Quote(t.Alias)
                : QuoteQualified(t.QualifiedName) + " " + Quote(t.Alias);

            // Joins follow Crystal's links: start from a table no link points to, then add each linked table once.
            // A dataset of one group of tables (OwnDataSet) follows that group's links only.
            List<CNode> links = groupLinks ?? report.ListOf("TableLinks", "TableLink").ToList();
            report.ListOf("TableJoins", "TableJoin").ToList().ForEach(j => j.Rest(MapStatus.Mapped, "DataSet/Query/CommandText", "same joins as TableLinks"));
            var byAlias = tables.ToDictionary(t => t.Alias, StringComparer.OrdinalIgnoreCase);
            var targets = new HashSet<string>(links.Select(l => l.Peek("TargetTableAlias")).Where(a => a != null), StringComparer.OrdinalIgnoreCase);
            TableInfo root = tables.FirstOrDefault(t => !targets.Contains(t.Alias)) ?? tables[0];
            var included = new List<TableInfo> { root };
            sql.Append(Source(root));
            var pending = new List<CNode>(links);
            while (true)
            {
            bool progress = true;
            while (pending.Count > 0 && progress)
            {
                progress = false;
                foreach (CNode link in pending.ToList())
                {
                    string source = link.Peek("SourceTableAlias");
                    string target = link.Peek("TargetTableAlias");
                    bool sourceIn = included.Any(t => string.Equals(t.Alias, source, StringComparison.OrdinalIgnoreCase));
                    bool targetIn = included.Any(t => string.Equals(t.Alias, target, StringComparison.OrdinalIgnoreCase));
                    if (!sourceIn && !targetIn)
                    {
                        continue;
                    }
                    pending.Remove(link);
                    progress = true;
                    string[] sourceFields = link.Items("SourceFieldNames").Select(v => v.Text).ToArray();
                    string[] targetFields = link.Items("TargetFieldNames").Select(v => v.Text).ToArray();
                    if (sourceFields.Length == 0)
                    {
                        sourceFields = new[] { link.Peek("SourceFieldNames/Value") };
                        targetFields = new[] { link.Peek("TargetFieldNames/Value") };
                    }
                    (string keyword, string op) = Join(link.Peek("JoinType"));
                    string condition = string.Join(" AND ", sourceFields.Zip(targetFields, (s, t) =>
                        Quote(source) + "." + Quote(s) + " " + op + " " + Quote(target) + "." + Quote(t)));
                    string newAlias = sourceIn && !targetIn ? target : !sourceIn ? source : null;
                    bool reversed = false;
                    if (newAlias != null && byAlias.TryGetValue(newAlias, out TableInfo added))
                    {
                        // A link written from the new table's side reverses the outer join direction.
                        if (!sourceIn && keyword.Contains("OUTER"))
                        {
                            keyword = keyword.Replace("LEFT", "\u0001").Replace("RIGHT", "LEFT").Replace("\u0001", "RIGHT");
                            reversed = !keyword.StartsWith("FULL", StringComparison.Ordinal);
                        }
                        AppendJoin(keyword, Source(added), condition);
                        included.Add(added);
                    }
                    else
                    {
                        // Both tables already joined: the link adds a condition (Crystal joins on all links).
                        sql.Append(" AND ").Append(condition);
                    }
                    if (keyword.StartsWith("FULL", StringComparison.Ordinal) && _dialect == SqlDialect.MySql)
                    {
                        link.Approx("JoinType", "DataSet/Query/CommandText (JOIN)", "MySQL has no FULL OUTER JOIN; the query fails until it is written as a UNION of a LEFT and a RIGHT join");
                    }
                    if (reversed)
                    {
                        link.Approx("JoinType", "DataSet/Query/CommandText (JOIN)", "several outer links point into one table; written as " + keyword + " in a single FROM chain, which keeps every row Crystal keeps");
                    }
                    link.Rest(MapStatus.Mapped, "DataSet/Query/CommandText (JOIN)", keyword + " ON " + condition);
                }
            }
            if (pending.Count == 0)
            {
                break;
            }
            // Another group of linked tables that no link connects to the tables so far: Crystal combines the groups
            // row by row (every combination), so the group starts with a CROSS JOIN and its own links join the rest.
            var pendingTargets = new HashSet<string>(pending.Select(l => l.Peek("TargetTableAlias")).Where(a => a != null), StringComparer.OrdinalIgnoreCase);
            TableInfo start = tables.FirstOrDefault(t => !included.Contains(t) && !pendingTargets.Contains(t.Alias) && pending.Any(l => Is(l.Peek("SourceTableAlias"), t)))
                              ?? tables.FirstOrDefault(t => !included.Contains(t) && pending.Any(l => Is(l.Peek("SourceTableAlias"), t) || Is(l.Peek("TargetTableAlias"), t)));
            if (start == null)
            {
                break;
            }
            AppendJoin("CROSS JOIN", Source(start), null);
            included.Add(start);
            start.Node.Approx("Alias", "DataSet/Query/CommandText (CROSS JOIN)", "first table of a group of linked tables not linked to the others: every combination of rows, as in Crystal");
            }
            foreach (CNode link in pending)
            {
                link.Rest(MapStatus.NoEquivalent, null, "link between tables not otherwise joined");
            }
            foreach (TableInfo t in tables.Where(t => !included.Contains(t)))
            {
                AppendJoin("CROSS JOIN", Source(t), null);
                t.Node.Approx("Alias", "DataSet/Query/CommandText (CROSS JOIN)", "table not linked to the others: every combination of rows, as in Crystal");
            }
            return sql.ToString();
        }

        static (string keyword, string op) Join(string joinType)
        {
            string type = (joinType ?? string.Empty).Replace("crTableJoinType", string.Empty);
            switch (type)
            {
                case "LeftOuterJoin": return ("LEFT OUTER JOIN", "=");
                case "RightOuterJoin": return ("RIGHT OUTER JOIN", "=");
                case "OuterJoin":
                case "FullOuterJoin": return ("FULL OUTER JOIN", "=");
                case "GreaterThanJoin": return ("INNER JOIN", ">");
                case "LessThanJoin": return ("INNER JOIN", "<");
                case "GreaterOrEqualJoin": return ("INNER JOIN", ">=");
                case "LessOrEqualJoin": return ("INNER JOIN", "<=");
                case "NotEqualJoin": return ("INNER JOIN", "<>");
                default: return ("INNER JOIN", "=");
            }
        }

        public static string TypeName(string crystalType)
        {
            switch ((crystalType ?? string.Empty).Replace("crFieldValueType", string.Empty))
            {
                case "Int8sField": return "System.SByte";
                case "Int8uField": return "System.Byte";
                case "Int16sField": return "System.Int16";
                case "Int16uField": return "System.UInt16";
                case "Int32sField": return "System.Int32";
                case "Int32uField": return "System.UInt32";
                case "NumberField": return "System.Double";
                case "CurrencyField": return "System.Decimal";
                case "BooleanField": return "System.Boolean";
                case "DateField":
                case "DateTimeField":
                case "TimeField": return "System.DateTime";
                case "BlobField":
                case "BitmapField":
                case "IconField":
                case "PictureField":
                case "OleField": return "System.Byte[]";
                default: return "System.String";
            }
        }
    }
}
