# Box/Rectangle Conversion Bugs: Rounded Corners and Suppression Visibility

## Objective

Improve the RPT-to-RDL conversion for Crystal Reports box objects so that:

1. rounded corners from the source box are preserved in the RDL rectangle when the target DOM supports it
2. a suppressed box object is emitted as hidden in the generated RDL

This document is intended as implementation input for the coding agent.

---

## Current Repository Findings

### 1. Rectangle conversion exists but does not handle these two cases

The active builder is in:

- [src/reports/sections/itemModel/Rectangle.cs](../src/reports/sections/itemModel/Rectangle.cs)

Current behavior:

- creates the rectangle and maps size/position
- creates a style object
- does not map suppression visibility
- does not map rounded-corner settings

### 2. Style helpers already exist and should be reused for styling-related logic

The repository already has reusable style logic in:

- [src/reports/sections/helper/StyleHelper.cs](../src/reports/sections/helper/StyleHelper.cs)

This file is already used by other item converters and should be reused where appropriate.

### 3. The rectangle is dispatched through the report item pipeline

The dispatcher is in:

- [src/reports/sections/ReportItemBuilder.cs](../src/reports/sections/ReportItemBuilder.cs)

No change is needed in the dispatcher unless the agent wants to add a small helper or additional logging.

---

## Root Cause

The converter currently treats a Crystal `BoxObject` as a basic layout rectangle only. It does not currently consider:

- whether the source object is suppressed
- whether the source box has rounded corners

As a result, the output RDL rectangle is created, but it lacks the expected visibility state and any corner-radius representation.

---

## Required Behavior

### Case 1: Suppressed box should be hidden in RDL

When the source `BoxObject` has suppression enabled, the output RDL rectangle should be marked hidden.

Expected logic:

```csharp
if (obj.ObjectFormat.EnableSuppress)
    rectangle.Visibility = new RdlDOM.Visibility { Hidden = "true" };
```

### Case 2: Rounded corners should be preserved when supported

If the source box uses rounded corners, the converter should propagate that to the RDL rectangle when the target DOM provides a corresponding property.

The implementation should inspect the available API on the RDL rectangle object and map the property using the supported type.

If the DOM does not expose a direct corner-radius property, the agent should:

- inspect the available properties on the rectangle model
- use the closest supported mechanism if one exists
- otherwise leave the value unset and document the limitation clearly in the implementation notes

The goal is to preserve the information when the target model supports it, not to invent a new unsupported representation.

---

## Implementation Plan

### Step 1: Update the rectangle builder

Modify [src/reports/sections/itemModel/Rectangle.cs](../src/reports/sections/itemModel/Rectangle.cs) so that it:

- constructs the RDL rectangle as before
- applies suppression visibility
- checks whether the source `BoxObject` uses rounded corners
- maps that value to the supported RDL rectangle property if available

### Step 2: Preserve suppression state

Add visibility handling directly in the rectangle conversion path.

This should be done before returning the rectangle from `BuildBox`.

### Step 3: Implement rounded-corner mapping carefully

The agent should inspect the available `BoldReports.RDL.DOM.Rectangle` API first.

Possible implementation patterns:

- if the DOM has a direct property such as `CornerRadius`, `Radius`, or an equivalent, set it
- if the DOM has a `Style` or `CustomProperties` extension point for this, use the supported one
- if the DOM has no equivalent support, leave it unimplemented and document the fallback

Do not guess a property name blindly. The agent should confirm the actual property from the installed DOM type.

### Step 4: Keep the change localized

This bug fix should remain focused on the rectangle conversion path.

No broad refactoring is required.

---

## Suggested Code Shape

The implementation should follow the pattern below:

```csharp
internal static RdlDOM.Rectangle BuildBox(BoxObject obj, ref int nameCounter)
{
    var rectangle = new RdlDOM.Rectangle
    {
        Name   = "Box_" + (++nameCounter),
        Top    = SectionHelper.FormatInches(obj.Top / SectionHelper.TwipsPerInch),
        Left   = SectionHelper.FormatInches(obj.Left / SectionHelper.TwipsPerInch),
        Height = SectionHelper.FormatInches(obj.Height / SectionHelper.TwipsPerInch),
        Width  = SectionHelper.FormatInches(obj.Width / SectionHelper.TwipsPerInch),
        ReportItems = new RdlDOM.ReportItems()
    };

    if (obj.ObjectFormat.EnableSuppress)
        rectangle.Visibility = new RdlDOM.Visibility { Hidden = "true" };

    ApplyRoundedCornerSupport(rectangle, obj);

    return rectangle;
}
```

And the helper should look like this conceptually:

```csharp
private static void ApplyRoundedCornerSupport(RdlDOM.Rectangle rectangle, BoxObject obj)
{
    // Inspect the BoxObject model for rounded-corner information.
    // Map it to the closest supported RDL DOM property.
    // If no direct property exists, leave the rectangle unchanged.
}
```

---

## Acceptance Criteria

The implementation is complete when:

- a suppressed `BoxObject` produces an RDL rectangle with `Visibility.Hidden = "true"`
- a box object with rounded corners produces an RDL rectangle that preserves the rounded-corner setting when the target model supports it
- the existing box layout conversion still works unchanged
- the project builds successfully

---

## Verification Steps

After implementing the change, verify by:

1. building the converter project
2. opening a sample report containing a box object
3. checking the generated RDL for:
   - a `Visibility` node with `Hidden="true"` for suppressed boxes
   - rounded-corner output when supported by the DOM

### Build command

```powershell
dotnet msbuild src/CrystalReportToSSRSConverterEngine.csproj -property:Configuration=Debug
```

---

## Short Agent Prompt

Use this prompt directly with the coding agent:

"Fix the rectangle conversion for Crystal Reports box objects in src/reports/sections/itemModel/Rectangle.cs. Ensure that suppressed boxes are emitted as hidden in the generated RDL by setting the rectangle visibility. Also preserve rounded corners from the source BoxObject in the output RDL rectangle by mapping them to the supported property on BoldReports.RDL.DOM.Rectangle after inspecting the available API. Keep the change localized, preserve existing layout conversion behavior, and verify by building the project."
