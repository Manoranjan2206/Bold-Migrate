# Chart Conversion Validation and Implementation Gap Report

## Purpose
This document validates the existing chart conversion implementation in the RPT-to-RDL converter and captures the missing chart capabilities that still need to be implemented. It is intended to be used as an agent-ready input for completing full chart support.

## Scope
The current converter already creates a basic chart item and populates minimal chart structure. The remaining work is to expand support so that chart conversion covers all common chart families and their associated properties with reasonable fidelity.

## Current Implementation Status

### What is already implemented
The current implementation in [src/reports/sections/itemModel/Chart.cs](src/reports/sections/itemModel/Chart.cs) already:
- creates a chart item with position, size, name, and visibility;
- reads the Crystal chart object through the internal RAS object bridge;
- maps a small set of Crystal chart styles to RDL visualization types;
- creates a basic chart area;
- creates a basic series hierarchy;
- creates a basic category hierarchy from condition fields;
- creates a basic data structure with one series per data field;
- builds simple data expressions for fields and summary operations;
- provides a fallback path when the RAS chart object is unavailable.

### Current implementation quality
The current implementation is a functional scaffold, not a full-featured chart converter. It is suitable for basic chart placement and minimal structure, but it does not yet carry over most chart-specific formatting and semantics.

## Validation Findings

### 1. Chart type support is incomplete
The current type mapping only covers a narrow subset of chart families.

#### Currently mapped
- Bar -> Column
- Line -> Line
- Area -> Area
- Pie -> Shape
- Doughnut -> Shape
- XY Scatter -> Scatter
- Bubble -> Scatter
- Radar -> Polar

#### Missing or weakly mapped chart families
- Stacked and 100% stacked variants
- Clustered bar/column variants
- 3D chart variants
- Combination charts
- Polar/filled radar variants
- High-low/stock-style charts, if present in the input model
- Funnel, pyramid, and similar specialized shapes
- Surface or contour charts, if present in the input model

### 2. Chart properties are mostly not transferred
The following chart properties are not currently handled in the converter:

#### Chart title and subtitle
- Title text
- Subtitle text
- Title placement
- Title font, size, color, alignment
- Title border/background
- Title visibility

#### Legend
- Legend visibility
- Legend position
- Legend layout
- Legend title
- Legend item formatting
- Legend border/background/shadow

#### Plot area and canvas
- Plot area background color
- Plot area border style
- Plot area clipping/inner padding
- Plot area position and size
- 3D plot area settings

#### Axes
- Category axis properties
- Value axis properties
- Secondary axis properties
- Axis title text
- Axis title formatting
- Axis line style and color
- Tick marks and labels
- Axis interval and scaling
- Logarithmic scale
- Reverse order
- Axis crossing and margin behavior
- Gridline visibility and formatting

#### Series and data points
- Series color and palette mapping
- Series line style, width, dash pattern
- Marker style, size, fill, border
- Data label visibility and formatting
- Data point labels
- Point colors and gradients
- Point shape and size
- Series order and grouping
- Stacking mode
- Trend lines
- Error bars
- Tooltips
- Conditional formatting

#### Chart-level appearance
- Chart background color
- Chart border style
- Shadow and glow
- 3D depth, perspective, rotation
- Wall/floor styling for 3D charts
- Palette selection and custom color list
- Anti-aliasing and rendering hints

#### Data mapping semantics
- Correct x-axis and y-axis binding for scatter/bubble charts
- Multiple category groups
- Multiple value fields per series
- Combined series with mixed chart types
- Formula-based and summarized field handling for advanced cases

## Gap Matrix

| Area | Current State | Missing Support | Priority |
| --- | --- | --- | --- |
| Basic chart creation | Implemented | None | High |
| Chart type mapping | Partial | Full type family support | High |
| Title | Not implemented | Full title/subtitle support | High |
| Legend | Not implemented | Full legend support | High |
| Axes | Not implemented | Axis title, labels, scaling, gridlines | High |
| Series styling | Not implemented | Color, line, marker, fill, transparency | High |
| Data labels | Not implemented | Labels, formatting, point-level labels | High |
| Plot area | Not implemented | Fill, border, inner positioning | Medium |
| 3D settings | Not implemented | Rotation, depth, perspective, walls/floor | Medium |
| Advanced series behaviors | Not implemented | Trend lines, error bars, stacking, combo charts | Medium |

## Recommended Implementation Plan for the Agent

### Phase 1: Expand the chart type mapping layer
Implement a richer type mapper that handles:
- bar/column and stacked variants;
- line/area and stacked variants;
- pie/doughnut and exploded variants;
- scatter/bubble and related variants;
- radar/polar and filled variants;
- specialized chart families when the Crystal object model exposes them.

Implementation note:
Use the Crystal chart style and chart definition objects to determine the family first, then choose the appropriate RDL visualization type and subtype.

### Phase 2: Add chart-level property support
Create helpers for:
- title/subtitle;
- legend;
- plot area;
- chart background and border;
- chart palette and colors.

The converter should build these as RDL chart properties rather than only emitting a bare chart container.

### Phase 3: Add axis support
Implement axis helpers for:
- category axis;
- value axis;
- secondary axes;
- axis labels and titles;
- major/minor gridlines;
- tick marks;
- axis scaling and interval settings.

### Phase 4: Add series and data-point support
Implement series conversion that includes:
- category values;
- value expressions;
- series names and labels;
- point-level labels;
- color and marker style;
- line and fill style;
- stacking;
- trend lines;
- error bars.

### Phase 5: Add rendering-specific support
Handle chart rendering properties such as:
- 3D chart options;
- doughnut hole size;
- exploded slices;
- bubble size expressions;
- radar style differences;
- shadow and border effects.

### Phase 6: Add validation and regression coverage
Create sample chart reports using multiple chart families and verify the generated RDL for:
- structure correctness;
- proper property emission;
- valid chart type mapping;
- absence of duplicate or invalid nodes.

## Suggested Implementation Structure
The agent should introduce helper methods and small focused builders rather than trying to place all logic in one method. Suggested structure:
- ChartTypeMapper
- ChartStyleBuilder
- ChartTitleBuilder
- ChartLegendBuilder
- ChartAxisBuilder
- ChartSeriesBuilder
- ChartDataPointBuilder
- ChartAppearanceBuilder

This keeps the converter maintainable and makes it easier to support new chart families incrementally.

## Concrete Missing Properties to Implement First
The following are the highest-value missing properties to implement first:

1. Chart title and subtitle
2. Legend visibility and placement
3. Plot area background and border
4. Category axis and value axis configuration
5. Series label and point label support
6. Series color and marker configuration
7. Chart palette and default style support
8. Stacked and clustered chart variants
9. 3D chart properties
10. Data point-level formatting

## Acceptance Criteria
The chart conversion work should be considered complete when the converter can:
- create a chart for each supported Crystal chart family;
- preserve chart type semantics in RDL;
- carry over titles, legends, axes, and plot-area formatting;
- preserve series styling and data labels;
- generate structurally valid RDL for common chart scenarios;
- handle at least one sample per major chart family without losing layout or data semantics.

## Notes for the Agent
- Keep the current basic implementation as the baseline.
- Prefer incremental support over a single large rewrite.
- Use the Crystal chart object model to inspect available properties rather than hard-coding unsupported assumptions.
- Preserve the existing fallback behavior when the RAS object is not exposed.
- Validate output by inspecting generated RDL and comparing chart structure and properties against the source chart.
