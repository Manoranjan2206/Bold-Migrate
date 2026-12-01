## ADDED Requirements

### Requirement: Suppressed box objects are hidden
When a Crystal Reports box object is suppressed, the generated RDL rectangle SHALL be marked hidden.

#### Scenario: Suppressed box converts to hidden rectangle
- **WHEN** the source box object has suppression enabled
- **THEN** the generated RDL rectangle SHALL include hidden visibility

### Requirement: Rounded corners are preserved when supported
When the source Crystal Reports box object uses rounded corners, the converter SHALL preserve that rounded-corner setting in the generated RDL rectangle when the target DOM exposes a supported corner property.

#### Scenario: Rounded corners map to supported rectangle property
- **WHEN** the source box object has rounded corners enabled
- **AND** the target RDL rectangle model exposes a supported corner property
- **THEN** the generated rectangle SHALL carry the rounded-corner setting
