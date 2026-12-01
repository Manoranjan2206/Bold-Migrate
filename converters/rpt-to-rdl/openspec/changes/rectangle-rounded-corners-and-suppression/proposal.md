## Why

Crystal Reports box objects currently convert to basic RDL rectangles, but suppression state is not preserved and rounded corners are not mapped when the target DOM supports them. This leads to visual and behavior mismatches in generated RDL and makes some reports render differently after conversion.

## What Changes

- Preserve suppression on converted box objects by emitting hidden visibility in the generated RDL rectangle.
- Preserve rounded-corner information from source box objects when the RDL rectangle model exposes a supported property.
- Keep existing rectangle layout conversion behavior unchanged.

## Capabilities

### New Capabilities
- `rectangle-rounded-corners-and-suppression`: box-to-rectangle conversion preserves suppression visibility and rounded-corner state when supported by the target DOM.

### Modified Capabilities
- None.

## Impact

- Affects the rectangle conversion path in the report section item model.
- May rely on the installed `BoldReports.RDL.DOM.Rectangle` API for corner support.
- No expected changes to report dispatching or unrelated item converters.