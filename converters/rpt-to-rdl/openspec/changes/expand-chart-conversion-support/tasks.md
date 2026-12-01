## 1. Chart type mapping
- [x] Extract chart family mapping from `Chart.cs` into a dedicated mapper/helper.
- [x] Add support for stacked, clustered, exploded, 3D, radar, scatter, bubble, pie, and doughnut variants where the source model exposes them.

## 2. Chart presentation builders
- [x] Add helpers for chart title and subtitle emission.
- [x] Add helpers for legend visibility, placement, and basic formatting.
- [x] Add helpers for plot area, background, border, and palette settings.

## 3. Axis support
- [x] Add helpers for category, value, and secondary axes.
- [x] Preserve axis titles, labels, tick marks, scaling, and gridline settings when available.

## 4. Series and data-point support
- [x] Expand series generation to preserve names, category/value bindings, and point-level formatting.
- [x] Preserve scatter and bubble X/Y mapping semantics.
- [x] Add support for series styling such as color, line, marker, and fill where available.

## 5. Fallback and compatibility
- [x] Keep the current minimal fallback behavior when the chart RAS object is unavailable.
- [x] Ensure generated RDL remains valid for charts that only expose partial source metadata.

## 6. Regression coverage
- [ ] Add or update sample chart reports that cover the major chart families.
- [ ] Validate generated RDL for structure, chart type mapping, and key preserved properties.
- [ ] Compare output against representative source charts to confirm layout and data semantics.
