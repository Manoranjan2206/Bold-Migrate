## ADDED Requirements

### Requirement: Chart item creation and fallback
The converter SHALL create an RDL chart item for each Crystal chart object, preserving placement, size, name, visibility, and dataset binding. When chart internals are unavailable, the converter SHALL emit a valid minimal chart structure so the report remains renderable.

#### Scenario: Chart is converted with layout preserved
- **WHEN** a report contains a Crystal chart object with valid chart internals
- **THEN** the converter SHALL create an RDL chart with the same approximate position, size, name, visibility, and dataset association

#### Scenario: Chart internals are unavailable
- **WHEN** the Crystal chart internals cannot be accessed
- **THEN** the converter SHALL still emit a valid minimal chart structure at the correct location in the report

### Requirement: Chart type mapping preserves chart family semantics
The converter SHALL map Crystal chart families to the closest RDL visualization type and subtype so that clustered, stacked, line, area, pie, doughnut, scatter, bubble, radar, and specialized chart families preserve their intended semantics as closely as the target format allows.

#### Scenario: Common chart family is mapped
- **WHEN** the source chart is a bar, line, area, pie, doughnut, scatter, bubble, or radar chart
- **THEN** the converter SHALL map it to the closest corresponding RDL visualization type

#### Scenario: Variant chart family is mapped
- **WHEN** the source chart uses a stacked, 100% stacked, clustered, exploded, or 3D variant that is represented in the source model
- **THEN** the converter SHALL select an RDL chart type or subtype that best preserves that variant

### Requirement: Chart presentation properties are transferred
The converter SHALL transfer chart-level presentation properties where available, including title, subtitle, legend visibility, legend placement, plot area appearance, chart background, chart border, and palette or color selection.

#### Scenario: Title and legend are present
- **WHEN** the source chart defines a title or legend configuration
- **THEN** the converter SHALL emit corresponding RDL chart properties for the title and legend instead of omitting them

#### Scenario: Plot area and appearance are present
- **WHEN** the source chart defines plot area or chart appearance settings
- **THEN** the converter SHALL preserve the available background, border, and palette-related settings in the generated RDL chart

### Requirement: Axes and gridlines are preserved where available
The converter SHALL preserve category axes, value axes, secondary axes, axis titles, tick marks, label formatting, scaling, and gridline visibility or formatting when the source chart exposes those settings.

#### Scenario: Category and value axis settings exist
- **WHEN** the source chart defines category-axis or value-axis properties
- **THEN** the converter SHALL emit corresponding RDL axis configuration for titles, labels, scaling, and gridlines when those properties are available

#### Scenario: Secondary axis is used
- **WHEN** the source chart uses a secondary axis
- **THEN** the converter SHALL preserve the secondary-axis binding and related settings in the generated RDL chart

### Requirement: Series and data-point mapping preserve data semantics
The converter SHALL preserve series names, value expressions, category expressions, scatter and bubble X/Y bindings, data labels, point formatting, and basic series styling such as color, line, marker, and fill where those settings are available in the source model.

#### Scenario: Series uses regular chart data
- **WHEN** the source chart contains series and category data fields
- **THEN** the converter SHALL create matching RDL chart series and category expressions that preserve the source data mapping

#### Scenario: Scatter or bubble chart uses X and Y values
- **WHEN** the source chart is a scatter or bubble chart with distinct X and Y bindings
- **THEN** the converter SHALL map both value axes so the generated chart preserves the source data orientation

#### Scenario: Data labels or point formatting are present
- **WHEN** the source chart defines data labels, point colors, markers, or other point-level formatting
- **THEN** the converter SHALL emit the available RDL equivalents for those series or data-point settings
