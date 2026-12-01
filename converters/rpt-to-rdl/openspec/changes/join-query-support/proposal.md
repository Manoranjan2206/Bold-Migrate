## Why

The current converter only generates a single-table `SELECT * FROM [Table]` for every Crystal Reports dataset. Reports that use SQL Commands, Stored Procedures, or Linked Tables silently lose their join logic and stored procedure definitions when converted to RDL, producing RDL datasets that fail at runtime or return incorrect data.

## What Changes

- Add automatic detection of the report datasource type: `SqlCommand`, `StoredProcedure`, `LinkedTables`, or `SingleTable`.
- Extract SQL Command text directly from Crystal Reports and use it as the RDL `CommandText`.
- Reconstruct JOIN SQL for linked-table reports by walking `TableLinks` from the Crystal metadata.
- Detect stored procedure datasources and emit the procedure name as the RDL `CommandText` with `CommandType = StoredProcedure`.
- Build a single consolidated dataset that reflects the detected datasource type so downstream body/tablix rendering continues to work.
- Keep the existing per-table fallback for single-table reports so behaviour stays backwards compatible.
- Add information, warning, and limitation log entries that describe what was detected and reconstructed.

## Capabilities

### New Capabilities
- `join-query-dataset`: Detect Crystal Reports datasource type (SQL Command, Stored Procedure, Linked Tables, Single Table) and emit the corresponding RDL dataset query (raw SQL, stored procedure call, or reconstructed JOIN SQL).

### Modified Capabilities
None.

## Impact

- Affects `src/reports/dataSource/DataSourceBuilder.cs` (the `BuildDataSets` path).
- Adds new types under `src/reports/dataSource/` for datasource detection and join reconstruction.
- Adds new limitation keys to `src/reports/Limitation/limitations.json` for unsupported reconstruction cases.
- Reuses the existing Crystal metadata accessors (`ReportClientDocument`, `DatabaseController`, `DataDefController`) and the existing OTel logging helpers.
- Does not change the public conversion API in `src/CrystalReportToSSRSConverterEngine.cs`.
