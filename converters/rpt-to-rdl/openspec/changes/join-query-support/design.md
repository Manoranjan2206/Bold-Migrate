## Context

The current `DataSourceBuilder.BuildDataSets` method iterates the report's tables and emits a per-table `SELECT * FROM [TableName]` query, ignoring the Crystal metadata for SQL Commands, stored procedures, and table links. The Crystal SDK exposes this information through `ReportClientDocument.DatabaseController` (`Database`, `TableLinks`) and `DataDefController` (`Command`, `CommandName`). The converter already uses `OTelLogHelper` for information, error, and limitation logging and reuses the `ISCDReportClientDocument` from the loaded `ReportDocument`.

## Goals / Non-Goals

**Goals:**
- Detect the Crystal datasource type using the Crystal metadata API and select the matching query-emission strategy.
- Reuse the existing `ISCDReportClientDocument` instead of introducing a new dependency.
- Reuse the existing OTel logging helpers and limitation catalogue for messages that are not part of the generated RDL.
- Keep the existing single-table fallback intact so single-table reports continue to work.
- Emit one RDL dataset per report that reflects the detected datasource type rather than per-table duplicate datasets.

**Non-Goals:**
- Convert Crystal selection formulas, grouping, or aggregate expressions on top of the dataset.
- Implement subreports or cross-database joins.
- Change the public API in `CrystalReportToSSRSConverterEngine.cs`.

**Parameter translation in scope:**
- The Crystal SQL Command parameter syntax `{?ParamName}` is rewritten to the RDL/SQL Server syntax `@ParamName` inside the generated `CommandText` so converted reports execute correctly. RDL `ReportParameter` entries continue to be derived from the Crystal parameter fields; the rewrite only adjusts how the parameter is referenced inside the SQL text.

## Decisions

- **Add a new `ReportDataSourceDescriptor` type under `src/reports/dataSource/`** that inspects the Crystal metadata and returns a `ReportDataSourceKind` enum value together with the raw SQL/procedure name and join information. The static factory `ReportDataSourceDescriptor.Resolve` plays the role originally planned for a separate detector class.
  - Rationale: keeps the logic in a focused module that can be unit-tested independently and isolates SDK-specific code from the rest of the builder.
  - Alternatives considered: inline the detection in `DataSourceBuilder`. Rejected because it mixes SDK access with the RDL building concerns that `DataSourceBuilder` already handles.

- **Add a `CrystalJoinInfo` value type for join reconstruction.**
  - Rationale: the spec document calls for a specific join shape; a dedicated type makes the contract clear and is the only shape the join reconstructor consumes.
  - Alternatives considered: use a tuple. Rejected because named members are easier to read in the reconstruction code.

- **Pick a root table by preferring the table used in the report's main `Database` collection and walking the table links from there.**
  - Rationale: the Crystal table link graph is connected for a normal linked report, so any table can be the root. Using the first database table keeps the behaviour predictable and aligns with the existing `BuildDataSets` order.
  - Alternatives considered: derive the root table from the report's `DataDefinition` fields. Rejected because the existing code already iterates `report.Database.Tables` and that order is what downstream sections rely on.

- **Map Crystal `JoinType` strings to SQL keywords using a small lookup table.**
  - Rationale: the spec defines the mapping explicitly; an inline `switch` keeps the mapping local to the reconstructor.
  - Alternatives considered: reflection-based mapping. Rejected because the four values are stable and an explicit switch is easier to audit.

- **Emit `CommandType = StoredProcedure` only when the Crystal report actually exposes a stored procedure; otherwise keep `CommandType = Text`.**
  - Rationale: the RDL `CommandType` value is what tells SSRS how to execute the `CommandText`. Using the wrong value causes a runtime failure.
  - Alternatives considered: always emit `Text`. Rejected because stored procedure reports would then break at runtime.

- **Continue to fall back to the per-table `SELECT * FROM [TableName]` query when the dataset cannot be reconstructed (e.g. when `ISCDReportClientDocument` is null).**
  - Rationale: keeps backwards compatibility for callers that pass a `ReportDocument` without a client document.
  - Alternatives considered: throw. Rejected because the existing call site in `CrystalReportToSSRSConverterEngine` already guards against a null client document by skipping dataset building.

## Risks / Trade-offs

- **Crystal SDK behaviour varies by version** → Mitigation: wrap all metadata access in `try/catch`, log via `OTelLogHelper.LogError`, and fall back to the per-table `SELECT *` strategy.
- **Stored procedure reports lose parameter wiring at the SQL layer** → Mitigation: parameters remain as RDL `ReportParameter` entries; logged as a limitation for transparency.
- **Multi-database reports** → Mitigation: log a `CrossDatabaseJoins` limitation entry and fall back to single-table queries.
- **Unresolvable table links** → Mitigation: log a `TableLinkExtraction` limitation entry and fall back to a `SELECT *` query over the first table.

## Migration Plan

- Add the new types under `src/reports/dataSource/`:
  - `CrystalJoinInfo.cs`
  - `ReportDataSource.cs`
  - `JoinQueryBuilder.cs`
- Update `DataSourceBuilder.BuildDataSets` to call `ReportDataSourceDescriptor.Resolve` and the join query builder, and to emit a single consolidated dataset that reflects the detected kind. The `SqlCommand` branch additionally applies `JoinQueryBuilder.RewriteParameters` to the Crystal command text to translate `{?Param}` references to `@Param`.
- Add new keys to `src/reports/Limitation/limitations.json` for the warning cases listed above.
- Build the converter project in Debug configuration to confirm the change compiles.

## File-level consolidation and rename

During implementation, the originally planned separate `DatasourceDetectionResult.cs` and `DatasourceKind.cs` were merged into the detector file. That file was then renamed to `ReportDataSource.cs` to better reflect the role of the types it now hosts: the file contains the `ReportDataSourceKind` enum, the `ReportDataSourceDescriptor` class (with the `Resolve` factory that was originally `DatasourceDetector.Detect`), and the Crystal-metadata accessors that were the detector's responsibility. The merged types remain non-nested public types in the same namespace, so existing call sites compile unchanged.

## Open Questions

None.
