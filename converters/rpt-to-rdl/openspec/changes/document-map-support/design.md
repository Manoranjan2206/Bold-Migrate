## Context

The current RPT-to-RDL converter already walks `ReportDocument.DataDefinition.Groups` inside the body Tablix builder at `src/reports/sections/itemModel/Tablix.cs`:

- `GetCrystalGroups(report)` returns `report.DataDefinition.Groups`.
- `GetGroupFieldName(crystalGroup)` resolves the user-visible field name from `crystalGroup.ConditionField.Name`.
- `BuildGroupExpression(crystalGroup)` returns the RDL group expression (a `=Fields!<Name>.Value` reference for `DatabaseFieldDefinition` or a converted formula for `FormulaFieldDefinition`).
- `BuildGroupMember(groups, index, …)` recurses through the group list to build the nested `TablixMember` tree that drives the report body, creating an `RdlDOM.Group` for each level.

The DOM API inspection (via reflection on `BoldReports.WPF.dll`) confirmed that there is no top-level `<DocumentMap>` element on `BoldReports.RDL.DOM.ReportDefinition` and no `DocumentMap*` types in the `BoldReports.RDL.DOM` namespace. Instead, the DOM exposes document-map support **per group** on the `RdlDOM.Group` type:

- `Group.DocumentMapLabel` — the label expression shown in the document map for that group level.
- `Group.DocumentMapLabelLocID` — the localization id for the label (optional).

(The DOM does **not** expose `DocumentMapKey` or `DocumentMapKeyLocID` on `RdlDOM.Group`; the key is implicit from the group value itself, per the [BoldReports documentation](https://help.boldreports.com/enterprise-reporting/designer-guide/report-designer/compose-report/document-map/).)

Per the documentation, the document map is configured "for a table or matrix group" and appears in the viewer as a side pane of navigational links in a hierarchical structure.

The change must set the `DocumentMapLabel` property on the `RdlDOM.Group` instance already created in `BuildGroupMember` so the body Tablix exposes the document map that mirrors the Crystal group hierarchy.

## Goals / Non-Goals

**Goals:**
- Configure the document map on every Crystal group by setting `DocumentMapLabel` on the `RdlDOM.Group` created in `BuildGroupMember`.
- Reuse the existing group-name and group-expression helpers from the Tablix builder so the document map label expression stays consistent with the Tablix group expression.
- Keep the change additive and localized to the Tablix builder plus a limitation registry entry.
- Log unresolvable groups through the existing `Limitation` registry.
- Leave body, Tablix, page, parameter, datasource, dataset, and custom property outputs unchanged in every other respect.

**Non-Goals:**
- Custom per-group label text from Crystal (the source property is not surfaced today).
- Cross-dataset document maps.
- Runtime reordering of the document map nodes.
- Localization or reformatting of label text.
- Top-level `<DocumentMap>` element on `ReportDefinition` (not exposed by the installed DOM).
- Setting a separate `DocumentMapKey` (not exposed by the installed DOM; the key is implicit from the group value).
- Renderer-specific extensions beyond the BoldReports per-group document map model.

## Decisions

### 1. Set document map on the `RdlDOM.Group` created in `BuildGroupMember`
- The DOM exposes `DocumentMapLabel` on `RdlDOM.Group`, which is the same type the existing `BuildGroupMember` already instantiates for every Crystal group.
- **Approach**: After creating the `RdlDOM.Group` in `BuildGroupMember`, resolve the group’s label expression (reusing the existing `BuildGroupExpression` helper) and assign it to `group.DocumentMapLabel`.
- **Alternatives considered**:
  - Add a separate `DocumentMapBuilder` module that walks groups and produces a top-level `DocumentMap` element — rejected because the DOM does not expose that element on `ReportDefinition`. The per-group API is the only available surface.
  - Set `DocumentMapLabel` on `TablixMember` instead of `Group` — rejected because `Group` is the canonical place for the per-group expression and the rest of the Tablix code already configures `Group` (name, group expressions, sort expressions).

### 2. Reuse Tablix helpers instead of duplicating logic
- The Tablix builder already owns the canonical group-name resolution and the group-expression builder. Duplicating them would create drift between the Tablix group expression and the document map label.
- **Approach**: Widen `GetGroupFieldName` and `BuildGroupExpression` in `src/reports/sections/itemModel/Tablix.cs` from `private` to `internal`, and call them directly when building the document map label. The label and key both reuse the same group expression.
- **Alternatives considered**:
  - Copy the helpers into the Tablix builder as `private` overloads — rejected because it creates two sources of truth and risks drift.
  - Move the helpers to a separate `GroupHelper` file — rejected because it adds an extra file for two short pure functions.

### 3. Skip groups whose `ConditionField` is null or unsupported
- When a group’s condition field cannot be resolved, the document map cannot be configured. The Tablix member must still be created (it carries the layout), but the `DocumentMapLabel`/`DocumentMapKey` properties are left unset and a limitation is logged.
- **Approach**: Wrap the `DocumentMapLabel`/`DocumentMapKey` assignment in a check for a null or unsupported `ConditionField`. When the check fails, log a limitation entry through `OTelLogHelper.LogLimitation` using the `UnresolvableDocumentMapGroup` key, and continue.
- **Alternatives considered**:
  - Emit a placeholder label (e.g., empty string) — rejected because an empty label produces an unusable document map entry.
  - Throw an exception — rejected because limitation logging is the established pattern for partial conversion gaps and the rest of the Tablix must still render.

### 4. Limitation registration
- Add a new key `UnresolvableDocumentMapGroup` to `src/reports/Limitation/limitations.json` with a description and a user-facing suggestion.
- Use the existing `OTelLogHelper.LogLimitation(...)` call to log the limitation.
- **Alternatives considered**:
  - Reuse an existing limitation key — rejected because none of the existing keys describe a document-map-specific gap.
  - Throw an exception — rejected because limitation logging is the established pattern for partial conversion gaps.

## Risks / Trade-offs

- **[Risk]** `ExpressionConverterHelper.ConvertFormulaToRdlExpression` may produce a value that is not a valid standalone RDL expression (e.g., a quoted literal without an `=` prefix). → **Mitigation**: Reuse `BuildGroupExpression` exactly — the Tablix already depends on the same path, so output is consistent.
- **[Risk]** A group driven by a `GroupNameFieldDefinition` whose `ConditionField` is a formula could produce a label that the renderer cannot resolve. → **Mitigation**: Reuse `BuildGroupExpression` exactly — the Tablix already depends on the same path, so output is consistent.
- **[Risk]** Group order in the document map differs from the source. → **Mitigation**: Iterate `report.DataDefinition.Groups` in its natural order, matching the existing Tablix walk.
- **[Trade-off]** Widening two helper methods from `private` to `internal` slightly enlarges the public surface of the Tablix builder. → **Trade-off resolution**: Acceptable because both helpers are pure functions with no side effects and remain opt-in for new callers.

## Migration Plan

1. Widen `GetGroupFieldName` and `BuildGroupExpression` in `src/reports/sections/itemModel/Tablix.cs` from `private` to `internal`.
2. Register a new `UnresolvableDocumentMapGroup` key in `src/reports/Limitation/limitations.json`.
3. Add the document map assignment inside `BuildGroupMember` in `src/reports/sections/itemModel/Tablix.cs` so the `RdlDOM.Group` instance carries `DocumentMapLabel` and `DocumentMapKey`.
4. Build the project in Debug configuration.
5. Validate with sample reports that exercise zero, one, and nested groups.
6. Roll back by removing the document map assignment and the limitation entry. No other code paths are touched.

## Open Questions

None. The per-group `DocumentMapLabel`/`DocumentMapKey` API on `RdlDOM.Group` is the only document map surface exposed by the installed DOM, and the change is a direct application of that API.
