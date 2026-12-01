## Context

Crystal Reports box objects currently convert into RDL rectangles with layout only. The active builder already creates the rectangle and report-items container, but style information from `BoxObject.Border` is not propagated. Existing helpers in the converter already know how to format colors and apply border styles, so this change is primarily about wiring existing behavior into the rectangle path.

## Goals / Non-Goals

**Goals:**
- Preserve box background color, border formatting, and suppression state during RPT to RDL conversion.
- Reuse the shared style helper logic already used by other item types.
- Keep rectangle naming, layout, and container initialization unchanged.
- Keep the implementation localized to the rectangle conversion path, with parity updates only if the legacy builder is still active.

**Non-Goals:**
- Redesign the report item pipeline.
- Introduce new dependencies or a new style system.
- Change the shape or layout of generated rectangles beyond styling and visibility.

## Decisions

- **Reuse `StyleHelper` instead of duplicating border mapping.**
  - Rationale: the repository already has tested formatting and border application logic, so reusing it reduces risk and keeps behavior consistent across item types.
  - Alternatives considered: implement rectangle-specific border mapping. Rejected because it would duplicate existing logic and create another maintenance path.

- **Create a rectangle style only when needed.**
  - Rationale: if a box has neither fill nor border, the converter should not emit an empty style node.
  - Alternatives considered: always create a style block. Rejected because it adds noise to the output and diverges from other builders.

- **Treat suppression as visibility on the generated rectangle.**
  - Rationale: Crystal box suppression maps naturally to RDL visibility and can be applied without affecting size or position.
  - Alternatives considered: omit suppressed boxes entirely. Rejected because the source object still exists and the expected mapping preserves visibility semantics.

- **Keep the active path as the primary implementation target.**
  - Rationale: the newer `reports/sections` pipeline appears to be the current converter path. Any legacy builder update should be a parity fix only if that code path is still exercised.
  - Alternatives considered: update both paths unconditionally. Rejected because it could introduce unnecessary churn if the legacy path is unused.

## Risks / Trade-offs

- **Border style mapping differences** → Mitigation: reuse the existing helper so the rectangle follows the same mapping rules as textboxes and images.
- **Legacy path divergence** → Mitigation: verify whether the old builder is still used and mirror the change only if required.
- **Empty style emission** → Mitigation: only assign a style when at least one visual property is present.

## Migration Plan

- Update the active rectangle builder to build and attach style information from `BoxObject.Border`.
- Add the same visibility handling for suppressed boxes.
- If the legacy builder is still part of a supported flow, mirror the same logic there for consistency.
- Validate by building the converter and checking generated RDL for rectangle style output.

## Open Questions

- Is the legacy builder under `src/builder/ReportItemBuilder.cs` still used in any supported build or conversion path?
- Are there any Crystal box edge cases where background or border data should be intentionally ignored?
