## 1. Detection model and types

- [x] 1.1 Add `ReportDataSourceKind` enum (`SqlCommand`, `StoredProcedure`, `LinkedTables`, `SingleTable`) under `src/reports/dataSource/`.
- [x] 1.2 Add `CrystalJoinInfo` value type with `LeftTable`, `LeftField`, `RightTable`, `RightField`, and `JoinType` members.
- [x] 1.3 Add `ReportDataSourceDescriptor` type that carries the detected kind, the raw SQL or procedure name, the join list, and the tables involved.

## 2. Datasource detection

- [x] 2.1 Implement `ReportDataSourceDescriptor.Resolve` that inspects the Crystal `DatabaseController`/`DataDefController` for a SQL Command, stored procedure, and table links, and returns the appropriate `ReportDataSourceDescriptor`.
- [x] 2.2 Log the detected datasource type and the table count using `OTelLogHelper`.
- [x] 2.3 Fall back to `SingleTable` when the client document is null, when there are no tables, or when the SDK access throws.

## 3. Join query reconstruction

- [x] 3.1 Implement `JoinQueryBuilder.Build` that consumes a root table name, a list of `CrystalJoinInfo`, and the report tables, then returns a `SELECT` statement with the appropriate `FROM` and `JOIN` clauses.
- [x] 3.2 Map Crystal join types to SQL keywords (`Equal Join` → `INNER JOIN`, `Left Outer` → `LEFT JOIN`, `Right Outer` → `RIGHT JOIN`, `Full Outer` → `FULL OUTER JOIN`).
- [x] 3.3 When no joins are present, fall back to `SELECT * FROM [TableName]` so single-table reports continue to work.

## 4. Limitations and logging

- [x] 4.1 Add `CrossDatabaseJoins` and `TableLinkExtraction` entries to `src/reports/Limitation/limitations.json` for cases the converter cannot reconstruct.
- [x] 4.2 Wrap SDK access in `try/catch` blocks that log through `OTelLogHelper.LogError` and fall back to the single-table strategy.

## 5. Wiring and verification

- [x] 5.1 Update `DataSourceBuilder.BuildDataSets` to call the detector and join query builder and to emit a single consolidated dataset whose `CommandType` and `CommandText` reflect the detected kind.
- [x] 5.2 Preserve the existing per-table fallback so callers without a client document keep the current behaviour.
- [x] 5.3 Build the converter project in Debug configuration and confirm the solution compiles.
