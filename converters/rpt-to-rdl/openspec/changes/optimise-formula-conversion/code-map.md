# Code map: rpt-to-rdl (Phase 0, optimise-formula-conversion)

Repo: `D:\converter-utilities\rpt-to-rdl`. Branch `optimise-formula-conversion`, HEAD `a360d73` (regex build-once change). Read-only pass: no source file was changed, nothing was built or run, no `.agent/` tools were run.

## 0. How this map was produced

- Source read in full: the 15 files in console/, src/ top level, OpenTelemetry/, Properties/, test-suite/ and `src/reports/Limitation/Limitation.cs` were read line by line by the author.
- The remaining 26 files were read line by line by three delegated read-only agents (dataSource 8 files; itemModel 9 files; sections, helper, parameter, customProperty 9 files). Their reports were then checked by Grep. Line numbers and the claims marked "Grep-verified" below were confirmed against the files.
- Not read in full by anyone: `ReportItemHelper.GetRasPropertyValue` body (signature grepped only, see the agent note on `ReportItemHelper.cs`) and `StyleHelper` bodies beyond the signatures listed by the agent. Treat anything about them as UNVERIFIED.

## 1. Scope and platform

| Item | Value |
|---|---|
| In-scope files | **41** `.cs` files (console 6, src 33, test-suite 2), **9,845 lines**, excluding `bin/`, `obj/` |
| Excluded | `samples/` (separate sample app, per request). `tests/CrystalReportToSSRSConverterEngine.Tests/` has **0** `.cs` files (only `bin/`, `obj/`, `TestResults/`), so there is no source test project to map. |
| Engine `src/` | net48, SDK-style, `LangVersion=latest`, `EnableDefaultCompileItems=false` (explicit `<Compile>` list in csproj; every in-scope engine file is listed there, including the `reports\limitation\` path which is a case-variant of the real `Limitation/` folder) |
| Console `console/` | net48, old-style csproj (not SDK). Two bitness builds x86/x64 |
| Test suite `test-suite/` | net8.0, `ProjectReference` to `src/CrystalReportToSSRSConverterEngine.csproj` (Grep-verified in `FormulaTestSuite.csproj`) |
| Engine deps | Crystal `CrystalDecisions.*` (native, Windows only), `BoldReports.WPF`, `Bold.Licensing`, `Newtonsoft.Json` (console only in code), OpenTelemetry 1.9.0, `Microsoft.Extensions.Logging` 8.0.0 |
| Embedded resource | `src/reports/Limitation/limitations.json` (30 top-level entries). Loaded by `Limitation` static ctor. |
| Target-framework boundary | `System.Text.Json` (used by Limitation, LocalOTelFileExporter, test-suite) and `Environment.Is64BitProcess` are present on net48 through the packages/runtime already in use. Nothing in scope requires changing TFM. |

## 2. Inventory (file, lines, namespace, role)

Namespace abbreviations: `BR` = `BoldReports.Convertor.CrystalReportToSSRS`; `.B` = `.Builder`; `.RS` = `.Reports.Sections`; `.H` = `.Reports.Sections.Helper`; `.IM` = `.Reports.Sections.ItemModel`; `OT` = `CrystalReportToSSRSConverterEngine.OpenTelemetry`.

| # | File | Lines | Namespace | Primary types |
|---|---|---|---|---|
| 1 | src/CrystalReportToSSRSConverterEngine.cs | 330 | BR | `CrystalReportToSSRSConverterEngine` (public API) |
| 2 | src/OpenTelemetry/LocalOTelFileExporter.cs | 220 | OT | `LocalOTelFileExporter` (BaseExporter<LogRecord>) |
| 3 | src/OpenTelemetry/LocalOTelFileExporterOptions.cs | 21 | OT | options DTO |
| 4 | src/OpenTelemetry/OTelLogHelper.cs | 77 | OT | static `OTelLogHelper` (counters, Log*) |
| 5 | src/OpenTelemetry/OTelLoggerSetup.cs | 94 | OT | static `OTelLoggerSetup` (factory, ActivitySource) |
| 6 | src/Properties/AssemblyInfo.cs | 15 | - | assembly attributes |
| 7 | src/reports/Limitation/Limitation.cs | 47 | BR | `Limitation` (embedded JSON lookup) |
| 8 | src/reports/customPropertyModule/CustomProperty.cs | 67 | BR.B | static `CustomProperty` |
| 9 | src/reports/dataSource/DataSource.cs | 1031 | BR.B | static `DataSourceBuilder` |
| 10 | src/reports/dataSource/DataSourceHelper.cs | 751 | BR.B | `DataSourceHelper`, `DataRetrievalType`, `CommandFieldInfo`, `SqlCommandInfo` |
| 11 | src/reports/dataSource/joins/JoinComponent.cs | 25 | BR.B | DTO (unreached, see §7) |
| 12 | src/reports/dataSource/joins/Joins.cs | 33 | BR.B | `JoinInfo` DTO |
| 13 | src/reports/dataSource/joins/JoinsHelper.cs | 596 | BR.B | static `JoinQueryBuilder` |
| 14 | src/reports/dataSource/sql/SqlHelper.cs | 365 | BR.B | static `SqlHelper` |
| 15 | src/reports/dataSource/storedProcedure/StoredProcedure.cs | 200 | BR.B | `StoredProcedureBuilder`, `StoredProcedureBuildResult` |
| 16 | src/reports/dataSource/xml/XmlHelper.cs | 127 | BR.B | internal `XmlHelper` |
| 17 | src/reports/parameterModule/Parameter.cs | 199 | BR.B | static `Parameter` (alias `ReportParameterBuilder`) |
| 18 | src/reports/sections/Body.cs | 203 | BR.RS | internal static `BodyBuilder` |
| 19 | src/reports/sections/Page.cs | 99 | BR.RS | internal static `PageBuilder` |
| 20 | src/reports/sections/ReportItemBuilder.cs | 106 | BR.RS | internal static `ReportItemBuilder` (dispatch) |
| 21 | src/reports/sections/helper/ExpressionConverterHelper.cs | 430 | BR.H | public static `ExpressionConverterHelper` (formula to RDL) |
| 22 | src/reports/sections/helper/ReportItemHelper.cs | 89 | BR.H | internal static `ReportItemHelper` |
| 23 | src/reports/sections/helper/SectionHelper.cs | 124 | **BR** (not .H) | internal static `SectionHelper` |
| 24 | src/reports/sections/helper/StyleHelper.cs | 146 | BR.H | internal static `StyleHelper` |
| 25 | src/reports/sections/itemModel/Chart.cs | 339 | BR.IM | internal static `Chart` |
| 26 | src/reports/sections/itemModel/ChartSupport.cs | 1349 | BR.IM | `ChartTypeMapping`, `ChartTypeMapper`, `ChartSupport` |
| 27 | src/reports/sections/itemModel/Gauge.cs | 274 | BR.IM | internal static `Gauge` |
| 28 | src/reports/sections/itemModel/Image.cs | 271 | BR.IM | internal static `Image` |
| 29 | src/reports/sections/itemModel/Line.cs | 70 | BR.IM | internal static `Line` |
| 30 | src/reports/sections/itemModel/Rectangle.cs | 104 | BR.IM | internal static `Rectangle` |
| 31 | src/reports/sections/itemModel/SubReport.cs | 88 | BR.IM | internal static `SubReport` |
| 32 | src/reports/sections/itemModel/Tablix.cs | 368 | BR.IM | internal static `TablixBuilder` |
| 33 | src/reports/sections/itemModel/Textbox.cs | 613 | BR.IM | internal static `Textbox` |
| 34 | console/Program.cs | 72 | BR | `partial class Program` (Main, Terminate) |
| 35 | console/modules/BitVersionChecker.cs | 69 | BR | Program: `EnsureBitnessMatchesCrystalRuntime` |
| 36 | console/modules/LicenseValidator.cs | 75 | BR | Program: `InitializeLicense`, `LicenseConfiguration` |
| 37 | console/modules/RDLConverter.cs | 209 | BR | Program: `Run`, `ConvertInput`, `ConvertReport`, path helpers |
| 38 | console/modules/Result.cs | 118 | BR | Program: `PrintSummary`, `PrintLogo`, `AskToContinue`, `ReadRequiredInput` |
| 39 | console/properties/AssemblyInfo.cs | 15 | - | assembly attributes |
| 40 | test-suite/Program.cs | 69 | BR.H | `Program` (test entry) |
| 41 | test-suite/ExpressionValidator.cs | 347 | BR.H | `ExpressionValidator`, `FormulaTestResult`, `TestResults` |

Note: `test-suite/*.cs` and `ExpressionConverterHelper` share namespace `...Reports.Sections.Helper`. The test program therefore calls the engine helper with no `using`. This works because the project reference is to the engine. Not a bug.

## 3. Entry points

| Entry | Location | Call chain (Grep-verified) |
|---|---|---|
| **Console `Main`** (interactive, the shipped exe) | console/Program.cs:17 | `EnsureBitnessMatchesCrystalRuntime` (BitVersionChecker.cs:39) -> `InitializeLicense` (LicenseValidator.cs:39) -> `OTelLoggerSetup.Initialize` (OTelLoggerSetup.cs:19) -> `PrintLogo` (Result.cs:64) -> `Run` (RDLConverter.cs:21) -> `ReadRequiredInput` (Result.cs:105) -> `ConvertInput` (RDLConverter.cs:42) -> `ConvertReport` (RDLConverter.cs:102) -> `new CrystalReportToSSRSConverterEngine().Convert` (RDLConverter.cs:109) |
| **Public engine API** `Convert(rpt, rdl)` | src/CrystalReportToSSRSConverterEngine.cs:63 | Only caller in the repo is RDLConverter.cs:109. Calls `LicenseValidation` (:46, per file), `ReportDocument.Load`, `GenerateRdlBytes` (:180), then `File.WriteAllBytes`. |
| **Test-suite `Main`** | test-suite/Program.cs:12 | `ExpressionValidator.LoadExpectedExpressions` (:32) -> `RunConversionTests` (ExpressionValidator.cs:154) -> `ExpressionConverterHelper.ConvertFormulaToRdlExpression(formula, null)` (ExpressionValidator.cs:171) -> `OutputGenerator` / `PrintSummary` |

Engine pipeline inside `GenerateRdlBytes` (engine.cs:180-200): `CreateReportDefinition` -> `DataSourceBuilder.BuildDataSources` (DataSource.cs:17) -> `ReportParameterBuilder.ExtractParameters` (Parameter.cs:15) -> `DataSourceBuilder.BuildDataSets` (DataSource.cs:55, only if client doc non-null) -> `CreateReportSection` (PageBuilder.Build, BodyBuilder.Build) -> `AttachParameters` -> `CustomPropertyBuilder.ExtractCustomProperties` (CustomProperty.cs:15) -> `SerializeReportDefinition` (XmlSerializer, engine.cs:297).

## 4. Per-file uses and used-by

"Uses" = outgoing calls into in-scope types. "Used by" = incoming callers, Grep-verified unless marked.

| File | Uses (main) | Used by |
|---|---|---|
| Engine.cs | DataSourceBuilder, ReportParameterBuilder, BodyBuilder, PageBuilder, SectionHelper.FormatInches, CustomPropertyBuilder, OTelLogHelper (indirect) | RDLConverter.cs:109 |
| OT/LocalOTelFileExporter.cs | LocalOTelFileExporterOptions; OTelLoggerSetup (via `logFilePath`) | OTelLoggerSetup.cs:48 |
| OT/LocalOTelFileExporterOptions.cs | - | OTelLoggerSetup.cs:33, LocalOTelFileExporter.cs:22 |
| OT/OTelLogHelper.cs | Limitation.Get (:32), OTelLoggerSetup.CreateLogger (:50), OTelLoggerSetup.GetCurrentReportName (:57) | ~130 call sites across 20 engine files (Grep counts: DataSource 13, DataSourceHelper 14, ChartSupport 21, Textbox 14, Chart 9, XmlHelper 6, Gauge 6, Image 7, Tablix 5, SqlHelper 4, Parameter 4, Body 4, Page 3, SubReport 3, ReportItemBuilder 4, ReportItemHelper 2, Line 2, JoinsHelper 2, CustomProperty 1, ExpressionConverterHelper 1, StyleHelper 1, Rectangle 1, Limitation 1) and console RDLConverter.cs (7) and Program.cs (1) |
| OT/OTelLoggerSetup.cs | LocalOTelFileExporter, Sdk TracerProvider | OTelLogHelper.cs:50, Program.cs:30 (Initialize), Program.cs:34 (ActivitySource), Program.cs:49 (Shutdown), RDLConverter.cs (report name) |
| Limitation.cs | embedded JSON; OTelLogHelper.LogError (static ctor catch) | OTelLogHelper.cs:32; ExpressionConverterHelper.cs:160 (`new Limitation()` for ComplexFormulaKeywords) |
| CustomProperty.cs | - | Engine.cs:287 |
| DataSource.cs | DataSourceHelper.CreateConnectionProperties (:35), InspectDataSource (:112, :958), StoredProcedureBuilder (:499, NormalizeDataSetName x14), JoinQueryBuilder (:415, :470, :545, :567, :573), SqlHelper (many), XmlHelper.IsXmlDataSource (:90, :183, :202, :876, :948) | Engine.cs:247, :264, :229 |
| DataSourceHelper.cs | JoinInfo, ExtractTableNameFromCommand (Regex), SqlHelper.CreateConnectionProperties (:730), XmlHelper.CreateConnectionProperties (:723), MapProvider | DataSource.cs:35, :112, :958; SqlHelper.cs:24; Textbox.cs:345; ExpressionConverterHelper.cs:314 |
| JoinComponent.cs | - | JoinsHelper.cs:223, :246 **only inside dead methods** (§7) |
| Joins.cs (JoinInfo) | - | DataSourceHelper, JoinsHelper, DataSource |
| JoinsHelper.cs | regex `CrystalParameterPattern`, `RdlParameterPattern`; GroupTablesByConnectivity | DataSource.cs:415, :470, :545, :567, :573; SqlHelper.cs:319 (`FindParameterReferences`) |
| SqlHelper.cs | DataSourceHelper.MapProvider (:24), JoinQueryBuilder.FindParameterReferences (:319), MapFieldType | DataSource.cs (many), DataSourceHelper.cs:730, OTel calls :28, :71 |
| StoredProcedure.cs | - | DataSource.cs:499 (Build), DataSource.cs NormalizeDataSetName call sites |
| XmlHelper.cs | GetXmlFilePath, CreateEmbeddedData, GetAttributeValue | DataSource.cs (5 sites), DataSourceHelper.cs:727 |
| Parameter.cs | OTelLogHelper.LogLimitation (:120, :174), LogError (:36, :194) | Engine.cs:192 |
| Body.cs (BodyBuilder) | ReportItemBuilder.BuildReportItems (:166), TablixBuilder.BuildTablix (:110), SectionHelper.*, OTel | Engine.cs:236, :230, :234; Page.cs:28, :47, :75 |
| Page.cs (PageBuilder) | BodyBuilder.GetBodyWidth (:28, :47), SectionHelper.FindSections (:64), BodyBuilder.BuildRectangle (:75) | Engine.cs:235 |
| ReportItemBuilder.cs | TextboxBuilder.BuildTextbox (:73, :75), ImageBuilder (:77, :79), LineBuilder (:81), RectangleBuilder (:83), ChartBuilder.IsGaugePanel/Build (:84, :87), GaugeBuilder.GenerateGaugePanel (:85), SubReportBuilder (:89) | Body.cs:166, Tablix.cs:28 |
| ExpressionConverterHelper.cs | Regex fields (§6), Limitation, OTelLogHelper.LogLimitation (:167), DataSourceHelper.LinkedTablesCount (:314) | Textbox.cs:374, Tablix.cs:333, test-suite ExpressionValidator.cs:171 |
| ReportItemHelper.cs | OTelLogHelper.LogError (:28, :84), `CrystalReportToSSRSConverterEngine.currentFilePath` (:60) | Textbox.cs:68, :69, :495, :561; Image.cs:34-37, :79; Chart.cs:24; StyleHelper.cs:129 |
| SectionHelper.cs | - | Body.cs, Page.cs, Engine.cs, Tablix.cs:26, :102; Textbox etc. |
| StyleHelper.cs | reflection `GetBorderWidth` (:81-83, :88) | Image.cs:118, :127, :139, :148; Rectangle.cs:54, :60, :62; SubReport.cs:67, :78; Textbox.cs:207, :213, :216; ChartSupport.cs:696 |
| Chart.cs | ChartTypeMapper.CreateChartDefinition (:41), ChartSupport.* (:50-60), reflection on `RasObjectProp` (:76) | ReportItemBuilder.cs:84, :87; Gauge.cs:48 (GetScrChart), :135 (BuildFieldExpression); ChartSupport.cs:1201 (MapSummaryOperation) |
| ChartSupport.cs | Chart.internalStyle (many), Chart.MapSummaryOperation (:1201), StyleHelper.ApplyBorderStyle (:696), StyleHelper.FormatColor (:1275) | Chart.cs:50-60; Gauge.cs:57, :58, :76 |
| Gauge.cs | Chart.GetScrChart (:48), ChartSupport.GetValueAxisRange/BuildFontStyle/BuildChartStyle (:57, :58, :76), Chart.BuildFieldExpression (:135) | ReportItemBuilder.cs:85 |
| Image.cs | ReportItemHelper.GetRasPropertyValue (:34-37), BuildActionInfo (:79), StyleHelper (:118-148) | ReportItemBuilder.cs:77, :79 |
| Line.cs | StyleHelper.FormatColor (:48), MapBorderLineStyle (:59), MapLineThicknessToPoints (:60) | ReportItemBuilder.cs:81 |
| Rectangle.cs | BuildRectangleStyle, StyleHelper (:54, :60, :62), reflection (:72-87) | ReportItemBuilder.cs:83 |
| SubReport.cs | StyleHelper (:67, :78), Path.GetFileNameWithoutExtension | ReportItemBuilder.cs:89 |
| Tablix.cs | ReportItemBuilder.BuildReportItems (:28), SectionHelper (:26, :102), ExpressionConverterHelper (:333) | Body.cs:110 |
| Textbox.cs | ExpressionConverterHelper (:374), DataSourceHelper.LinkedTablesCount (:345), ReportItemHelper (:68, :69, :495, :561), StyleHelper (:207, :213, :216), Regex `Regex.Matches` (:445, pattern string) | ReportItemBuilder.cs:73, :75 (BuildTextbox); Textbox.cs:36 (BuildFieldExpression, which holds the formula call at :374) |
| console/Program.cs | Terminate, OTelLoggerSetup.Initialize/ActivitySource/Shutdown, OTelLogHelper.LogError | Entry |
| console/BitVersionChecker.cs | Terminate (Program.cs:60) | Program.cs:25 |
| console/LicenseValidator.cs | Terminate, Bold.Licensing.RegisterLicense, Newtonsoft | Program.cs:27 |
| console/RDLConverter.cs | Engine.Convert (:109), Result.cs helpers, OTelLoggerSetup.SetCurrentReportName/ClearCurrentReportName, OTelLogHelper.ResetTelemetryCounters | Program.cs:40 (Run) |
| console/Result.cs | CrystalReportToSSRSConverterEngine.WriteColor / PrintConversionTableHeader / PrintConversionRow, OTelLogHelper counts | RDLConverter.cs, Program.cs:32 |
| test-suite/Program.cs | ExpressionValidator.* | Entry |
| test-suite/ExpressionValidator.cs | ExpressionConverterHelper.ConvertFormulaToRdlExpression (:171) | test-suite/Program.cs:33, :47, :49, :50 |

## 5. Shared mutable state

| Location | What | Written at | Read at | Notes |
|---|---|---|---|---|
| CrystalReportToSSRSConverterEngine.cs:35 | `public static int ConversionRowCounter` | engine :81; RDLConverter.cs:117 | Result.cs (row numbering) | Not thread-safe; console is single-threaded |
| CrystalReportToSSRSConverterEngine.cs:40 | `public static string currentFilePath` | engine :74 | ReportItemHelper.cs:60 | Used to resolve hyperlink paths |
| CrystalReportToSSRSConverterEngine.cs:30 | `_nameCounter` instance | engine :185 (reset) | builders via `ref` | Per-instance |
| Chart.cs:18 | `public static internalStyle` | Chart.cs:40 | ChartSupport.cs (many), Gauge.cs:57-58, :76 | **Stale-state risk**: gauge path never calls Chart.Build (ReportItemBuilder.cs:84-85), so it reads the previous chart's value or null |
| Chart.cs:15-16 | `static RasObjectProp` reflection cache | Chart.cs | Chart.cs:76 | UNVERIFIED lookup by name "RasObject" |
| DataSourceHelper.cs:142 | `public static int LinkedTablesCount { get; private set; }` | DataSourceHelper.cs:651 (only inside ExtractJoins) | ExpressionConverterHelper.cs:314, Textbox.cs:345 | **Stale across reports**: not reset when no TableLinks (:249 early path). Read by formula converter, so one report's value can influence the next report |
| ExpressionConverterHelper.cs:14-26 | 13 `static readonly Regex` instances | type init | ConvertFormulaToRdlExpression and helpers | Built once per process (commit a360d73) |
| ExpressionConverterHelper.cs:28, 56, 77, 97 | 4 static `FunctionRule[]` (19+19+14+18 = 70 Regex) | type init | `ApplyRules` :411 | Built once per process; `new Regex` per rule at :425, no `RegexOptions.Compiled` |
| JoinsHelper.cs:11, :15 | `CrystalParameterPattern`, `RdlParameterPattern` static Regex | type init | RewriteParameters :442 | read-only after init |
| Limitation.cs:16 | `static Dictionary<string, Limitation> Limitations` | static ctor :20 | `Get` :39 | Null if the static ctor's try failed (swallowed), so `Get` would NRE |
| OTelLogHelper.cs:13-16 | `ErrorCount`, `WarningCount`, `LimitationCount` (public static int) | OTelLogHelper.cs:20, :26, :33, :72-74 (reset) | RDLConverter.cs, Result.cs:35-37 | Not synchronized |
| OTelLoggerSetup.cs:12-17 | `loggerFactory`, `tracerProvider`, `currentReportName`, `ActivitySource` | Initialize, SetCurrentReportName, Shutdown | OTelLogHelper.Write, Program.cs | `lock` used for init/shutdown only |
| LocalOTelFileExporter.cs:18 | `public static string logFilePath` | constructor :32 | Export :45, Result.cs:41 (summary print) | |
| DataSource / Textbox / Tablix / ChartSupport | none | - | - | Pure static builders |
| ChartSupport.cs:384 | `static readonly string[] DefaultPalette` | - | BuildCustomPaletteColors | Array contents are mutable |
| Image.cs:16 | `const PlaceholderGifBase64` | - | - | - |
| console Program.cs:15 | `const DefaultOutputFolderName` | - | - | - |

## 6. Dynamic, reflection and UNVERIFIED links

Verified by Grep as real links (source-level). Reflection by string name cannot be checked by Grep against the Crystal DLLs, so those are marked UNVERIFIED.

| Link | Location | Status |
|---|---|---|
| `DataSourceHelper.LinkedTablesCount` read from two files | ExpressionConverterHelper.cs:314, Textbox.cs:345 | Grep-verified |
| `StyleHelper.HasAnyBorder(dynamic)`, `HasDropShadow(dynamic)`, `ApplyBorderStyle(dynamic)` | StyleHelper.cs:14, :22, :105 | Dynamic dispatch (runtime binder on every property access). Callers Grep-verified. |
| `ReportItemHelper.GetRasPropertyValue` string-named reflection ("RasProperty", propertyName) | ReportItemHelper.cs:12-24 | **UNVERIFIED** (body not fully read; reflection by name) |
| `Chart.RasObjectProp` / `GetScrChart` reflection on "RasObject" | Chart.cs:15-16, :76; Textbox.cs:289, :532, :547 | **UNVERIFIED** (name-based) |
| Reflection in `DataSourceHelper` (InvokeMember) | DataSourceHelper.cs:362 ("DataFields"), :411 ("Name"), :429 ("Type"), :496 ("QualifiedName"), :533 ("Parameters"), :583 ("Name") | **UNVERIFIED** (name-based against Crystal runtime; cannot be Grep-verified) |
| Reflection in `StyleHelper.GetBorderWidth` | StyleHelper.cs:81-88 | **UNVERIFIED** name-based |
| Reflection in `Rectangle.ApplyRoundedCornerSupport` | Rectangle.cs:72-87 ("RoundedCorners", "RoundCorners", "CornerRadius", "CornerStyle", "Radius") | **UNVERIFIED** name-based |
| Reflection in `ChartSupport.BuildSecondaryAxis` | ChartSupport.cs:979-983 ("CrossAt", "Minimum", "Maximum", "Location"), with `Enum.Parse` per axis | **UNVERIFIED** name-based |
| `XmlHelper` attribute names | XmlHelper.cs:15 ("QE_LogonProperties"), :24 ("File Path " with trailing space), :42 ("QE_DatabaseType") | **UNVERIFIED** against Crystal attribute names |
| `Limitation` JSON keys vs call sites | see §8 | Grep-verified: **2 keys used in code are missing from limitations.json** |
| `CrystalReportToSSRSConverterEngine.currentFilePath` declared `public static` | engine :40 | Grep-verified |
| `TablixBuilder` alias in Body.cs:8 and class name in Tablix.cs:13 | Body.cs:110 | Grep-verified (`internal static class TablixBuilder`) |
| `Tablix` `ChartBuilder`, `GaugeBuilder`, `ImageBuilder`, `TextboxBuilder`, `LineBuilder`, `RectangleBuilder`, `SubReportBuilder` aliases in ReportItemBuilder.cs | ReportItemBuilder.cs:73-89 | Alias targets are the item-model static classes (Textbox, Image, Line, Rectangle, Chart, Gauge, SubReport). Aliases themselves were not separately Grep'd in this pass. |
| Console `Terminate` vs engine private `Terminate` | Program.cs:60 vs engine.cs:318 | Different classes, no clash |

## 7. Entry points, reached and unreached files

**Reached** (all 41 files reach an entry point at file level except the rows below): console files (via Main), engine + OpenTelemetry + reports via `Convert`, test-suite files via its own Main, `Limitation.cs` via OTelLogHelper.

**Unreached or effectively unreached:**

| File | Status | Evidence |
|---|---|---|
| `src/reports/dataSource/joins/JoinComponent.cs` | **Unreached at runtime** (type only constructed in dead code) | Used only at JoinsHelper.cs:223, :246, inside `PartitionIntoComponents` (JoinsHelper.cs:146), which has no callers |
| `console/properties/AssemblyInfo.cs`, `src/Properties/AssemblyInfo.cs` | Compile-time only | assembly attributes, no runtime path |
| `test-suite/ExpressionValidator.LoadFormulasFromJson` path | Reached only by test-suite | Not reached by console |

**Dead members inside reached files** (declared, zero callers, Grep-verified: 1 reference, the declaration):

| Member | Location |
|---|---|
| `JoinQueryBuilder.PartitionIntoComponents` | JoinsHelper.cs:146 |
| `JoinQueryBuilder.GroupJoinQueries` | JoinsHelper.cs:256 |
| `DataSourceHelper.RemoveCommandAliasesFromTableNames` | DataSourceHelper.cs:323 (the comment at :221-223 says aliases are dropped, but this is never called) |
| `Image.ExtractImageData` (+ reflection cascade :160-213) | Image.cs:153 |
| `SectionHelper.FindSection` | SectionHelper.cs:13 |

## 8. Data flow

1. `.rpt` (native Crystal) -> `ReportDocument.Load` (engine.cs:73) -> `Database.Tables`, `ReportDefinition.Sections`, `ReportClientDocument` (ISCDReportClientDocument).
2. Data sources: `DataSourceBuilder.BuildDataSources` (one per `ServerName|DatabaseName`) and `BuildDataSets` (SqlCommand / stored procedure / linked-table join group / per-table). Joins are resolved by `JoinQueryBuilder` into SQL text. Crystal `{?Param}` is rewritten to `@Param`.
3. Parameters: `ReportParameterBuilder.ExtractParameters` -> `ReportParameters`, passed into `BuildDataSets` for `QueryParameter` wiring.
4. Layout: `PageBuilder.Build` (footer), `BodyBuilder.Build` (sections -> rectangles, tablix split, page breaks) -> `ReportItemBuilder.BuildReportItems` per ReportObject -> item builders (Textbox, Image, Line, Rectangle, Chart/Gauge, SubReport, Tablix).
5. Formulas: `Textbox.BuildFieldExpression` (Textbox.cs:322-374) and `Tablix.cs:333` -> `ExpressionConverterHelper.ConvertFormulaToRdlExpression`. Charts do NOT use it (see §10).
6. Custom properties: `CustomProperty.ExtractCustomProperties` (`DescendingParameters`).
7. Serialization: `XmlSerializer` with RDL 2016 namespace (engine.cs:297-316) -> UTF-8 bytes -> `File.WriteAllBytes`.
8. Telemetry side channel: every `OTelLogHelper.Log*` -> `OTelLoggerSetup.CreateLogger` -> `SimpleLogRecordExportProcessor` -> `LocalOTelFileExporter.Export` (synchronous `File.AppendAllText` per record, `FileInfo` rotation check per record, `JsonSerializer.Serialize` per record) to `<exe dir>/Logs/log_<timestamp>.json`.

## 9. Per-item hot paths (ranked by expected per-item cost; costs are structural, NOT measured)

Nothing in this map is timed. Ranking is from code structure only. Profiling is Phase 1.

| Rank | Hot path | file:line | Per-item cost driver |
|---|---|---|---|
| 1 | Formula conversion per formula field | `ExpressionConverterHelper.ConvertFormulaToRdlExpression` :121; called from Textbox.cs:374, Tablix.cs:333 | About **75 regex scans per formula** on the top-level path (2 comment strips, IfThenElse, InOperatorKeyword, FieldReference, ModOperator, and 71 function-rule `Replace` calls: 19 string, 14 date, 18 math, 19 general). Each `ConvertSimpleExpression` (:246) adds about 22 more (`ReplaceFunctions` again, so rules run twice on If/Select paths). No cache: identical formulas are re-converted at each use. LINQ `Any` closure at :161, `MatchEvaluator` lambdas at :295 and :331, `new Limitation()` per call at :160. |
| 2 | Per-text-item reflection and dynamic | `Textbox.cs:68`, `:69`, `:495`, `:561` (`ReportItemHelper.GetRasPropertyValue`, `BuildActionInfo`); `ReportItemHelper.cs:21`, `:24` | Each textbox does about 4 `GetRasPropertyValue` calls plus `BuildActionInfo` (2 more) = about 6-7 name-based reflection lookups per box. |
| 3 | Textbox paragraph/line loop | `Textbox.cs:118-161` (`BuildParagraphs`), `:161` `ParseParameterExpression`, `:444-445` `Regex.Matches(text, pattern)` | Per line: `GetParagraphAt` reflection on "RasObject" (:285-289), new Paragraph/Style, `Regex.Matches` with a pattern **string** (static Regex cache, but a new `MatchCollection` per line), `Replace+Split` per value (:143), `LogInformation` string concat (:258). |
| 4 | Border style via dynamic | `StyleHelper.cs:14-19`, `:105-118`; `GetBorderWidth` `:81-88` | `dynamic` binder per property access; 3 reflection `GetProperty` calls per border. Called from Textbox:207/216, Image:118-148, Rectangle:54-62, SubReport:67-78, ChartSupport:696. |
| 5 | Chart series loop | `ChartSupport.cs:520` (`BuildChartData`), series loop `:534-654`; `BuildDataExpression` x2, `BuildEmptyPoints`, `BuildMarker`, new Style objects per series; `:462`, `:466` same font style built twice | Per series: several allocations and string concats; `:1170-1175` string concat per category. |
| 6 | Secondary axis reflection | `ChartSupport.cs:960` `BuildSecondaryAxis`, `:979-983` 4x reflection + `Enum.Parse`; called at `:800`, `:884` | Per axis, name-based reflection. |
| 7 | Chart `internalStyle` / GetScrChart reflection | `Chart.cs:36`, `:39`, `:46`, `:76` (3-4 reflection walks per Build), `Gauge.cs:48` | Per chart object. |
| 8 | Tablix group members | `Tablix.cs:120-123` (four `FilterSections` passes), `:157`, `:228` (new detail member per group level), `:33` and `:102` (section style built twice) | Per section/group. |
| 9 | Data-source per-table loops | `DataSource.cs:25-39`, `:88-105`, `:179-208` (IsXmlDataSource scan + NormalizeDataSetName `StringBuilder` per table, several passes); `:101` `List.Contains` (O(n^2)); `:149-157`, `:168-175` `new HashSet` per call | Per table/command. |
| 10 | Crystal COM walks in data source builder | `DataSource.cs:627-675` (tableNames x `Database.Tables`, COM at :667); `:680-706`, `:722-728` (scan per lookup); `DataSourceHelper.cs:305-311`, `:474-481` (enumeration); `:628-651` (ExtractJoins COM reads per link) | COM property reads per lookup. |
| 11 | DataSourceHelper per-command reflection | `DataSourceHelper.cs:354` (`ReadCommandFieldInfos`), `:362`, `:411`, `:429`; `:496`, `:533`, `:583`; `:741` (`Regex.Match` per command) | InvokeMember per field, per command, per procedure parameter. |
| 12 | Join BFS | `JoinsHelper.cs:65-132` (BFS; each dequeued node scans all joins, `:87`); `:343-394` progress loop groups x joins; `:411-427` `CompareByTableOrder` builds a Dictionary per call (:128, :222); `:449`/`:456` `IsMatch` then `Replace` with lambda | O(T x J) per component, per-call allocations. |
| 13 | SqlHelper field loops | `SqlHelper.cs:91-100` (COM `table.Fields`), `:137-152` (RDM DataFields), `:240` Split per table, `:328-334` new HashSet per BuildQueryParameters | Per field / per table. |
| 14 | Logging per item | `OTelLogHelper.LogLimitation`/`LogWarning` called from per-item code (e.g. `Textbox.cs:351`, `:524-536`, `ReportItemBuilder.cs:92`, `Parameter.cs:120` per range value, `Parameter.cs:174`) | Each record = `JsonSerializer.Serialize` + `FileInfo` + `File.AppendAllText` (open/append/close) synchronously. Only when a limitation or warning is actually logged. |
| 15 | Section loops | `Body.cs:34`, `:63`, `:78`, `:123`, `:183`; `ReportItemBuilder.cs:35-47` | Cheap. Not a priority. |

Cold code (not for optimisation without evidence): `ReportItemBuilder` dispatch switch, `StyleHelper.MapX` pure mappers, `console/*` (single pass per file), `Limitation` (static ctor once).

## 10. Open questions and suspected bugs (not fixed; Phase 0 does not change behaviour)

Verified by reading or Grep (marked "V") vs agent-reported and not independently re-checked (marked "A"):

1. **V** `OTelLogHelper.cs:34` `limitation.Suggestion` has no null check. `Limitation.Get` returns null for an unknown key. **Keys used in code but missing from `limitations.json`**: `GaugeConversion` (Gauge.cs:52, fires when >1 data fields) and `StoredProcedureParameterBinding` (DataSource.cs:517). Both would throw NullReferenceException when hit. Verified by Grep of the JSON.
2. **V** `Limitation.cs` static ctor swallows exceptions and then `Get` dereferences a possibly null `Limitations` dictionary.
3. **V** `DataSourceHelper.LinkedTablesCount` is a process-wide static that is only set inside `ExtractJoins`. It is read by the formula converter (ExpressionConverterHelper.cs:314) and Textbox (Textbox.cs:345). It can carry a previous report's value across conversions in one process.
4. **V** `BitVersionChecker.cs:32` checks `CrystalDecisions.ReportAppServer.ClientDoc` in the GAC folder, while its doc comment names `CrystalDecisions.CrystalReports.Engine`. `installedBitness` and `expectedExe` (:56-59) are computed but never used. The bitness check still works, but the locals are dead and the doc is inconsistent. Do not change the check (AGENTS.md rule).
5. **V** `Engine.cs:230` and `:234` call `BodyBuilder.GetBodyWidth` twice, as do `Page.cs:28` and `:47`. Cheap but duplicated.
6. **V** `Chart.cs:36-37` returns early without resetting `internalStyle`, and the gauge path never sets it (see §5).
7. **A** Formula conversion regex `InOperatorPattern` (ExpressionConverterHelper.cs:18) `(?<lhs>.+?)\s+in\s+\[...\]` has no word boundary. `lhs` can span from the start of the expression. Suspected wrong output. Grep confirms the pattern text at line 18.
8. **A** `ExpressionConverterHelper.ConvertIfExpression` (:225) strips "If" with `Substring(2, ...)` whenever `IfThenElsePattern` matches anywhere, not only at the start. Suspected `ArgumentOutOfRangeException` or wrong text. No try/catch on this path.
9. **A** `LineCommentPattern` (:15) `//.*?$` also strips `//` inside string literals (e.g. `"http://..."`).
10. **A** `ComplexFormulaKeywords` (Limitation.cs:18, used :161) match by substring without word boundaries ("Format" matches "For", "Document" matches "Do"). Only false limitation logs.
11. **A** `BuildCaseCondition` (:255-286) calls `ConvertSimpleExpression` without the dataset name; `:315` vs `:317` handle a null dataset name inconsistently.
12. **A** Function rules and single-quote conversion (:248) also rewrite text inside string literals. Single-quoted literals outside If/Select are left unconverted (suspected gap).
13. **A** `Parameter.cs:49` `(bool)parameter.Attributes["IsDCP"]` can throw, and `ExtractParameter` has no try, so the catch at :34 drops all parameters.
14. **A** `Textbox.cs:265` multiple line spacing divides by `TwipsPerInch` and emits "in". The comment says 240 = 1.0x. Probably wrong.
15. **A** Chart formulas are not converted: `ChartSupport.cs:1205-1206` and `Chart.cs:295-297` emit `"=" + field.FormulaForm` raw, so Crystal syntax reaches RDL. Only Textbox and Tablix convert.
16. **A** `Image.cs:88` emits `First(Fields!X.Value, <TableName>)` with the dataset name unquoted; Textbox.cs:346-347 quotes it.
17. **A** `DataSource.cs:138-147` a StoredProcedure main kind without joins matches no branch, so the SP dataset is never emitted (the branch at :144 requires hasJoinedTables). `DataSource.cs:150` and `:458-461`: a SqlCommand with joins sets skipCommandEmission, so the Command dataset is not emitted.
18. **A** `DataSourceHelper.cs:221-223` comment says aliases are dropped, but `RemoveCommandAliasesFromTableNames` (:323) is dead (§7), so aliases stay in TableNames and feed `hasJoinedTables` (DataSource.cs:136).
19. **A** `JoinsHelper.cs:557-560` `AppendReverseJoin` keeps `join.JoinType` when swapping sides, so LEFT/RIGHT semantics may flip. Grep-verified at :557-559.
20. **A** `SqlHelper.cs:148` hard-codes TypeName "System.String" in `BuildFieldsAndColumnNamesFromReportTable`, while `BuildFields` maps the real type. `SqlHelper.cs:358` emits `=Parameters!name.Value` without escaping.
21. **A** `XmlHelper.cs:24` attribute name "File Path " with a trailing space must match Crystal exactly; otherwise XML paths are never found.
22. **A** `OTelLogHelper.cs:21`, `:26`, `:33` counters are not thread-safe (only matters if conversion were parallel).
23. **A** `ReportItemHelper.cs:60-61` `Path.GetDirectoryName(currentFilePath)` can return null, then `Path.Combine` throws; caught at :82 and falls back silently.
24. **A** `MapSummaryOperation` (Chart.cs:325-336) defaults unsupported ops to "Sum"; Textbox.cs:582-611 returns null with a log for the same case.
25. **A** `Tablix.cs:197-198` may add a GroupExpression with a null Value; `Tablix.cs:176` uses the raw group field name.
26. **A** `Line.cs:56` sets BackgroundColor to the line colour.
27. **A** `DataSourceHelper.cs:195` includes the Procedure table in TableNames.
28. **A** Documentation drift (not code): openspec/changes/join-query-support and docs/TSD reference `src/reports/dataSource/DataSourceBuilder.cs` (does not exist; the class is in DataSource.cs), `ReportDataSourceDescriptor`, and `JoinQueryBuilder.Build` (not in code).
29. **Open**: the engine's `Terminate` and console's `Terminate` call `Environment.Exit` inside `using` blocks (Program.cs:34 `using activity`), so `Dispose` may not run. Not verified at runtime.
30. **Open**: `LicenseValidation` (engine.cs:46) runs `Bold.Licensing` validation on every `Convert` call (once per report). Cost not measured.

## 11. Measurement-relevant facts for Phase 1

- The engine is Windows-only and needs the native Crystal runtime. Phase 1 timing must run on this machine with a matching bitness, or it stays UNVERIFIED.
- The formula path (`ExpressionConverterHelper`) is pure managed code on strings. It can be timed and profiled in the `test-suite` project (net8.0), which already calls it for every formula in `test-suite/input/test_data.json`, against `test-suite/golden/formula-golden.txt`. Caveat: the test-suite targets net8.0 while the engine is net48. The regex and string code is the same, but absolute numbers will not transfer to the shipped exe.
- Golden output exists for formula conversion: `test-suite/golden/formula-golden.txt`. Output also written to `test-suite/output/conversion_report.txt` (currently untracked per `git status`).

## 12. Limits of this map

- Crystal runtime calls (COM/RDM) are the structure of the code only; not executed.
- Reflection links to Crystal types are UNVERIFIED (§6).
- Bugs in §10 are reported, not fixed. Items marked "A" were reported by reading agents and were not re-read by the author.
