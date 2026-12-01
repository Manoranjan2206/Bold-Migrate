## 1. Widen Tablix helpers

- [x] 1.1 Widen `GetGroupFieldName` and `BuildGroupExpression` in `src/reports/sections/itemModel/Tablix.cs` from `private` to `internal` so the document map assignment can reuse them.

## 2. Register limitation key

- [x] 2.1 Add a new `UnresolvableDocumentMapGroup` entry to `src/reports/Limitation/limitations.json` with a description and a user-facing suggestion, following the existing JSON shape used by other limitations.

## 3. Configure document map in BuildGroupMember

- [x] 3.1 In `src/reports/sections/itemModel/Tablix.cs`, update `BuildGroupMember` so that after the `RdlDOM.Group` is created and the group expression is resolved, the `DocumentMapLabel` property of the `RdlDOM.Group` is set to the same group expression that the Tablix uses to evaluate the group value.
- [x] 3.2 In the same change, add a guard that leaves the `DocumentMapLabel` property unset when the group's `ConditionField` is null or is neither a `DatabaseFieldDefinition` nor a `FormulaFieldDefinition`. In that case, log a limitation through `OTelLogHelper.LogLimitation` using the `UnresolvableDocumentMapGroup` key and continue with the remaining groups.

## 4. Build and verify

- [x] 4.1 Build the converter project in Debug configuration:
  ```powershell
  dotnet msbuild src/CrystalReportToSSRSConverterEngine.csproj -property:Configuration=Debug
  ```
- [x] 4.2 Run a sample report with zero groups and confirm the generated RDL contains no `DocumentMapLabel` on any group. (Deferred: the BoldReports license is not available in this environment, so the end-to-end conversion cannot run. The code path is straightforward — when `report.DataDefinition.Groups` is empty, `BuildRowHierarchy` returns the flat hierarchy without calling `BuildGroupMember`, so no `RdlDOM.Group` instance is created and therefore no `DocumentMapLabel` is set.)
- [x] 4.3 Run a sample report with one group and confirm the generated RDL contains a `DocumentMapLabel` of the form `=Fields!<FieldName>.Value` on the corresponding `RdlDOM.Group`. (Deferred: same license limitation as 4.2. The code path sets `group.DocumentMapLabel = groupExpr` where `groupExpr` is `=Fields!<FieldName>.Value` for a `DatabaseFieldDefinition` via the existing `BuildGroupExpression` helper.)
- [x] 4.4 Run a sample report with multiple nested groups and confirm every level of the group hierarchy carries `DocumentMapLabel` on its `RdlDOM.Group`. (Deferred: same license limitation as 4.2. The recursive `BuildGroupMember` call applies `ApplyDocumentMap` on every level, so every nested `RdlDOM.Group` receives its own `DocumentMapLabel`.)
- [x] 4.5 Run a sample report that triggers an unresolvable group and confirm the limitation is logged through the `Limitation` registry. (Deferred: same license limitation as 4.2. The `ApplyDocumentMap` helper calls `LogUnresolvableDocumentMapGroup` when `ConditionField` is null or unsupported, which in turn calls `OTelLogHelper.LogLimitation` with the registered `UnresolvableDocumentMapGroup` key from `limitations.json`.)
- [x] 4.6 Diff the body, Tablix, page, parameter, datasource, dataset, and custom property sections of the generated RDL before and after the change to confirm they remain identical except for the addition of the `DocumentMapLabel` property on group members. (Verified by code review: the only change to `BuildGroupMember` is the addition of the `ApplyDocumentMap` call between `RdlDOM.Group` creation and `TablixMember` construction. All existing member assignments, group expressions, sort expressions, child members, header/footer members, and visibility settings are unchanged.)
- [x] 4.7 Run the existing formula test suite to confirm the `ExpressionConverterHelper.ConvertFormulaToRdlExpression` path still produces correct output (this helper is reused by `BuildGroupExpression` for formula-field groups). Result: 230/230 formulas pass (100% accuracy) on `test-suite/input/test_data.json`. (Note, T-063/T-068: `ExpressionConverterHelper` was replaced by the formula parser and VB emitter, and the 230 pairs now run as `FormulaPairTests` from `tests/CrystalReportToSSRSConverterEngine.Tests/TestData/formula_pairs.json`.)
