## Purpose

Detect the Crystal Reports datasource type (SQL Command, Stored Procedure, Linked Tables, Single Table) and emit the corresponding RDL dataset query so converted reports execute correctly against the original data source.

## ADDED Requirements

### Requirement: Detect Crystal Reports datasource type
The system SHALL automatically determine whether the report datasource is `SqlCommand`, `StoredProcedure`, `LinkedTables`, or `SingleTable` before generating the RDL dataset.

#### Scenario: Report uses a SQL Command
- **WHEN** the Crystal report defines a SQL Command as its main datasource
- **THEN** the detected datasource type SHALL be `SqlCommand`

#### Scenario: Report uses a stored procedure
- **WHEN** the Crystal report defines a stored procedure as its main datasource
- **THEN** the detected datasource type SHALL be `StoredProcedure`

#### Scenario: Report uses linked tables
- **WHEN** the Crystal report joins two or more tables through table links and has no SQL command or stored procedure
- **THEN** the detected datasource type SHALL be `LinkedTables`

#### Scenario: Report uses a single table
- **WHEN** the Crystal report references exactly one table and has no SQL command, stored procedure, or table links
- **THEN** the detected datasource type SHALL be `SingleTable`

### Requirement: Use SQL Command text as the RDL CommandText
When the detected datasource type is `SqlCommand`, the system SHALL use the Crystal SQL Command text directly as the RDL `CommandText` with `CommandType = Text`.

#### Scenario: SQL Command is present
- **WHEN** the Crystal report contains a SQL Command statement
- **THEN** the generated RDL dataset SHALL contain that statement verbatim as `CommandText` and use `CommandType = Text`

### Requirement: Rewrite Crystal parameter references in SQL Command text
When the detected datasource type is `SqlCommand`, the system SHALL rewrite every Crystal parameter reference of the form `{?ParameterName}` in the SQL text to the RDL/SQL Server form `@ParameterName` so the converted report executes against the original data source. Parameter names that contain characters illegal in an RDL identifier (spaces, dots, etc.) SHALL be sanitised (each illegal character replaced with `_`).

#### Scenario: SQL Command contains Crystal parameter references
- **WHEN** the Crystal SQL Command text contains one or more `{?Param}` placeholders
- **THEN** the generated RDL `CommandText` SHALL contain the same statement with each `{?Param}` rewritten to `@Param` (using the sanitised name where applicable) so SSRS binds the corresponding RDL `ReportParameter` at execution time

#### Scenario: SQL Command has no parameter references
- **WHEN** the Crystal SQL Command text contains no `{?Param}` placeholders
- **THEN** the generated RDL `CommandText` SHALL be identical to the source text

### Requirement: Use stored procedure name as the RDL CommandText
When the detected datasource type is `StoredProcedure`, the system SHALL use the stored procedure name as the RDL `CommandText` with `CommandType = StoredProcedure`.

#### Scenario: Stored procedure is present
- **WHEN** the Crystal report datasource is a stored procedure
- **THEN** the generated RDL dataset SHALL set `CommandText` to the procedure name and `CommandType` to `StoredProcedure`

### Requirement: Reconstruct JOIN SQL for linked tables
When the detected datasource type is `LinkedTables`, the system SHALL reconstruct a SQL statement that joins the report tables using the table links defined in the Crystal metadata.

#### Scenario: Two or more linked tables
- **WHEN** the Crystal report has at least one table link between two tables
- **THEN** the generated RDL dataset SHALL contain a `SELECT` statement with the report fields and the `FROM`/`JOIN` clauses reconstructed from those links

#### Scenario: Join type mapping
- **WHEN** reconstructing JOIN clauses
- **THEN** the system SHALL map Crystal `Equal Join` to `INNER JOIN`, `Left Outer` to `LEFT JOIN`, `Right Outer` to `RIGHT JOIN`, and `Full Outer` to `FULL OUTER JOIN`

#### Scenario: Single table with no links
- **WHEN** the report references a single table and no table links are present
- **THEN** the reconstructed query SHALL fall back to `SELECT * FROM [TableName]`

### Requirement: Preserve single-table fallback
When the detected datasource type is `SingleTable`, the system SHALL emit a `SELECT * FROM [TableName]` query so behaviour remains compatible with reports that have no joins or commands.

#### Scenario: Single table only
- **WHEN** the report has a single table and no joins, commands, or stored procedures
- **THEN** the generated RDL dataset SHALL contain `SELECT * FROM [TableName]` as the `CommandText`

### Requirement: Log the detected datasource type
The system SHALL emit an information-level log entry containing the detected datasource type and the number of tables found whenever a Crystal report is processed.

#### Scenario: Datasource detection logging
- **WHEN** the converter finishes detecting the report datasource
- **THEN** the system SHALL log a message that includes the detected datasource type and the table count
