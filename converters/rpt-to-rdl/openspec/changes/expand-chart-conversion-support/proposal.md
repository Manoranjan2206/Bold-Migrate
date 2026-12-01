## Why

Chart conversion currently emits only a minimal scaffold, so common Crystal chart families lose type semantics, titles, legends, axes, and series formatting during RPT-to-RDL conversion. This change is needed now to make chart output usable for real reports rather than just structurally present.

## What Changes

- Expand chart conversion beyond the current basic scaffold to preserve common chart-family semantics.
- Add support for richer chart type mapping, including stacked, clustered, 3D, and specialized chart variants where the input model exposes them.
- Preserve key chart presentation details such as title, legend, axes, plot area, series styling, and data labels.
- Improve chart data mapping for scatter and bubble charts so X/Y binding is handled correctly.
- Add regression coverage with sample reports that exercise major chart families and validate generated RDL structure.

## Capabilities

### New Capabilities
- `chart-conversion`: Convert Crystal chart objects into RDL charts with preserved type semantics, chart-level formatting, axis configuration, and series/data-point behavior.

### Modified Capabilities
- 

## Impact

Affects `src/reports/sections/itemModel/Chart.cs`, chart-related helpers/builders under `src/reports/sections/`, generated RDL structure, and sample/report validation assets used to verify chart output.
