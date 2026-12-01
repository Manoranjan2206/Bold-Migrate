## 1. Rectangle styling

- [x] 1.1 Update the active rectangle builder to apply background color, borders, and suppression visibility from `BoxObject`.
- [x] 1.2 Reuse the existing shared style helper methods instead of introducing rectangle-specific border mapping.
- [x] 1.3 Keep rectangle name, size, position, and report-items initialization unchanged.

## 2. Parity and verification

- [x] 2.1 Mirror the same box styling behavior in the legacy builder if that path is still used by the project.
- [x] 2.2 Build the converter project in Debug configuration and confirm the solution compiles.
- [x] 2.3 Validate a sample report containing a box object and confirm the generated RDL includes the expected rectangle style and visibility output.
