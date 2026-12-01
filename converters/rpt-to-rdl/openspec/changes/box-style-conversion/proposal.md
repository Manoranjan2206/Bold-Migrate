## Why

Crystal Reports boxes currently convert to RDL rectangles with only position and size. Their visual formatting is lost, so background fills, borders, and suppression state do not carry into the generated RDL.

## What Changes

- Preserve Crystal box background color when converting to RDL rectangles.
- Preserve Crystal box border formatting, including visible line styles and colors, using the existing style helper.
- Preserve box suppression/visibility on the generated rectangle.
- Keep rectangle naming, layout, and report item initialization behavior unchanged.
- Mirror the same behavior in any legacy box builder path that is still used by the project.

## Capabilities

### New Capabilities
- `rectangle-style-conversion`: Convert Crystal Reports box objects into styled RDL rectangles with preserved background, borders, and suppression behavior.

### Modified Capabilities
None.

## Impact

- Affects rectangle conversion in the active report item pipeline under src/reports/sections/itemModel/Rectangle.cs.
- May require parity updates in the legacy builder under src/builder/ReportItemBuilder.cs if that path is still active.
- Reuses the existing style helper instead of introducing new border-mapping logic.
- Improves fidelity of generated RDL without changing the report structure or public conversion API.
