## 1. API and source-model check

- [x] 1.1 Inspect `BoxObject` rounded-corner metadata and the installed `BoldReports.RDL.DOM.Rectangle` properties.
- [x] 1.2 Confirm the rectangle conversion path can map suppression with standard RDL visibility.

## 2. Rectangle conversion update

- [x] 2.1 Update `src/reports/sections/itemModel/Rectangle.cs` to emit hidden visibility for suppressed boxes.
- [x] 2.2 Add rounded-corner mapping logic that uses only supported DOM properties.

## 3. Verification

- [x] 3.1 Build the converter project in Debug configuration.
- [x] 3.2 Validate generated RDL for suppressed and rounded-corner box samples.