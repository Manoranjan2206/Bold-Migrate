## ADDED Requirements

### Requirement: Preserve box styling on rectangle conversion
The system SHALL convert Crystal Reports `BoxObject` instances into RDL rectangles while preserving visual styling from the source box.

#### Scenario: Box with fill and borders
- **WHEN** a Crystal box has a background color and visible borders
- **THEN** the generated RDL rectangle SHALL include a `Style` node with the corresponding background color and border formatting

### Requirement: Preserve background color
The system SHALL map a Crystal box background color to the rectangle `BackgroundColor` style when the source color is present and not transparent.

#### Scenario: Box has a fill color
- **WHEN** a Crystal box has a non-empty, non-transparent background color
- **THEN** the generated rectangle SHALL include a `BackgroundColor` value formatted for RDL output

### Requirement: Preserve border formatting
The system SHALL map visible Crystal box border lines to the rectangle border styles and colors using the shared style helper logic.

#### Scenario: Box has visible line styles
- **WHEN** a Crystal box contains visible border lines such as single, double, dashed, or dotted
- **THEN** the generated rectangle SHALL emit RDL-compatible border styles for the corresponding edges

### Requirement: Omit style when no box formatting exists
The system SHALL omit the rectangle `Style` node when the source box has neither background color nor visible border formatting.

#### Scenario: Box has no visible styling
- **WHEN** a Crystal box has no fill color and no visible borders
- **THEN** the generated rectangle SHALL not include an empty `Style` node

### Requirement: Preserve box suppression
The system SHALL map Crystal box suppression to rectangle visibility by setting the generated rectangle to hidden when the source box is suppressed.

#### Scenario: Box is suppressed
- **WHEN** a Crystal box has suppression enabled
- **THEN** the generated RDL rectangle SHALL include visibility metadata that marks it as hidden
