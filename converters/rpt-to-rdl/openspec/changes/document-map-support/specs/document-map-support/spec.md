## Purpose

Lets converted RDL reports expose a document map that mirrors the Crystal Reports group hierarchy, so report consumers can navigate the report by group values just like in Crystal.

## ADDED Requirements

### Requirement: Configure document map on Tablix group members
The converter SHALL set the `DocumentMapLabel` property on the `BoldReports.RDL.DOM.Group` instance created for every Crystal Reports group in the body Tablix, so the generated RDL exposes a document map that mirrors the Crystal group hierarchy.

#### Scenario: One Crystal group produces one configured group
- **WHEN** the source Crystal report defines exactly one group
- **THEN** the body Tablix contains exactly one group member whose `RdlDOM.Group` carries a `DocumentMapLabel`

#### Scenario: Multiple nested groups produce nested configured groups
- **WHEN** the source Crystal report defines multiple groups in a parent/child nesting
- **THEN** every level of the body Tablix group hierarchy carries a `DocumentMapLabel` on its `RdlDOM.Group`, in source order

### Requirement: Document map label uses the same expression as the Tablix group
The converter SHALL set `DocumentMapLabel` to the same RDL expression that the body Tablix uses to evaluate the group value, so the document map label is consistent with the rendered group.

#### Scenario: Database-field group label
- **WHEN** a Crystal group is driven by a `DatabaseFieldDefinition`
- **THEN** the `DocumentMapLabel` of the corresponding `RdlDOM.Group` SHALL be `=Fields!<FieldName>.Value`, using the same field name the Tablix group expression references

#### Scenario: Formula-field group label
- **WHEN** a Crystal group is driven by a `FormulaFieldDefinition`
- **THEN** the `DocumentMapLabel` of the corresponding `RdlDOM.Group` SHALL be the formula converted through the existing formula-to-RDL expression helper, matching the Tablix group expression exactly

### Requirement: Skip document map when no groups exist
When the source report has zero groups, the converter SHALL NOT configure `DocumentMapLabel` on any `RdlDOM.Group`, because the body Tablix contains no group members.

#### Scenario: Ungrouped report has no document map
- **WHEN** the source report defines zero groups
- **THEN** no `RdlDOM.Group` in the generated RDL carries a `DocumentMapLabel`

### Requirement: Fallback for unresolvable groups
If a group's `ConditionField` is null or is neither a `DatabaseFieldDefinition` nor a `FormulaFieldDefinition`, the converter SHALL skip setting `DocumentMapLabel` on that group's `RdlDOM.Group`, log a limitation entry through the existing `Limitation` registry, and continue with the remaining groups.

#### Scenario: Group with null condition field is skipped
- **WHEN** a group's `ConditionField` is null
- **THEN** the converter leaves the `DocumentMapLabel` of the corresponding `RdlDOM.Group` unset, logs a limitation entry, and processes the remaining groups

#### Scenario: Group with unsupported condition field is skipped
- **WHEN** a group's `ConditionField` is not a `DatabaseFieldDefinition` and not a `FormulaFieldDefinition`
- **THEN** the converter leaves the `DocumentMapLabel` of the corresponding `RdlDOM.Group` unset, logs a limitation entry, and processes the remaining groups

### Requirement: Register unresolvable group limitation
Whenever a group is skipped due to an unresolvable condition field, the converter SHALL log a limitation entry using a key registered in `src/reports/Limitation/limitations.json` (such as `UnresolvableDocumentMapGroup`).

#### Scenario: Limitation is registered
- **WHEN** the converter skips a group due to an unresolvable condition field
- **THEN** the resulting log entry references a key that exists in `src/reports/Limitation/limitations.json`

### Requirement: Preserve existing conversion outputs
The document map addition SHALL NOT alter body, Tablix, page, parameter, datasource, dataset, or custom property outputs in any way other than setting the new `DocumentMapLabel` property on group members. The new behavior SHALL apply in both single-file and batch conversion paths.

#### Scenario: Body and other outputs are unchanged
- **WHEN** the document map feature is enabled
- **THEN** the body, Tablix, page, parameters, datasources, datasets, and custom properties of the generated RDL remain identical to the pre-change baseline except for the addition of `DocumentMapLabel` on group members

#### Scenario: Single-file and batch conversion both configure the document map
- **WHEN** the converter runs in single-file mode
- **AND** the source report defines groups
- **THEN** the generated RDL contains `DocumentMapLabel` on the corresponding `RdlDOM.Group` instances

- **WHEN** the converter runs in batch mode
- **AND** a source report in the batch defines groups
- **THEN** the generated RDL for that report contains `DocumentMapLabel` on the corresponding `RdlDOM.Group` instances
