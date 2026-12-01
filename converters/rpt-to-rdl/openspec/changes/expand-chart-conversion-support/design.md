## Overview

This change upgrades chart conversion from a minimal scaffold to a structured chart pipeline that preserves the most important Crystal chart semantics in RDL output. The design keeps the current fallback behavior for inaccessible chart internals and adds focused helpers so the converter remains maintainable.

## Goals

- Preserve chart family semantics in the generated RDL.
- Carry over the most visible chart presentation settings.
- Keep the current minimal fallback path intact.
- Introduce small focused builders instead of one large chart method.
- Make the implementation easy to extend for additional chart families later.

## Non-Goals

- Exact visual parity with Crystal Reports for every chart option.
- A complete reimplementation of every Crystal chart feature.
- Changes to non-chart report items beyond what is needed for chart integration.

## Design

### Chart conversion flow

1. Read the Crystal chart object from the existing RAS bridge.
2. Create the base RDL chart shell with position, size, name, visibility, and dataset binding.
3. Map the chart family to an RDL visualization type and subtype.
4. Build chart areas, title, legend, axes, series, and data points from the source chart model.
5. Apply appearance settings such as palette, plot area, borders, and background where available.
6. If the RAS chart object is missing, emit the current minimal valid chart structure.

### Proposed helper structure

- `ChartTypeMapper`
  - Centralizes Crystal-to-RDL chart family mapping.
  - Handles stacked, clustered, exploded, 3D, and specialized variant selection when available.

- `ChartTitleBuilder`
  - Emits chart title and subtitle settings.
  - Preserves visibility, text, and basic formatting.

- `ChartLegendBuilder`
  - Emits legend visibility and placement settings.
  - Preserves the most useful layout and formatting options exposed by the source model.

- `ChartAxisBuilder`
  - Builds category, value, and secondary axes.
  - Preserves titles, scaling, labels, and gridlines where available.

- `ChartSeriesBuilder`
  - Builds series collections and data-point mappings.
  - Preserves series names, expressions, labels, and styling.

- `ChartAppearanceBuilder`
  - Applies chart background, plot area, border, palette, and 3D-related settings.

### Data mapping strategy

- Use condition fields for category hierarchies, as the current implementation already does.
- Use data fields for series and value expressions.
- For scatter and bubble charts, preserve X/Y binding semantics rather than forcing a single-value series model.
- Keep summary and formula handling consistent with the current expression builder logic.

### Fallback behavior

If the source chart internals cannot be read, the converter should continue emitting:

- a positioned chart item;
- a default chart area;
- a default series hierarchy;
- an empty category hierarchy;
- an empty series collection.

This prevents report corruption and preserves layout even when chart details cannot be recovered.

## Validation Plan

- Verify each major chart family produces a valid chart element in generated RDL.
- Confirm title, legend, axis, and series nodes are emitted when the source chart exposes them.
- Validate scatter and bubble data mappings with sample reports.
- Confirm fallback output remains valid when chart internals are unavailable.
- Compare generated RDL structure against representative source charts for regression coverage.
