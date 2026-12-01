## Context

The converter already turns Crystal Reports `BoxObject` values into RDL rectangles in `src/reports/sections/itemModel/Rectangle.cs`. That path currently maps position, size, and basic rectangle styling, and it already handles hidden visibility for suppressed boxes in the implementation path. The remaining gap is rounded-corner preservation: the converter must use the installed `BoldReports.RDL.DOM.Rectangle` surface only when it exposes a supported corner-related property.

The implementation should remain localized to the rectangle builder and avoid broad changes to the report item pipeline.

## Goals / Non-Goals

**Goals:**
- Preserve suppression state by emitting hidden visibility for suppressed box objects.
- Preserve rounded-corner information when the target RDL DOM supports it.
- Keep existing rectangle layout and style conversion behavior unchanged.
- Keep the fix isolated to rectangle conversion logic.

**Non-Goals:**
- Adding new report-item types or changing the dispatcher in `ReportItemBuilder`.
- Introducing custom XML extensions or unsupported corner encodings.
- Refactoring shared style helpers unless it is required for the rectangle path.

## Decisions

1. **Keep the behavior in the rectangle builder**
   - The rectangle converter already owns box-to-rectangle translation, so the new behavior belongs there.
   - **Alternatives considered:** moving the logic into `ReportItemBuilder` or a new shared conversion layer. Rejected because this would spread a small fix across unrelated code.

2. **Use the native DOM property only if the installed `BoldReports.RDL.DOM.Rectangle` type supports rounded corners**
   - The design should not invent a property name or add an unsupported representation.
   - The implementation should inspect the actual DOM API and map to the closest native corner property if one exists.
   - **Alternatives considered:** store the value in custom properties or style metadata. Rejected because the requirement is to preserve the value only when the target model supports it.

3. **Preserve suppression with standard RDL visibility**
   - A suppressed box should continue to emit a hidden rectangle using the normal `Visibility.Hidden` mechanism.
   - **Alternatives considered:** omit the rectangle entirely. Rejected because the requested behavior is to keep the rectangle and mark it hidden.

4. **Use a small private helper for rounded-corner application**
   - A dedicated helper keeps the rectangle builder readable and isolates the DOM-specific mapping logic.
   - **Alternatives considered:** inline the API checks directly in `BuildRectangle`. Rejected because it would make the main flow harder to read and maintain.

## Risks / Trade-offs

- [Risk] The installed RDL DOM may not expose a rounded-corner property in some versions → [Mitigation] feature-check the available type surface and leave the value unset when unsupported.
- [Risk] Crystal box rounded-corner metadata may be modelled differently than expected → [Mitigation] limit the code to the source property actually exposed by `BoxObject` and verify against a sample report.
- [Risk] Small differences in generated XML may affect downstream rendering checks → [Mitigation] validate with a sample report and confirm suppression and rounding behavior in the output RDL.

## Migration Plan

No data migration is required. The change is additive and localized to conversion logic.

1. Update the rectangle conversion path.
2. Build the converter project.
3. Validate the generated RDL against sample reports containing suppressed and rounded-corner boxes.
4. If needed, roll back by reverting the rectangle conversion change only.

## Open Questions

- What is the exact corner-related property exposed by the installed `BoldReports.RDL.DOM.Rectangle` type?
- Which Crystal Reports `BoxObject` member best represents rounded-corner state in the source model for this converter?