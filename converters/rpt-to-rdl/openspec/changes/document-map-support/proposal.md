## Why

Crystal Reports exposes group values as a document map in a tree structure inside the viewer. The current RPT-to-RDL conversion emits a body Tablix that already mirrors the Crystal group hierarchy, but it does not configure the document map on the Tablix group members, so consumers (SSRS, BoldReports Viewer, and any RDL 2016-compatible renderer) cannot show the document map that users expect. Adding document map support preserves navigation behavior and brings the converted report in line with Crystal’s UX.

The BoldReports RDL DOM does **not** expose a top-level `<DocumentMap>` element on `ReportDefinition`. Instead, the document map is configured **per Tablix group** via the `Group.DocumentMapLabel` property exposed by `BoldReports.RDL.DOM.Group`. The implementation must set that property on the `RdlDOM.Group` instances that the Tablix builder already creates for each Crystal group.

## What Changes

- Set `DocumentMapLabel` on every `RdlDOM.Group` created in `BuildGroupMember` inside `src/reports/sections/itemModel/Tablix.cs` so the body Tablix exposes a document map that mirrors the Crystal group hierarchy.
- Reuse the existing `GetGroupFieldName` and `BuildGroupExpression` helpers (widened from `private` to `internal`) so the document map label expression stays consistent with the Tablix group expression.
- Register a new `UnresolvableDocumentMapGroup` limitation in `src/reports/Limitation/limitations.json` and use it when a group’s condition field cannot be resolved.
- Do not alter body, tablix, page, parameter, datasource, dataset, or custom property outputs.

## Capabilities

### New Capabilities
- `document-map-support`: Configure per-group `DocumentMapLabel` on the Tablix group members so the generated RDL exposes a document map that mirrors the Crystal group hierarchy.

### Modified Capabilities
- None.

## Impact

- Affects `src/reports/sections/itemModel/Tablix.cs` (set `DocumentMapLabel`/`DocumentMapKey` in `BuildGroupMember`; widen `GetGroupFieldName` and `BuildGroupExpression` to `internal`).
- Adds an entry to `src/reports/Limitation/limitations.json` for unresolvable groups.
- No new external dependencies; no changes to public API or batch/single-file behavior.
- No new builder module is needed — the change lives entirely inside the existing Tablix builder.
